#Requires -Version 7.0
[CmdletBinding()]
param([ValidateSet('Host', 'Docker')][string]$Mode = 'Host')

$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'dev-common.ps1')

$state = Read-ImsState $Mode
if ($null -eq $state) {
    Write-Host "No $Mode development services are tracked for this checkout."
    return
}

$owner = Find-ImsProcess $state.Owner
if ($null -ne $owner) {
    try {
        [IO.File]::WriteAllText((Get-ImsStopPath $state), '')
        $timer = [Diagnostics.Stopwatch]::StartNew()
        while (-not $owner.HasExited -and $timer.Elapsed.TotalSeconds -lt 60) {
            $current = Read-ImsState $Mode
            if ($null -eq $current -or $current.Token -ne $state.Token) {
                Write-Host "Stopped $Mode development services."
                return
            }
            if ($null -eq $current.Owner) { break }
            Start-Sleep -Milliseconds 200
        }
    }
    finally { $owner.Dispose() }
}

$lock = Open-ImsLock $Mode
try {
    $current = Read-ImsState $Mode
    if ($null -ne $current -and $current.Token -eq $state.Token) { Stop-ImsResources $current }
    Write-Host "Stopped $Mode development services."
}
finally { $lock.Dispose() }
