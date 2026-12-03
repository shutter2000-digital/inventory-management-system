#Requires -Version 7.0

$script:ImsRepository = Split-Path -Parent $PSScriptRoot
$script:ImsDevDirectory = Join-Path $script:ImsRepository 'private/dev'
$script:ImsStopRequest = $null

function Get-ImsSetting {
    param([string]$Name, [string]$Default = '')

    $value = [Environment]::GetEnvironmentVariable($Name)
    if ($null -eq $value -and $script:ImsSettings.ContainsKey($Name)) {
        $value = $script:ImsSettings[$Name]
    }
    if ([string]::IsNullOrWhiteSpace($value)) { return $Default }
    if ($value -match '[\r\n\x00]') { throw "Invalid multiline value for $Name." }
    return $value
}

function Read-ImsSettings {
    param([string]$Path)

    $settings = [Collections.Generic.Dictionary[string, string]]::new([StringComparer]::OrdinalIgnoreCase)
    if (Test-Path -LiteralPath $Path -PathType Leaf) {
        $lineNumber = 0
        foreach ($line in [IO.File]::ReadAllLines($Path)) {
            $lineNumber++
            if ($line -match '^\s*(?:#.*)?$') { continue }
            if ($line -notmatch '^\s*([A-Za-z_][A-Za-z0-9_]*)\s*=\s*(.*?)\s*$') {
                throw "Expected a literal NAME=value assignment in .env at line $lineNumber."
            }
            $name = $Matches[1]
            $value = $Matches[2]
            if ($value -match '^[''"]') {
                if ($value -notmatch '^(["''])(.*?)\1\s*(?:#.*)?$') {
                    throw "Invalid quoted value in .env at line $lineNumber."
                }
                $value = $Matches[2]
            }
            elseif ($value.StartsWith('#')) {
                $value = ''
            }
            else {
                $value = ($value -split '\s+#', 2)[0].TrimEnd()
            }
            if (-not $settings.TryAdd($name, $value)) {
                throw "Duplicate setting in .env at line $lineNumber."
            }
        }
    }
    return ,$settings
}

function Get-ImsPort {
    param([string]$Name, [int]$Default)

    $port = 0
    $value = Get-ImsSetting $Name $Default
    if ($value -notmatch '^[0-9]+$' -or -not [int]::TryParse($value, [ref]$port) -or
        $port -lt 1 -or $port -gt 65535) {
        throw "$Name must be a port between 1 and 65535."
    }
    return $port
}

function Assert-ImsPortsAvailable {
    param([int[]]$Ports)

    if (@($Ports | Sort-Object -Unique).Count -ne $Ports.Count) {
        throw 'The selected services must use different loopback ports.'
    }
    $unavailablePorts = @(foreach ($port in $Ports) {
        $listener = [Net.Sockets.TcpListener]::new([Net.IPAddress]::Loopback, $port)
        try {
            $listener.ExclusiveAddressUse = $true
            $listener.Start()
        }
        catch {
            $port
        }
        finally {
            $listener.Stop()
        }
    })

    if ($unavailablePorts.Count -eq 0) { return }

    Write-Host 'Find the current listener PID for each unavailable port.'
    foreach ($port in $unavailablePorts) {
        if ($IsWindows) {
            Write-Host "  netstat -ano | Select-String '^\s*TCP\s+\S+:$port\s+\S+\s+LISTENING\s+\d+\s*$'"
        }
        else { Write-Host "  lsof -nP -iTCP:$port -sTCP:LISTEN" }
    }
    Write-Host 'Replace <PID> with the PID for that port. Confirm only if the process can be stopped.'
    Write-Host '  Stop-Process -Id <PID> -Confirm'
    Write-Host 'If a watcher restarts the listener, stop the watcher. To keep the listener running, choose another port in .env.'
    throw "Loopback ports unavailable ($($unavailablePorts -join ', '))."
}

