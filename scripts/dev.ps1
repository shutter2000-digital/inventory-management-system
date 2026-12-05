#Requires -Version 7.0
[CmdletBinding()]
param(
    [ValidateSet('Host', 'Docker')][string]$Mode = 'Host',
    [ValidateSet('Neon', 'Local')][string]$Database = 'Neon',
    [switch]$Migrate,
    [ValidateRange(5, 600)][int]$StartupTimeoutSeconds = 120,
    [switch]$NoLogs
)

$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'dev-common.ps1')

function Get-DatabaseConfiguration {
    $runtime = @{}
    $migration = @{}
    $compose = Get-ImsComposeDefaults
    if ($Database -eq 'Neon') {
        foreach ($name in @('ConnectionStrings__InventoryRuntime', 'DATABASE_URL')) {
            $value = Get-ImsSetting $name
            if ($value) { $runtime[$name] = $value }
        }
        if ($runtime.Count -eq 0) {
            throw 'Set ConnectionStrings__InventoryRuntime or DATABASE_URL for Neon development.'
        }
        if ($Migrate) {
            foreach ($name in @('ConnectionStrings__InventoryMigrations', 'DATABASE_MIGRATION_URL')) {
                $value = Get-ImsSetting $name
                if ($value) { $migration[$name] = $value }
            }
            if ($migration.Count -eq 0) {
                throw 'Set ConnectionStrings__InventoryMigrations or DATABASE_MIGRATION_URL before using -Migrate.'
            }
        }
    }
    else {
        $databaseName = Get-ImsSetting 'IMS_POSTGRES_DATABASE' 'ims_dev'
        if ($databaseName -notmatch '^[a-z0-9_][a-z0-9_-]{0,62}$') {
            throw 'IMS_POSTGRES_DATABASE must start with a letter, digit, or underscore and use at most 63 letters, digits, underscores, or hyphens.'
        }
        $compose.IMS_POSTGRES_DATABASE = $databaseName
        $compose.IMS_POSTGRES_PORT = $postgresPort
        $passwordKeys = @('IMS_POSTGRES_ADMIN_PASSWORD', 'IMS_POSTGRES_MIGRATOR_PASSWORD', 'IMS_POSTGRES_RUNTIME_PASSWORD')
        $passwords = [Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
        foreach ($key in $passwordKeys) {
            $value = Get-ImsSetting $key
            if (-not $value -or -not $passwords.Add($value)) {
                throw 'Set three distinct IMS_POSTGRES passwords for the local database.'
            }
            $compose[$key] = $value
        }
        $localBase = "Host=127.0.0.1;Port=$postgresPort;Database=$databaseName;Timeout=3;Command Timeout=3;GSS Encryption Mode=Disable"
        $runtimePassword = $compose.IMS_POSTGRES_RUNTIME_PASSWORD.Replace('"', '""')
        $runtime.ConnectionStrings__InventoryRuntime = $localBase + ';Username=ims_runtime;Password="' + $runtimePassword + '"'
        if ($Migrate) {
            $migrationPassword = $compose.IMS_POSTGRES_MIGRATOR_PASSWORD.Replace('"', '""')
            $migration.ConnectionStrings__InventoryMigrations = $localBase + ';Username=ims_migrator;Password="' + $migrationPassword + '"'
        }
    }
    return @{ Runtime = $runtime; Migration = $migration; Compose = $compose }
}

function Get-WebProbe {
    param([string]$Url, [switch]$Health)

    try {
        $result = Invoke-WebRequest $Url -NoProxy -TimeoutSec 3 -SkipHttpErrorCheck
        return $result.StatusCode -eq 200 -and (-not $Health -or ($result.Content | ConvertFrom-Json).status -eq 'Healthy')
    }
    catch { return $false }
}

function Assert-HostChildrenRunning {
    foreach ($child in $children) {
        Read-ImsOutput $child -ServiceLog -Quiet:$NoLogs
        if ($child.Process.HasExited) {
            throw "$($child.Label) exited unexpectedly (exit code $($child.Process.ExitCode))."
        }
    }
}

function Wait-ForDevelopment {
    param([Diagnostics.Stopwatch]$Timer, [switch]$ApiLivenessOnly)

    while ($Timer.Elapsed.TotalSeconds -lt $StartupTimeoutSeconds) {
        Assert-ImsNotStopping
        Assert-HostChildrenRunning
        if ($ApiLivenessOnly) {
            if (Get-WebProbe "$apiUrl/health/live" -Health) { return }
        }
        elseif ((Get-WebProbe "$webUrl/health/live" -Health) -and (Get-WebProbe $webUrl)) {
            if ($Mode -eq 'Host') {
                if (Get-WebProbe "$apiUrl/health/ready" -Health) { return }
            }
            else {
                try {
                    $response = Invoke-ImsProcess $docker ($composeArgs + @(
                        'exec', '-T', 'web', 'wget', '-qO-', '-T', '4', 'http://api:8080/health/ready'
                    )) 'API readiness' (Get-ImsComposeDefaults) -Capture -TimeoutSeconds 8
                    if (($response | ConvertFrom-Json).status -eq 'Healthy') { return }
                }
                catch [OperationCanceledException] { throw }
                catch { }
            }
        }
        Start-Sleep -Milliseconds 500
    }

    if ($ApiLivenessOnly) {
        $hint = if ($NoLogs) { 'Rerun without -NoLogs to see the backend logs.' } else { 'Check the backend startup logs above.' }
        throw "The API did not become live within $StartupTimeoutSeconds seconds. $hint"
    }
    throw (
        "The app did not become ready within $StartupTimeoutSeconds seconds. Check the selected database credentials, " +
        "network access, and schema version. An unmigrated development database requires " +
        ".\scripts\dev.ps1 -Mode $Mode -Database $Database -Migrate."
    )
}

$script:ImsSettings = Read-ImsSettings (Join-Path $script:ImsRepository '.env')
$ports = @()
if ($Mode -eq 'Host') {
    $apiPort = Get-ImsPort 'IMS_API_PORT' 5080
    $frontendPort = Get-ImsPort 'IMS_FRONTEND_PORT' 5173
    $apiUrl = "http://127.0.0.1:$apiPort"
    $webUrl = "http://127.0.0.1:$frontendPort"
    $ports += @($apiPort, $frontendPort)
}
else {
    $webPort = Get-ImsPort 'IMS_WEB_PORT' 8080
    $webUrl = "http://127.0.0.1:$webPort"
    $ports += $webPort
}
if ($Database -eq 'Local') {
    $postgresPort = Get-ImsPort 'IMS_POSTGRES_PORT' 55432
    $ports += $postgresPort
}

$configuration = Get-DatabaseConfiguration
$composeArgs = Get-ImsComposeArguments $Mode $Database
$composeEnvironment = $configuration.Compose
if ($Mode -eq 'Docker') { $composeEnvironment.IMS_WEB_PORT = $webPort }
$children = @()
$state = $null
$keepRunning = $false
$lock = Open-ImsLock $Mode
try {
    if (Read-ImsState $Mode) {
        throw "A $Mode launch is already tracked. Run .\scripts\stop-dev.ps1 -Mode $Mode before starting another."
    }
    Assert-ImsPortsAvailable $ports
    Write-Host "Starting IMS ($Mode + $Database)..."
    $state = @{
        Mode = $Mode
        Database = $Database
        Token = [Guid]::NewGuid().ToString('N')
        Owner = Get-ImsIdentity ([Diagnostics.Process]::GetCurrentProcess())
        Children = @()
        ComposeStarted = $false
        DockerEngine = $null
    }
    Save-ImsState $state
    $script:ImsStopRequest = Get-ImsStopPath $state

    if ($Mode -eq 'Docker' -or $Database -eq 'Local') {
        $docker = Get-ImsTool docker
        try {
            $engine = Invoke-ImsProcess $docker @('version', '--format', '{{.Server.Os}}') 'Docker version' -Capture -TimeoutSeconds 10
        }
        catch [OperationCanceledException] { throw }
        catch { throw 'Docker is required for this mode. Start a local Docker engine with Linux containers and retry.' }
        if ($engine.Trim() -ne 'linux') { throw 'The Docker engine must be running in Linux container mode.' }
        $state.DockerEngine = (Invoke-ImsProcess $docker @('info', '--format', '{{.ID}}') 'Docker engine lookup' -Capture -TimeoutSeconds 10).Trim()
        if (-not $state.DockerEngine) { throw 'Could not identify the current Docker engine.' }
        $project = Get-ImsComposeProject $Mode $Database
        $existing = Invoke-ImsProcess $docker @('compose', 'ls', '--all', '--format', 'json') 'Compose project lookup' -Capture -TimeoutSeconds 15
        if (@($existing | ConvertFrom-Json | Where-Object { $_.Name -eq $project }).Count) {
            throw "Compose project $project already exists outside the tracked launcher state."
        }
    }

    if ($Mode -eq 'Host') {
        $dotnet = Get-ImsTool dotnet
        $node = Get-ImsTool node
        $pnpmName = if ($IsWindows -and (Get-Command pnpm.cmd -CommandType Application -ErrorAction Ignore)) { 'pnpm.cmd' } else { 'pnpm' }
        $pnpm = Get-ImsTool $pnpmName
        $api = Join-Path $script:ImsRepository 'backend/src/Inventory.Api/Inventory.Api.csproj'
        $frontend = Join-Path $script:ImsRepository 'frontend'
        $sdkPin = '10.0.404' # CI and Docker SDK version
        $nodePin = (Get-Content -Raw -LiteralPath (Join-Path $frontend '.node-version')).Trim()
        $packagePath = Join-Path $frontend 'package.json'
        $pnpmPin = (Get-Content -Raw -LiteralPath $packagePath | ConvertFrom-Json).packageManager.Split('@')[-1]
        $recommendedTools = @(
            @{ Tool = $dotnet; Name = '.NET SDK'; Version = $sdkPin },
            @{ Tool = $node; Name = 'Node.js'; Version = "v$nodePin" },
            @{ Tool = $pnpm; Name = 'pnpm'; Version = $pnpmPin }
        )
        foreach ($tool in $recommendedTools) {
            try {
                $actual = Invoke-ImsProcess $tool.Tool @('--version') "$($tool.Name) version" -Capture -TimeoutSeconds 15
                if ($actual.Trim() -ne $tool.Version) {
                    Write-Warning "$($tool.Name) $($tool.Version) is recommended. Found $actual."
                }
            }
            catch [OperationCanceledException] { throw }
            catch {
                Write-Warning "Could not verify $($tool.Name) version. $($_.Exception.Message)"
            }
        }

        Invoke-ImsProcess $dotnet @('restore', $api, '--locked-mode') 'Backend restore' -Quiet:$NoLogs
        Invoke-ImsProcess $dotnet @('build', $api, '--no-restore') 'Backend build' -Quiet:$NoLogs
        $apiRun = @('run', '--project', $api, '--no-build', '--no-launch-profile', '--')
        Invoke-ImsProcess $dotnet ($apiRun + '--check-runtime-config') 'Runtime database configuration' $configuration.Runtime
        if ($Migrate) {
            Invoke-ImsProcess $dotnet ($apiRun + '--check-migration-config') 'Migration database configuration' $configuration.Migration
        }

        if ($Database -eq 'Local') {
            $state.ComposeStarted = $true
            Save-ImsState $state
            Invoke-ImsProcess $docker ($composeArgs + @('up', '-d', '--wait', '--wait-timeout', '90', 'postgres')) 'Local PostgreSQL' $composeEnvironment -Quiet
            Write-Host "Local PostgreSQL is ready on 127.0.0.1:$postgresPort."
        }
        if ($Migrate) {
            Invoke-ImsProcess $dotnet ($apiRun + '--migrate') 'Database migration' $configuration.Migration -Quiet
            Write-Host 'Database migration completed.'
        }

        $installStamp = Join-Path $script:ImsDevDirectory 'frontend-dependencies.sha256'
        $lockPath = Join-Path $frontend 'pnpm-lock.yaml'
        $dependencyHash = (Get-FileHash -LiteralPath $packagePath).Hash + (Get-FileHash -LiteralPath $lockPath).Hash
        $viteShim = if ($IsWindows) { 'node_modules/.bin/vite.cmd' } else { 'node_modules/.bin/vite' }
        if (-not (Test-Path -LiteralPath (Join-Path $frontend $viteShim)) -or
            -not (Test-Path -LiteralPath $installStamp) -or [IO.File]::ReadAllText($installStamp) -ne $dependencyHash) {
            Invoke-ImsProcess $pnpm @('install', '--frozen-lockfile') 'Frontend dependencies' -Directory $frontend -Quiet:$NoLogs
            [IO.File]::WriteAllText($installStamp, $dependencyHash)
        }

        $apiEnvironment = @{
            ASPNETCORE_URLS = $apiUrl
            ASPNETCORE_ENVIRONMENT = 'Development'
            DOTNET_ENVIRONMENT = 'Development'
            DOTNET_WATCH_SUPPRESS_LAUNCH_BROWSER = '1'
            DOTNET_WATCH_RESTART_ON_RUDE_EDIT = '1'
        } + $configuration.Runtime
        $startupTimer = [Diagnostics.Stopwatch]::StartNew()
        $children += Start-ImsProcess $dotnet @('watch', '--project', $api, 'run', '--no-launch-profile', '--no-restore') 'Backend' $apiEnvironment -SuperviseTree -Utf8Output
        $state.Children += Get-ImsIdentity $children[-1].Process
        Save-ImsState $state
        Write-Host "Waiting for API liveness at $apiUrl ($StartupTimeoutSeconds seconds total for startup)..."
        Wait-ForDevelopment -Timer $startupTimer -ApiLivenessOnly
        Assert-ImsNotStopping
        Write-Host "API: $apiUrl"
        $children += Start-ImsProcess $pnpm @(
            'dev', '--host', '127.0.0.1', '--port', [string]$frontendPort, '--strictPort', '--clearScreen', 'false'
        ) 'Frontend' @{ VITE_API_PROXY_TARGET = $apiUrl } $frontend -SuperviseTree -Utf8Output
        $state.Children += Get-ImsIdentity $children[-1].Process
        Save-ImsState $state
    }
    else {
        Invoke-ImsProcess $docker ($composeArgs + @('build', 'api', 'web')) 'Compose image build' (Get-ImsComposeDefaults) -TimeoutSeconds 900 -Quiet:$NoLogs
        $state.ComposeStarted = $true
        Save-ImsState $state
        Invoke-ImsProcess $docker ($composeArgs + @(
            'run', '--rm', '--no-deps', '-T', 'api', '--check-runtime-config'
        )) 'Runtime database configuration' ($composeEnvironment + $configuration.Runtime) -Quiet
        if ($Migrate) {
            Invoke-ImsProcess $docker ($composeArgs + @(
                'run', '--rm', '--no-deps', '-T', 'migrate', '--check-migration-config'
            )) 'Migration database configuration' ($composeEnvironment + $configuration.Migration) -Quiet
            Invoke-ImsProcess $docker ($composeArgs + @(
                'run', '--rm', '-T', 'migrate'
            )) 'Database migration' ($composeEnvironment + $configuration.Migration) -Quiet
            Write-Host 'Database migration completed.'
        }
        Invoke-ImsProcess $docker ($composeArgs + @(
            'up', '-d', '--no-build', '--wait', '--wait-timeout', '90', 'web'
        )) 'Compose startup' ($composeEnvironment + $configuration.Runtime) -Quiet
        Write-Host "Compose project: $project"
        $startupTimer = [Diagnostics.Stopwatch]::StartNew()
    }

    Write-Host "Application: $webUrl"
    Write-Host 'Waiting for application and database readiness...'
    Wait-ForDevelopment -Timer $startupTimer
    Write-Host "Ready: $webUrl"
    if ($Mode -eq 'Docker') {
        if (-not $NoLogs) {
            foreach ($service in @(@{ Name = 'api'; Label = 'Backend' }, @{ Name = 'web'; Label = 'Frontend' })) {
                try {
                    Invoke-ImsProcess $docker ($composeArgs + @(
                        'logs', '--no-color', '--no-log-prefix', '--tail', '20', $service.Name
                    )) $service.Label (Get-ImsComposeDefaults) -ServiceLog -TimeoutSeconds 10
                }
                catch [OperationCanceledException] { throw }
                catch { Write-Warning "Could not read $($service.Label) logs. $($_.Exception.Message)" }
            }
        }
        $state.Owner = $null
        Save-ImsState $state
        $keepRunning = $true
    }
    else {
        Write-Host 'Press Ctrl+C or run .\scripts\stop-dev.ps1 -Mode Host to stop.'
        while ($true) {
            Assert-ImsNotStopping
            Assert-HostChildrenRunning
            Start-Sleep -Milliseconds 150
        }
    }
}
catch [OperationCanceledException] {
    Write-Host 'Stopping development services.'
}
finally {
    $script:ImsStopRequest = $null
    try {
        $childCleanupErrors = [Collections.Generic.List[string]]::new()
        foreach ($child in $children) {
            try { Stop-ImsChild $child }
            catch { $childCleanupErrors.Add("Could not stop $($child.Label). $($_.Exception.Message)") }
        }
        if ($null -ne $state -and -not $keepRunning) {
            Stop-ImsResources $state -ChildCleanupErrors $childCleanupErrors.ToArray()
        }
    }
    finally {
        $lock.Dispose()
    }
}
