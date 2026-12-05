#Requires -Version 7.0
[CmdletBinding()]
param([switch]$VerifyCompose)

$ErrorActionPreference = 'Stop'
$scripts = Split-Path -Parent $PSScriptRoot
. (Join-Path $scripts 'dev-common.ps1')

function Assert-Launcher {
    param([bool]$Condition, [string]$Message)
    if (-not $Condition) { throw $Message }
}

function Read-TestServiceLog {
    param([string]$Label, [string]$Command, [switch]$Quiet)

    $child = Start-ImsProcess $pwsh @('-NoProfile', '-NonInteractive', '-Command', $Command) $Label
    try {
        Assert-Launcher ($child.Process.WaitForExit(10000)) "The $Label log fixture did not exit."
        $timer = [Diagnostics.Stopwatch]::StartNew()
        while ($null -ne $child.Output -or $null -ne $child.ErrorOutput) {
            $pending = [Threading.Tasks.Task[]](@($child.Output, $child.ErrorOutput) | Where-Object { $null -ne $_ })
            Assert-Launcher ($timer.Elapsed.TotalSeconds -lt 10 -and
                [Threading.Tasks.Task]::WaitAll($pending, 5000)) "The $Label log streams did not drain."
            Read-ImsOutput $child -ServiceLog -Quiet:$Quiet
        }
    }
    finally { Stop-ImsProcess $child.Process }
}

foreach ($script in Get-ChildItem -LiteralPath $scripts -Filter '*.ps1') {
    $tokens = $null
    $errors = $null
    [void][Management.Automation.Language.Parser]::ParseFile($script.FullName, [ref]$tokens, [ref]$errors)
    Assert-Launcher ($errors.Count -eq 0) "Could not parse $($script.Name)."
}