function Get-ImsTool {
    param([string]$Name)

    $command = Get-Command $Name -CommandType Application -ErrorAction Ignore | Select-Object -First 1
    if ($null -eq $command) { throw "Required executable '$Name' is missing from PATH." }
    return $command.Source
}

function Join-ImsWindowsArguments {
    param([string[]]$Arguments)

    $quoted = foreach ($argument in $Arguments) {
        # Windows native arguments require doubled backslashes before quotes and the closing delimiter.
        $escaped = $argument -replace '(\\*)"', '$1$1\"'
        $escaped = $escaped -replace '(\\+)$', '$1$1'
        '"' + $escaped + '"'
    }
    return $quoted -join ' '
}

function Start-ImsProcess {
    param(
        [string]$Tool,
        [string[]]$Arguments,
        [string]$Label,
        [hashtable]$Variables = @{},
        [string]$Directory = $script:ImsRepository,
        [switch]$SuperviseTree,
        [switch]$Utf8Output
    )

    $info = [Diagnostics.ProcessStartInfo]::new($Tool)
    $info.WorkingDirectory = $Directory
    $info.UseShellExecute = $false
    $info.CreateNoWindow = $true
    $info.RedirectStandardOutput = $true
    $info.RedirectStandardError = $true
    $info.RedirectStandardInput = $true
    if ($Utf8Output) {
        $info.StandardOutputEncoding = [Text.Encoding]::UTF8
        $info.StandardErrorEncoding = [Text.Encoding]::UTF8
    }

    foreach ($name in @($info.Environment.Keys)) {
        if ($name -match '^(?:(?:ASPNETCORE|DOTNET)_)?(?:ConnectionStrings[:_]|DATABASE_(?:MIGRATION_)?URL$|(?:CUSTOM|POSTGRESQL)CONNSTR_|(?:IMS_|IDENTITY_)?BOOTSTRAP[:_]|Identity[:_])' -or
            $name -match '^(?:COMPOSE_|VITE_|DATABASE_|NEON_|POSTGRES_|PG|IMS_POSTGRES_)') {
            [void]$info.Environment.Remove($name)
        }
    }
    foreach ($entry in $Variables.GetEnumerator()) {
        $info.Environment[$entry.Key] = [string]$entry.Value
    }

    if ($IsWindows -and [IO.Path]::GetExtension($Tool) -eq '.cmd') {
        # cmd's /s outer quotes keep the shim's full path quoted after /c.
        if ($Tool -match '[%!"\r\n]' -or @($Arguments | Where-Object { $_ -notmatch '^[A-Za-z0-9.\-_]+$' }).Count) {
            throw "Cannot safely run the $Label Windows command shim."
        }
        $info.FileName = $env:ComSpec
        $info.Arguments = '/d /v:off /s /c ""{0}" {1}"' -f $Tool, ($Arguments -join ' ')
    }
    else {
        foreach ($argument in $Arguments) { $info.ArgumentList.Add($argument) }
    }

    $job = $null
    $process = $null
    if ($IsWindows -and $SuperviseTree) {
        if (-not ('ImsDevProcessTree' -as [type])) {
            Add-Type -Path (Join-Path $script:ImsRepository 'scripts/dev-windows-job.cs')
        }
        $commandLine = if ($info.Arguments) { $info.Arguments } else { Join-ImsWindowsArguments $info.ArgumentList }
        $info.Environment['IMS_DEV_CHILD_COMMAND'] = @{
            Executable = $info.FileName
            Arguments = $commandLine
        } | ConvertTo-Json -Compress
        # Child processes created by Store PowerShell can escape the worker's assigned job.
        $info.FileName = Join-Path ([Environment]::SystemDirectory) 'WindowsPowerShell/v1.0/powershell.exe'
        $info.Arguments = ''
        $info.ArgumentList.Clear()
        foreach ($argument in @('-NoLogo', '-NoProfile', '-NonInteractive', '-ExecutionPolicy', 'Bypass', '-File',
            (Join-Path $script:ImsRepository 'scripts/dev-child.ps1'))) {
            $info.ArgumentList.Add($argument)
        }
        $job = [ImsDevProcessTree]::new()
    }
    try {
        $process = [Diagnostics.Process]::Start($info)
        if ($null -ne $job) {
            $job.Add($process.SafeHandle)
            $process.StandardInput.WriteLine('start')
        }
        $process.StandardInput.Close()
    }
    catch {
        if ($null -ne $job) { $job.Dispose() }
        if ($null -ne $process) { Stop-ImsProcess $process }
        throw
    }
    return @{
        Process = $process
        Job = $job
        Label = $Label
        Output = $process.StandardOutput.ReadLineAsync()
        ErrorOutput = $process.StandardError.ReadLineAsync()
    }
}

