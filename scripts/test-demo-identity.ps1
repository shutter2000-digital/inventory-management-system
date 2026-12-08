# Runs the demo credential browser test against temporary PostgreSQL and loopback services.
# Run in a fresh PowerShell process from a checkout with the documented dependencies installed.
$ErrorActionPreference = 'Stop'

function Confirm-NativeExit([string]$Operation) {
    if ($LASTEXITCODE -ne 0) { throw "$Operation failed with exit $LASTEXITCODE" }
}

Push-Location (Join-Path $PSScriptRoot '..')
try {
    dotnet build backend/src/Inventory.Api -c Release --no-restore
    Confirm-NativeExit 'Backend build'

    $tag = [guid]::NewGuid().ToString('N')
    $directory = Join-Path (Get-Location) "private/demo-identity-$tag"
    New-Item -ItemType Directory -Path $directory | Out-Null
    $envFile = Join-Path $directory 'disposable.env'
    $adminPassword = [guid]::NewGuid().ToString('N')
    $migratorPassword = [guid]::NewGuid().ToString('N')
    $runtimePassword = [guid]::NewGuid().ToString('N')
    @('IMS_POSTGRES_DATABASE=ims_demo', 'IMS_POSTGRES_PORT=55932',
        "IMS_POSTGRES_ADMIN_PASSWORD=$adminPassword", "IMS_POSTGRES_MIGRATOR_PASSWORD=$migratorPassword",
        "IMS_POSTGRES_RUNTIME_PASSWORD=$runtimePassword") | Set-Content -LiteralPath $envFile -Encoding ascii
    $compose = @('compose', '--project-name', "ims-demo-$($tag.Substring(0,10))", '--env-file', $envFile, '-f', 'infra/compose.yaml')
    $assembly = (Resolve-Path 'backend/src/Inventory.Api/bin/Release/net10.0/Inventory.Api.dll').Path
    $api = $null
    $vite = $null
    try {
        # Compose prioritizes shell values over the explicit env file.
        foreach ($name in @('IMS_POSTGRES_DATABASE', 'IMS_POSTGRES_PORT', 'IMS_POSTGRES_ADMIN_PASSWORD',
            'IMS_POSTGRES_MIGRATOR_PASSWORD', 'IMS_POSTGRES_RUNTIME_PASSWORD', 'COMPOSE_PROFILES')) {
            Remove-Item "Env:$name" -ErrorAction SilentlyContinue
        }
        docker @compose up -d --wait postgres
        Confirm-NativeExit 'Start disposable PostgreSQL'
        $env:ConnectionStrings__InventoryMigrations = "Host=127.0.0.1;Port=55932;Database=ims_demo;Username=ims_migrator;Password=$migratorPassword"
        $env:ConnectionStrings__InventoryRuntime = "Host=127.0.0.1;Port=55932;Database=ims_demo;Username=ims_runtime;Password=$runtimePassword"
        $env:ASPNETCORE_ENVIRONMENT = 'Development'
        $env:DOTNET_ENVIRONMENT = 'Development'
        $env:Authentication__DataProtectionKeyPath = Join-Path $directory 'keys'
        dotnet $assembly --migrate
        Confirm-NativeExit 'Migrate disposable database'
        Remove-Item Env:ConnectionStrings__InventoryMigrations
        $env:IMS_E2E_AUTH_USERNAME = 'demo-admin'
        $env:IMS_E2E_AUTH_PASSWORD = 'Synthetic!Temp1' + [guid]::NewGuid().ToString('N')
        $env:Identity__Bootstrap__Username = $env:IMS_E2E_AUTH_USERNAME
        $env:Identity__Bootstrap__DisplayName = 'Synthetic Demo Administrator'
        $env:Identity__Bootstrap__Password = $env:IMS_E2E_AUTH_PASSWORD
        dotnet $assembly --bootstrap-admin
        Confirm-NativeExit 'Bootstrap demo administrator'
        Get-Content -Raw tests/e2e/fixtures/demo-role-approver.sql | docker @compose exec -T postgres psql -qX -U ims_admin -d ims_demo
        Confirm-NativeExit 'Seed synthetic Management Approver'
        Remove-Item Env:Identity__Bootstrap__Password
        $env:Identity__DemoCredentialHandoff = 'true'
        $env:ASPNETCORE_URLS = 'http://127.0.0.1:5092'
        $api = Start-Process dotnet -ArgumentList ('"' + $assembly + '"') -PassThru -WindowStyle Hidden `
            -RedirectStandardOutput (Join-Path $directory 'api.stdout.log') `
            -RedirectStandardError (Join-Path $directory 'api.stderr.log')
        $env:VITE_IMS_DEMO_IDENTITY = 'true'
        $env:VITE_API_PROXY_TARGET = $env:ASPNETCORE_URLS
        $vite = Start-Process node -ArgumentList @('node_modules/vite/bin/vite.js', '--host', '127.0.0.1', '--port', '5192', '--strictPort') `
            -WorkingDirectory (Resolve-Path frontend).Path -PassThru -WindowStyle Hidden `
            -RedirectStandardOutput (Join-Path $directory 'vite.stdout.log') `
            -RedirectStandardError (Join-Path $directory 'vite.stderr.log')
        $env:IMS_E2E_BASE_URL = 'http://127.0.0.1:5192'
        $env:IMS_E2E_DEMO_IDENTITY = 'true'
        $ready = $false
        for ($attempt = 0; $attempt -lt 24; $attempt++) {
            try {
                $null = Invoke-WebRequest "$env:IMS_E2E_BASE_URL/health/live" -UseBasicParsing -TimeoutSec 2
                $ready = $true
                break
            } catch { Start-Sleep -Seconds 1 }
        }
        if (!$ready) { throw "Demo stack did not start. See $directory." }
        pnpm.cmd --dir tests/e2e test:auth-ui demo-credentials.spec.ts
        Confirm-NativeExit 'Playwright demo identity'
        Get-Content -Raw tests/e2e/fixtures/demo-role-evidence.sql | docker @compose exec -T postgres psql -X -U ims_admin -d ims_demo
        Confirm-NativeExit 'Verify PostgreSQL role audit evidence'
    } finally {
        if ($vite -and !$vite.HasExited) { Stop-Process -InputObject $vite }
        if ($api -and !$api.HasExited) { Stop-Process -InputObject $api }
        docker @compose down --volumes
        Remove-Item -LiteralPath $envFile -ErrorAction SilentlyContinue
    }
} finally {
    Pop-Location
}