$temp = Join-Path ([IO.Path]::GetTempPath()) ('ims-launcher-test-' + [Guid]::NewGuid().ToString('N'))
[void][IO.Directory]::CreateDirectory($temp)
$script:ImsDevDirectory = $temp
$fixture = Join-Path $temp 'environment.txt'
$pwsh = (Get-Process -Id $PID).Path
$oldEnvironment = @{}
$children = @()
try {
    @'
# Literal values with punctuation
DATABASE_URL='postgresql://staff:encoded%23password@example.test/ims?sslmode=require'
IMS_API_PORT=5089  # local port
PAYLOAD=$(throw "the parser executed content")
TOKEN="${value}#still literal"
'@ | Set-Content -LiteralPath $fixture -Encoding utf8
    $script:ImsSettings = Read-ImsSettings $fixture
    Assert-Launcher ($script:ImsSettings.DATABASE_URL -eq 'postgresql://staff:encoded%23password@example.test/ims?sslmode=require') 'Quoted URL was modified.'
    Assert-Launcher ($script:ImsSettings.IMS_API_PORT -eq '5089') 'Inline comment was not removed.'
    Assert-Launcher ($script:ImsSettings.PAYLOAD -eq '$(throw "the parser executed content")') 'Executable-looking text was not treated literally.'
    Assert-Launcher ($script:ImsSettings.TOKEN -eq '${value}#still literal') 'Dollar expressions or hashes were modified.'
    Add-Content -LiteralPath $fixture -Value 'malformed fixture secret'
    try {
        [void](Read-ImsSettings $fixture)
        throw 'Invalid environment syntax was accepted.'
    }
    catch {
        Assert-Launcher ($_.Exception.Message -match 'at line 6' -and
            $_.Exception.Message -notmatch 'malformed fixture secret') 'Environment parser did not return a sanitized line number.'
    }

    $protected = @('DATABASE_URL', 'DATABASE_MIGRATION_URL', 'ConnectionStrings__InventoryRuntime',
        'IMS_POSTGRES_RUNTIME_PASSWORD', 'Identity__Bootstrap__Password', 'VITE_DATABASE_URL')
    foreach ($key in $protected) {
        $oldEnvironment[$key] = [Environment]::GetEnvironmentVariable($key)
        [Environment]::SetEnvironmentVariable($key, 'synthetic-fixture')
    }
    Assert-Launcher ((Get-ImsSetting 'DATABASE_URL') -eq 'synthetic-fixture') 'Process environment did not take precedence over .env.'
    $childProbe = @'
foreach ($key in @('DATABASE_URL', 'DATABASE_MIGRATION_URL', 'ConnectionStrings__InventoryRuntime',
    'IMS_POSTGRES_RUNTIME_PASSWORD', 'Identity__Bootstrap__Password', 'VITE_DATABASE_URL')) {
    if ([Environment]::GetEnvironmentVariable($key)) { [Console]::WriteLine($key) }
}
'@
    $arguments = @('-NoProfile', '-NonInteractive', '-Command', $childProbe)
    $shown = Invoke-ImsProcess $pwsh $arguments 'Frontend environment probe' -Capture
    Assert-Launcher ([string]::IsNullOrEmpty($shown)) 'A protected variable reached the frontend child environment.'
    $shown = Invoke-ImsProcess $pwsh $arguments 'Runtime environment probe' @{ DATABASE_URL = 'synthetic-runtime' } -Capture
    Assert-Launcher ($shown -eq 'DATABASE_URL') 'Backend child did not receive only its own configured credential.'

    $backendLog = @'
[Console]::WriteLine('{"LogLevel":"Error","Category":"Inventory.Fixture","Message":"Fixture request failed","Exception":"FixtureException: request details"}')
[Console]::Error.WriteLine('Backend stderr message')
'@
    $backendRecords = @(Read-TestServiceLog Backend $backendLog 6>&1)
    $backendLines = $backendRecords.MessageData.Message
    $backendMessage = $backendLines | Where-Object { $_ -like '*Fixture request failed*' } | Select-Object -First 1
    Assert-Launcher ($backendMessage -match '^\d{2}:\d{2}:\d{2}' -and
        $backendMessage -match '\bBackend\b' -and $backendMessage -match '\bERROR\b' -and
        $backendMessage -notmatch '"LogLevel"') 'The backend log was not formatted as a timestamped error.'
    Assert-Launcher (($backendLines -join "`n") -match 'FixtureException: request details' -and
        ($backendLines -join "`n") -match 'Backend stderr message') 'The backend log lost exception details or stderr.'

    $frontendLog = @'
[Console]::WriteLine('   ')
[Console]::WriteLine('Frontend fixture started   ')
'@
    $frontendRecords = @(Read-TestServiceLog Frontend $frontendLog 6>&1)
    Assert-Launcher ($frontendRecords.Count -eq 1 -and
        $frontendRecords[0].MessageData.Message -match '^\d{2}:\d{2}:\d{2}.*\bFrontend\b.*Frontend fixture started$') 'The frontend log lost its label or kept blank or trailing space.'
    $quietRecords = @(Read-TestServiceLog Backend $backendLog -Quiet 6>&1)
    Assert-Launcher ($quietRecords.Count -eq 0) 'Quiet mode displayed a backend service log.'
    $rawFrontend = Invoke-ImsProcess $pwsh @('-NoProfile', '-NonInteractive', '-Command', $frontendLog) Frontend -Capture
    Assert-Launcher ($rawFrontend -ceq "   `nFrontend fixture started   ") 'Captured tool output was formatted.'

    $listeners = @(
        [Net.Sockets.TcpListener]::new([Net.IPAddress]::Loopback, 0)
        [Net.Sockets.TcpListener]::new([Net.IPAddress]::Loopback, 0)
    )
    try {
        $occupiedPorts = @(foreach ($listener in $listeners) {
            $listener.Start()
            $listener.LocalEndpoint.Port
        })
        $conflictOutput = @(& {
            try { Assert-ImsPortsAvailable $occupiedPorts }
            catch { $_.Exception.Message }
        } 6>&1)
        Assert-Launcher ($conflictOutput[-1] -eq "Loopback ports unavailable ($($occupiedPorts -join ', ')).") 'The error did not report both port conflicts.'
        $hints = $conflictOutput | Where-Object { $_ -is [Management.Automation.InformationRecord] } |
            ForEach-Object { $_.MessageData.Message.Trim() }
        foreach ($occupiedPort in $occupiedPorts) {
            $lookup = if ($IsWindows) { "netstat -ano | Select-String '*:$occupiedPort\s+*'" } else { "lsof -nP -iTCP:$occupiedPort -sTCP:LISTEN" }
            $lookupLines = @($hints | Where-Object { $_ -like $lookup })
            Assert-Launcher ($lookupLines.Count -eq 1) "Port $occupiedPort did not have its own lookup command."
        }
        Assert-Launcher ($hints -contains 'Stop-Process -Id <PID> -Confirm') 'The stop command was not on its own line.'
    }
    finally { foreach ($listener in $listeners) { $listener.Stop() } }
    Assert-ImsPortsAvailable $occupiedPorts

    $fileLock = Open-ImsLock Host
    try {
        try {
            $duplicateLock = Open-ImsLock Host
            $duplicateLock.Dispose()
            throw 'A duplicate launcher lock was accepted.'
        }
        catch { Assert-Launcher ($_.Exception.Message -like 'The Host development launcher is already running*') 'Duplicate launch was not reported.' }
    }
    finally { $fileLock.Dispose() }

    $arguments = @('-NoProfile', '-NonInteractive', '-Command', 'Start-Sleep -Seconds 60')
    $children += Start-ImsProcess $pwsh $arguments 'Tracked child'
    $children += Start-ImsProcess $pwsh $arguments 'Unrelated child'
    $identity = Get-ImsIdentity $children[0].Process
    $staleIdentity = $identity.Clone()
    $staleIdentity.Started = '1'
    Assert-Launcher ($null -eq (Find-ImsProcess $staleIdentity)) 'A stale process identity was accepted.'
    $state = @{
        Mode = 'Host'
        Database = 'Neon'
        Token = [Guid]::NewGuid().ToString('N')
        Children = @($identity)
        ComposeStarted = $false
    }
    Save-ImsState $state
    Stop-ImsResources (Read-ImsState Host)
    Assert-Launcher ($children[0].Process.WaitForExit(5000)) 'The tracked child was left running.'
    Assert-Launcher (-not $children[1].Process.HasExited) 'An unrelated child was stopped.'
    Assert-Launcher ($null -eq (Read-ImsState Host)) 'Stopped launcher state was retained.'

    if ($IsWindows) {
        $nativePowerShell = Join-Path ([Environment]::SystemDirectory) 'WindowsPowerShell/v1.0/powershell.exe'
        $descendantScript = @'
$pwsh = (Get-Process -Id $PID).Path
$descendant = Start-Process -FilePath $pwsh -WindowStyle Hidden -PassThru -ArgumentList '-NoProfile -Command Start-Sleep -Seconds 60'
[Console]::WriteLine($descendant.Id)
$descendant.WaitForExit()
'@
        $supervised = Start-ImsProcess $nativePowerShell @('-NoProfile', '-NonInteractive', '-Command', $descendantScript) 'Supervised tree' -SuperviseTree
        $children += $supervised
        Assert-Launcher ($supervised.Output.Wait(10000)) 'The supervised descendant did not start.'
        $descendant = [Diagnostics.Process]::GetProcessById([int]$supervised.Output.Result)
        try {
            $supervised.Job.Dispose()
            Assert-Launcher ($descendant.WaitForExit(5000)) 'Closing the Windows job left a descendant running.'
        }
        finally { Stop-ImsProcess $descendant }

        $listenerFile = Join-Path $temp 'listener fixture.ps1'
        $listenerScript = @'
$fixture = [Net.Sockets.TcpListener]::new([Net.IPAddress]::Loopback, 0)
try {
    $fixture.Start()
    [Console]::WriteLine((ConvertTo-Json -InputObject @{
        Id = $PID
        Port = $fixture.LocalEndpoint.Port
        Arguments = @([Environment]::GetCommandLineArgs() | Select-Object -Last 4)
    } -Compress))
    Start-Sleep -Seconds 60
}
finally { $fixture.Stop() }
'@
        [IO.File]::WriteAllText($listenerFile, $listenerScript)
        $expectedArguments = @('two words', 'C:\path with spaces\', 'backslash\\"and quote', '')
        $listenerArguments = @('-NoProfile', '-NonInteractive', '-ExecutionPolicy', 'Bypass', '-File', $listenerFile) + $expectedArguments
        $supervised = Start-ImsProcess $nativePowerShell $listenerArguments 'Supervised listener' -SuperviseTree
        $listenerProcess = $null
        try {
            Assert-Launcher ($supervised.Output.Wait(10000)) 'The supervised listener did not start.'
            $listenerInfo = $supervised.Output.Result | ConvertFrom-Json
            $listenerProcess = [Diagnostics.Process]::GetProcessById($listenerInfo.Id)
            Assert-Launcher ((Get-ImsIdentity $supervised.Process).Executable -eq $nativePowerShell) 'The Windows worker did not use the inbox PowerShell.'
            Assert-Launcher (($listenerInfo.Arguments | ConvertTo-Json -Compress) -ceq ($expectedArguments | ConvertTo-Json -Compress)) 'The Windows worker changed a native argument.'

            $supervised.Process.Kill()
            Assert-Launcher ($supervised.Process.WaitForExit(5000)) 'The supervised wrapper did not exit.'
            Assert-Launcher (-not $listenerProcess.HasExited) 'The listener must outlive its wrapper for this test.'
            Stop-ImsChild $supervised
            $supervised = $null

            Assert-Launcher ($listenerProcess.HasExited) 'Shutdown returned while the listener was still running.'
            # Windows can release a socket shortly after its process exits.
            $timer = [Diagnostics.Stopwatch]::StartNew()
            while ($true) {
                try {
                    Assert-ImsPortsAvailable @($listenerInfo.Port) 6>$null
                    break
                }
                catch {
                    if ($timer.ElapsedMilliseconds -ge 5000) { throw }
                    Start-Sleep -Milliseconds 25
                }
            }
        }
        finally {
            if ($null -ne $supervised) {
                $supervised.Job.Dispose()
                $supervised.Process.Dispose()
            }
            if ($null -ne $listenerProcess) { Stop-ImsProcess $listenerProcess }
        }
    }

    $hostLocal = Get-ImsComposeArguments Host Local
    $dockerLocal = Get-ImsComposeArguments Docker Local
    $dockerNeon = Get-ImsComposeArguments Docker Neon
    Assert-Launcher ($hostLocal -notcontains '--profile' -and $dockerLocal -contains 'app') 'Local application profile selection is wrong.'
    Assert-Launcher ($dockerNeon[-1].EndsWith('compose.neon.yaml')) 'Docker + Neon did not select the standalone Compose file.'
    Assert-Launcher ((Get-ImsComposeProject Host Local) -ne (Get-ImsComposeProject Docker Local)) 'Host and Docker launchers share a Compose project.'
    if ($VerifyCompose) {
        $docker = Get-ImsTool docker
        $variables = Get-ImsComposeDefaults
        $localDb = Invoke-ImsProcess $docker ($hostLocal + @('config', '--services')) 'Local database model' $variables -Capture
        $localApp = Invoke-ImsProcess $docker ($dockerLocal + @('config', '--services')) 'Local application model' $variables -Capture
        $neonApp = Invoke-ImsProcess $docker ($dockerNeon + @('config', '--services')) 'Neon application model' $variables -Capture
        Assert-Launcher ($localDb.Trim() -eq 'postgres') 'Host + Local includes services besides PostgreSQL.'
        Assert-Launcher (($localApp -split '\r?\n') -contains 'web' -and ($localApp -split '\r?\n') -contains 'postgres') 'Docker + Local is missing a required service.'
        Assert-Launcher (($neonApp -split '\r?\n') -contains 'web' -and ($neonApp -split '\r?\n') -notcontains 'postgres') 'Docker + Neon requires a local PostgreSQL service.'
        $neonModel = Invoke-ImsProcess $docker ($dockerNeon + @('--profile', 'migration', 'config', '--format', 'json')) 'Neon credential routing' ($variables + @{
            DATABASE_URL = 'synthetic-runtime'
            DATABASE_MIGRATION_URL = 'synthetic-migration'
        }) -Capture | ConvertFrom-Json -AsHashtable
        Assert-Launcher ($neonModel.services.api.environment.DATABASE_URL -eq 'synthetic-runtime' -and
            -not $neonModel.services.api.environment.ContainsKey('DATABASE_MIGRATION_URL')) 'API inherited migration credentials.'
        Assert-Launcher ($neonModel.services.migrate.environment.DATABASE_MIGRATION_URL -eq 'synthetic-migration' -and
            -not $neonModel.services.migrate.environment.ContainsKey('DATABASE_URL') -and
            -not $neonModel.services.web.environment) 'Neon credentials leaked outside their designated services.'
    }
    Write-Host 'Launcher regression checks passed.'
}
finally {
    foreach ($entry in $oldEnvironment.GetEnumerator()) {
        [Environment]::SetEnvironmentVariable($entry.Key, $entry.Value)
    }
    foreach ($child in $children) {
        if ($null -ne $child.Job) { $child.Job.Dispose() }
        Stop-ImsProcess $child.Process
    }
    foreach ($file in Get-ChildItem -LiteralPath $temp -File) { Remove-Item -LiteralPath $file.FullName -Force }
    [IO.Directory]::Delete($temp)
}