function Write-ImsServiceLog {
    param([string]$Label, [string]$Line)

    $message = $Line -replace '\x1b\[[0-?]*[ -/]*[@-~]', ''
    $level = ''
    if ($Label -eq 'Backend' -and $message.StartsWith('{')) {
        try { $entry = ConvertFrom-Json -InputObject $message -AsHashtable }
        catch { $entry = $null }
        if ($entry -is [Collections.IDictionary] -and $entry.Message -is [string] -and $entry.LogLevel) {
            $level = switch ($entry.LogLevel) {
                'Trace' { 'TRACE' }
                'Debug' { 'DEBUG' }
                'Information' { 'INFO' }
                'Warning' { 'WARN' }
                'Error' { 'ERROR' }
                'Critical' { 'FATAL' }
                default { $entry.LogLevel }
            }
            $message = $entry.Message
            if ($entry.Exception) { $message += "`n$($entry.Exception)" }
        }
    }

    $timestamp = Get-Date -Format 'HH:mm:ss'
    foreach ($part in $message -split '\r?\n') {
        if (-not [string]::IsNullOrWhiteSpace($part)) {
            Write-Host ('{0}  {1,-8}  {2,-5}  {3}' -f $timestamp, $Label, $level, $part.TrimEnd())
        }
    }
}

function Read-ImsOutput {
    param([hashtable]$Child, [switch]$Quiet, [Collections.Generic.List[string]]$Capture, [switch]$ServiceLog)

    foreach ($channel in @('Output', 'ErrorOutput')) {
        for ($count = 0; $count -lt 200 -and $null -ne $Child[$channel] -and $Child[$channel].IsCompleted; $count++) {
            $line = $Child[$channel].GetAwaiter().GetResult()
            if ($null -eq $line) {
                $Child[$channel] = $null
                break
            }
            if ($channel -eq 'Output' -and $null -ne $Capture) { $Capture.Add($line) }
            if (-not $Quiet) {
                if ($ServiceLog) { Write-ImsServiceLog $Child.Label $line }
                else { Write-Host "[$($Child.Label)] $line" }
            }
            $reader = if ($channel -eq 'Output') { $Child.Process.StandardOutput } else { $Child.Process.StandardError }
            $Child[$channel] = $reader.ReadLineAsync()
        }
    }
}

function Stop-ImsProcess {
    param([Diagnostics.Process]$Process)

    try {
        if (-not $Process.HasExited) {
            $Process.Kill($true)
            if (-not $Process.WaitForExit(5000)) { throw 'A launcher process did not exit within five seconds.' }
        }
    }
    catch [InvalidOperationException] {
        if (-not $Process.HasExited) { throw }
    }
    finally { $Process.Dispose() }
}

function Stop-ImsChild {
    param([hashtable]$Child)

    try {
        if ($null -ne $Child.Job) { $Child.Job.TerminateAndWait() }
    }
    finally {
        if ($null -ne $Child.Job) { $Child.Job.Dispose() }
        Stop-ImsProcess $Child.Process
    }
}

function Assert-ImsNotStopping {
    if ($script:ImsStopRequest -and (Test-Path -LiteralPath $script:ImsStopRequest)) {
        throw [OperationCanceledException]::new('Development launcher was stopped.')
    }
}

