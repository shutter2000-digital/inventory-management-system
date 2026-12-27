#Requires -Version 7.3
# Run in a fresh pwsh process. All credentials, database and key volumes are specific to this run.
[CmdletBinding(DefaultParameterSetName='Staff')]
param(
    [Parameter(ParameterSetName='Staff')][ValidateSet('chromium', 'chrome', 'msedge')][string]$Channel = 'chromium',
    [Parameter(ParameterSetName='Staff')][string]$Grep,
    [Parameter(ParameterSetName='Contract', Mandatory)][switch]$Contract
)
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true
$project = 'ims-browser-' + [guid]::NewGuid().ToString('N')
$stack = @('compose', '--project-name', $project, '--env-file', '.env.example',
    '-f', 'infra/compose.yaml', '-f', 'infra/compose.browser-images.yaml', '--profile', 'app')
if (!$Contract) { $stack += @('-f', 'infra/compose.browser-tests.yaml') }
$env:IMS_POSTGRES_DATABASE = if ($Contract) { 'ims_e2e' } else { 'ims_e2e_ui' }
$env:IMS_POSTGRES_ADMIN_PASSWORD = [guid]::NewGuid().ToString('N')
$env:IMS_POSTGRES_MIGRATOR_PASSWORD = [guid]::NewGuid().ToString('N')
$env:IMS_POSTGRES_RUNTIME_PASSWORD = [guid]::NewGuid().ToString('N')
$env:IMS_WEB_PORT = '0'
$env:IMS_POSTGRES_PORT = '0'
$env:IMS_E2E_CHANNEL = if ($Channel -ne 'chromium') { $Channel }
$env:IMS_E2E_DEMO_IDENTITY = 'false'
$env:Identity__Bootstrap__Username = 'ims-e2e-admin'
$env:Identity__Bootstrap__DisplayName = 'Synthetic Browser Administrator'
$env:Identity__Bootstrap__Password = 'Synthetic!Temp1' + [guid]::NewGuid().ToString('N')

Push-Location (Join-Path $PSScriptRoot '..')
try {
    docker @stack build api web
    docker @stack run --rm migrate
    docker @stack up --no-build --wait --wait-timeout 90 web
    $origin = docker @stack port web 8080
    if ($origin -notmatch '^127\.0\.0\.1:\d+$') { throw 'Expected a disposable loopback web binding.' }
    $env:IMS_E2E_BASE_URL = "http://$origin"
    Invoke-RestMethod "$env:IMS_E2E_BASE_URL/health/live" -MaximumRetryCount 10 -RetryIntervalSec 1 | Out-Null
    for ($attempt = 1; $attempt -le 10; $attempt++) {
        try {
            docker @stack exec -T web wget -qO- -T 5 http://api:8080/health/ready
            break
        } catch {
            if ($attempt -eq 10) { throw }
            Start-Sleep -Seconds 2
        }
    }
    $pnpm = if ($IsWindows) { 'pnpm.cmd' } else { 'pnpm' }
    if ($Contract) { & $pnpm --dir tests/e2e test }
    docker @stack exec -T -e Identity__Bootstrap__Username -e Identity__Bootstrap__DisplayName -e Identity__Bootstrap__Password api dotnet Inventory.Api.dll --bootstrap-admin
    $env:IMS_E2E_AUTH_USERNAME = $env:Identity__Bootstrap__Username
    $env:IMS_E2E_AUTH_PASSWORD = $env:Identity__Bootstrap__Password
    if ($Contract) {
        & $pnpm --dir tests/e2e test:auth-contract
        return
    }
    Get-Content -Raw tests/e2e/fixtures/staff-roles.sql | docker @stack exec -T postgres psql -qX -U ims_admin -d ims_e2e_ui
    if ($Grep) {
        & $pnpm --dir tests/e2e test:auth-ui --grep $Grep
        return
    }

    $directory = New-Item -ItemType Directory -Path "private/$project"
    $env:IMS_E2E_GATE1_TAG = [guid]::NewGuid().ToString('N').Substring(0, 6).ToUpperInvariant()
    $env:IMS_E2E_GATE2_TAG = [guid]::NewGuid().ToString('N').Substring(0, 6).ToUpperInvariant()
    $env:IMS_E2E_RECONCILIATION_TAG = [guid]::NewGuid().ToString('N').Substring(0, 6).ToUpperInvariant()
    $env:IMS_E2E_STOCK_CONTROL_TAG = [guid]::NewGuid().ToString('N').Substring(0, 6).ToUpperInvariant()
    $env:IMS_E2E_GATE2_EVIDENCE_DIR = $directory.FullName
    $env:IMS_E2E_RECONCILIATION_EVIDENCE_DIR = $directory.FullName
    $env:IMS_E2E_STOCK_CONTROL_EVIDENCE_DIR = $directory.FullName
    & $pnpm --dir tests/e2e test:auth-ui

    function Read-OperationKey([string]$file, [string]$key) {
        $value = (Get-Content -Raw (Join-Path $directory "$file-keys.json") | ConvertFrom-Json).$key
        return [guid]::Parse($value).ToString()
    }
    function Test-StockEvidence([string]$name, [hashtable]$variables) {
        $options = foreach ($pair in $variables.GetEnumerator()) { '-v'; "$($pair.Key)=$($pair.Value)" }
        $result = Get-Content -Raw "tests/e2e/fixtures/$name-evidence.sql" |
            docker @stack exec -T postgres psql -qXAt -U ims_admin -d ims_e2e_ui @options
        $result | Set-Content (Join-Path $directory "$name.txt")
        Write-Host "Verified $name in PostgreSQL."
    }
    Test-StockEvidence 'gate-1' @{ gate1_tag = $env:IMS_E2E_GATE1_TAG }
    Test-StockEvidence 'gate-2' @{
        gate2_tag = $env:IMS_E2E_GATE2_TAG
        rejected_issue_key = Read-OperationKey 'mixed-issue' 'rejected'
        rejected_return_key = Read-OperationKey 'return' 'rejected'
        rejected_closure_key = Read-OperationKey 'closure' 'rejected'
        replayed_return_key = Read-OperationKey 'return' 'replayed'
    }
    Test-StockEvidence 'reconciliation' @{
        reconciliation_tag = $env:IMS_E2E_RECONCILIATION_TAG
        self_key = Read-OperationKey 'positive' 'self'
        reservation_conflict_key = Read-OperationKey 'reserved' 'conflict'
        stale_key = Read-OperationKey 'stale' 'stale'
        replay_key = Read-OperationKey 'decimal' 'replay'
    }
    Test-StockEvidence 'stock-controls' @{
        control_tag = $env:IMS_E2E_STOCK_CONTROL_TAG
        unsafe_key = Read-OperationKey 'write-off' 'unsafe'
        write_off_replay = Read-OperationKey 'write-off' 'replay'
        excess_return_key = Read-OperationKey 'waste' 'tooMany'
        waste_replay = Read-OperationKey 'waste' 'replay'
    }
    Write-Host "Synthetic evidence saved under $directory."
} finally {
    try { docker @stack down --volumes } finally { Pop-Location }
}
