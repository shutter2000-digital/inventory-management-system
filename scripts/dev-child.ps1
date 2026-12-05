#Requires -Version 5.1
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
$info.Arguments = $invocation.Arguments

$process = [Diagnostics.Process]::Start($info)
try {
    $process.StandardInput.Close()
    $output = $process.StandardOutput.BaseStream.CopyToAsync([Console]::OpenStandardOutput())
    $errors = $process.StandardError.BaseStream.CopyToAsync([Console]::OpenStandardError())
    $process.WaitForExit()
    [Threading.Tasks.Task]::WaitAll([Threading.Tasks.Task[]]@($output, $errors))
    exit $process.ExitCode
}
finally { $process.Dispose() }
