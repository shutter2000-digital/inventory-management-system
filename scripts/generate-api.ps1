#Requires -Version 7.0

param(
    [switch] $Check,
    [switch] $NoBuild
)

$ErrorActionPreference = 'Stop'
$generator = Join-Path $PSScriptRoot '../frontend/scripts/generate-api.mjs'
$flags = @()
if ($Check) { $flags += '--check' }
if ($NoBuild) { $flags += '--no-build' }
& node $generator @flags
exit $LASTEXITCODE
