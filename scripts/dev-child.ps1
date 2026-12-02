#Requires -Version 7.0
$ErrorActionPreference = 'Stop'

# The Windows controller attaches this worker to its job before opening the gate.
if ([Console]::ReadLine() -ne 'start') { exit 1 }
$invocation = $env:IMS_DEV_CHILD_COMMAND | ConvertFrom-Json
Remove-Item Env:IMS_DEV_CHILD_COMMAND

$info = [Diagnostics.ProcessStartInfo]::new($invocation.Executable)
$info.UseShellExecute = $false
$info.CreateNoWindow = $true
$info.RedirectStandardInput = $true
$info.RedirectStandardOutput = $true
$info.RedirectStandardError = $true
if ($invocation.CommandLine) { $info.Arguments = $invocation.CommandLine }
else {
    foreach ($argument in $invocation.Arguments) { $info.ArgumentList.Add($argument) }
}

$process = [Diagnostics.Process]::Start($info)
try {
    $process.StandardInput.Close()
    $output = $process.StandardOutput.BaseStream.CopyToAsync([Console]::OpenStandardOutput())
    $errors = $process.StandardError.BaseStream.CopyToAsync([Console]::OpenStandardError())
    $process.WaitForExit()
    [Threading.Tasks.Task]::WaitAll(@($output, $errors))
    exit $process.ExitCode
}
finally { $process.Dispose() }
