#Requires -Version 7.0
[CmdletBinding()]
param(
    [ValidateSet('Neon', 'Local')][string]$Database = 'Neon',
    [string]$EnvFile = (Join-Path (Split-Path -Parent $PSScriptRoot) '.env')
)

$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'dev-common.ps1')

$script:ImsSettings = Read-ImsSettings ($ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($EnvFile))
$variables = if ($Database -eq 'Neon') {
    @{
        IMS_SEED_ConnectionStrings__InventoryRuntime = Get-ImsSetting 'ConnectionStrings__InventoryRuntime'
        IMS_SEED_DATABASE_URL = Get-ImsSetting 'DATABASE_URL'
        IMS_SEED_NEON_BRANCH_ID = Get-ImsSetting 'IMS_NEON_SEED_BRANCH_ID'
    }
}
else {
    @{
        IMS_SEED_LOCAL_DATABASE = Get-ImsSetting 'IMS_POSTGRES_DATABASE' 'ims_dev'
        IMS_SEED_LOCAL_PORT = [string](Get-ImsPort 'IMS_POSTGRES_PORT' 55432)
        IMS_SEED_LOCAL_PASSWORD = Get-ImsSetting 'IMS_POSTGRES_RUNTIME_PASSWORD'
    }
}

$dotnet = Get-ImsTool 'dotnet'
$source = Join-Path $PSScriptRoot 'seed-test-accounts.cs'
$credentials = Join-Path $script:ImsDevDirectory 'test-accounts'
$arguments = @('run', '--file', $source, '-c', 'Release', '--no-launch-profile', '--', $Database, $credentials)
Invoke-ImsProcess $dotnet $arguments 'Test account seed' $variables