function Invoke-ImsProcess {
    param(
        [string]$Tool,
        [string[]]$Arguments,
        [string]$Label,
        [hashtable]$Variables = @{},
        [string]$Directory = $script:ImsRepository,
        [int]$TimeoutSeconds = 300,
        [switch]$Quiet,
        [switch]$Capture,
        [switch]$ServiceLog
    )

    Assert-ImsNotStopping
    $child = Start-ImsProcess $Tool $Arguments $Label $Variables $Directory -Utf8Output:$ServiceLog
    $lines = $null
    if ($Capture) { $lines = [Collections.Generic.List[string]]::new() }
    $timer = [Diagnostics.Stopwatch]::StartNew()
    try {
        while (-not $child.Process.HasExited -or $null -ne $child.Output -or $null -ne $child.ErrorOutput) {
            Read-ImsOutput $child -Quiet:($Quiet -or $Capture) -Capture $lines -ServiceLog:$ServiceLog
            Assert-ImsNotStopping
            if ($timer.Elapsed.TotalSeconds -ge $TimeoutSeconds) {
                throw "$Label timed out after $TimeoutSeconds seconds."
            }
            if (-not $child.Process.HasExited -or $null -ne $child.Output -or $null -ne $child.ErrorOutput) {
                Start-Sleep -Milliseconds 40
            }
        }
        if ($child.Process.ExitCode -ne 0) {
            throw "$Label failed (exit code $($child.Process.ExitCode))."
        }
        if ($Capture) { return $lines -join "`n" }
    }
    finally { Stop-ImsProcess $child.Process }
}

function Get-ImsIdentity {
    param([Diagnostics.Process]$Process)

    # Windows can expose the new PID before the command shim's module is available.
    $executable = $null
    for ($attempt = 0; -not $executable -and $attempt -lt 10; $attempt++) {
        if ($Process.HasExited) { throw 'A launcher process exited before it could be tracked.' }
        $Process.Refresh()
        $executable = $Process.MainModule.FileName
        if (-not $executable) { Start-Sleep -Milliseconds 25 }
    }
    if (-not $executable) { throw 'Could not identify a launcher process executable.' }
    return @{
        Pid = $Process.Id
        Started = $Process.StartTime.ToUniversalTime().Ticks.ToString([Globalization.CultureInfo]::InvariantCulture)
        Executable = $executable
    }
}

function Find-ImsProcess {
    param([Collections.IDictionary]$Identity)

    if ($null -eq $Identity -or $Identity.Pid -eq $PID -or -not $Identity.Executable) { return }
    $process = $null
    try {
        $process = [Diagnostics.Process]::GetProcessById([int]$Identity.Pid)
        $actual = Get-ImsIdentity $process
        $comparison = if ($IsWindows) { [StringComparison]::OrdinalIgnoreCase } else { [StringComparison]::Ordinal }
        if ($actual.Started -eq $Identity.Started -and
            [string]::Equals($actual.Executable, [string]$Identity.Executable, $comparison) -and -not $process.HasExited) {
            return $process
        }
    }
    catch { }
    if ($null -ne $process) { $process.Dispose() }
}

function Get-ImsStatePath {
    param([string]$Mode)
    return Join-Path $script:ImsDevDirectory "$($Mode.ToLowerInvariant()).json"
}

function Read-ImsState {
    param([string]$Mode)

    $path = Get-ImsStatePath $Mode
    if (-not (Test-Path -LiteralPath $path -PathType Leaf)) { return }
    $state = [IO.File]::ReadAllText($path) | ConvertFrom-Json -AsHashtable
    if ($state.Mode -ne $Mode -or $state.Database -notin @('Local', 'Neon') -or $state.Token -cnotmatch '^[a-f0-9]{32}$') {
        throw "Invalid launcher state in $path."
    }
    return $state
}

