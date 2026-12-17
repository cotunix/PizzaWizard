# Starts the order service (API) and the order builder (web UI) in the background, then runs the
# kitchen console in this window. Press Q in the kitchen console (or Ctrl+C) to stop everything.
#   API:      http://localhost:5135
#   Web UI:   http://localhost:5200
#   Logs:     logs\api.log, logs\web.log
#
# Use -NoKitchen to run just the API and web UI (Ctrl+C to stop).
param([switch]$NoKitchen)

$ErrorActionPreference = "Stop"
$root = $PSScriptRoot
$logs = Join-Path $root "logs"

Write-Host "Building..." -ForegroundColor Cyan
dotnet build "$root\PizzaWizard.slnx" --nologo -v quiet
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

New-Item -ItemType Directory -Force -Path $logs | Out-Null

# Run the built apps directly (not "dotnet run") so stopping them doesn't leave child processes behind.
$env:ASPNETCORE_ENVIRONMENT = "Development"
$api = Start-Process dotnet -PassThru -NoNewWindow -WorkingDirectory $root `
    -ArgumentList "bin\Debug\net11.0\PizzaWizard.dll", "--urls", "http://localhost:5135" `
    -RedirectStandardOutput "$logs\api.log" -RedirectStandardError "$logs\api.errors.log"
$web = Start-Process dotnet -PassThru -NoNewWindow -WorkingDirectory "$root\PizzaWizard.Web" `
    -ArgumentList "bin\Debug\net11.0\PizzaWizard.Web.dll", "--urls", "http://localhost:5200" `
    -RedirectStandardOutput "$logs\web.log" -RedirectStandardError "$logs\web.errors.log"

Write-Host ""
Write-Host "Order service: http://localhost:5135   (log: logs\api.log)" -ForegroundColor Green
Write-Host "Order builder: http://localhost:5200   (log: logs\web.log)" -ForegroundColor Green

Start-Sleep -Seconds 2
Start-Process "http://localhost:5200"

try {
    if ($NoKitchen) {
        Write-Host "Press Ctrl+C to stop." -ForegroundColor Yellow
        Wait-Process -Id $api.Id, $web.Id
    }
    else {
        & dotnet "$root\PizzaWizard.Kitchen\bin\Debug\net11.0\PizzaWizard.Kitchen.dll" "http://localhost:5135"
    }
}
finally {
    foreach ($p in @($api, $web)) {
        if ($p -and -not $p.HasExited) { Stop-Process -Id $p.Id -Force -ErrorAction SilentlyContinue }
    }
    Write-Host "Stopped the order service and the order builder."
}