function Save-ImsState {
    param([hashtable]$State)

    $path = Get-ImsStatePath $State.Mode
    $temporary = "$path.$($State.Token).tmp"
    [IO.File]::WriteAllText($temporary, ($State | ConvertTo-Json -Depth 5 -Compress))
    [IO.File]::Move($temporary, $path, $true)
}

function Open-ImsLock {
    param([string]$Mode)

    [void][IO.Directory]::CreateDirectory($script:ImsDevDirectory)
    $path = Join-Path $script:ImsDevDirectory "$($Mode.ToLowerInvariant()).lock"
    try { return [IO.File]::Open($path, 'OpenOrCreate', 'ReadWrite', 'None') }
    catch [IO.IOException] { throw "The $Mode development launcher is already running for this checkout." }
}

function Get-ImsStopPath {
    param([Collections.IDictionary]$State)
    return Join-Path $script:ImsDevDirectory "stop-$($State.Token)"
}

function Get-ImsComposeProject {
    param([string]$Mode, [string]$Database)

    $path = $script:ImsRepository
    if ($IsWindows) { $path = $path.ToLowerInvariant() }
    $sha = [Security.Cryptography.SHA256]::Create()
    try { $hash = [BitConverter]::ToString($sha.ComputeHash([Text.Encoding]::UTF8.GetBytes($path))).Replace('-', '') }
    finally { $sha.Dispose() }
    return "ims-dev-$Mode-$Database-$($hash.Substring(0, 12))".ToLowerInvariant()
}

function Get-ImsComposeArguments {
    param([string]$Mode, [string]$Database)

    $project = Get-ImsComposeProject $Mode $Database
    $file = if ($Database -eq 'Neon') { 'infra/compose.neon.yaml' } else { 'infra/compose.yaml' }
    $arguments = @('compose', '-p', $project, '-f', (Join-Path $script:ImsRepository $file))
    if ($Mode -eq 'Docker' -and $Database -eq 'Local') { $arguments += @('--profile', 'app') }
    return $arguments
}

function Get-ImsComposeDefaults {
    # Compose still parses required local variables for builds and shutdown.
    return @{
        COMPOSE_DISABLE_ENV_FILE = '1'
        IMS_POSTGRES_ADMIN_PASSWORD = 'unused-by-this-command'
        IMS_POSTGRES_MIGRATOR_PASSWORD = 'unused-by-this-command'
        IMS_POSTGRES_RUNTIME_PASSWORD = 'unused-by-this-command'
    }
}

function Stop-ImsResources {
    param([Collections.IDictionary]$State, [string[]]$ChildCleanupErrors = @())

    $cleanupErrors = [Collections.Generic.List[string]]::new()
    $cleanupErrors.AddRange($ChildCleanupErrors)
    foreach ($identity in $State.Children) {
        try {
            $child = Find-ImsProcess $identity
            if ($null -ne $child) { Stop-ImsProcess $child }
        }
        catch { $cleanupErrors.Add("Could not stop tracked process $($identity.Pid).") }
    }
    if ($State.ComposeStarted) {
        try {
            $docker = Get-ImsTool docker
            $engine = Invoke-ImsProcess $docker @('info', '--format', '{{.ID}}') 'Docker engine lookup' -Capture -TimeoutSeconds 10
            if (-not $State.DockerEngine -or $engine.Trim() -ne $State.DockerEngine) {
                throw 'The Docker engine has changed since launch. Switch to the original Docker context before stopping this stack.'
            }
            $arguments = (Get-ImsComposeArguments $State.Mode $State.Database) + 'down'
            Invoke-ImsProcess $docker $arguments 'Compose shutdown' (Get-ImsComposeDefaults) -TimeoutSeconds 45
        }
        catch { $cleanupErrors.Add($_.Exception.Message) }
    }
    Remove-Item -LiteralPath (Get-ImsStopPath $State) -Force -ErrorAction Ignore
    if ($cleanupErrors.Count) { throw ($cleanupErrors -join ' ') }
    Remove-Item -LiteralPath (Get-ImsStatePath $State.Mode) -Force -ErrorAction Ignore
}
