# Starts the order service (API) and the order builder (web UI) together.
# Press Ctrl+C to stop both.
#   API:      http://localhost:5135
#   Web UI:   http://localhost:5200   (kitchen page: http://localhost:5200/kitchen.html)

$ErrorActionPreference = "Stop"
$root = $PSScriptRoot

Write-Host "Building..." -ForegroundColor Cyan
dotnet build "$root\PizzaWizard.slnx" --nologo -v quiet
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

# Run the built apps directly (not "dotnet run") so stopping them doesn't leave child processes behind.
$env:ASPNETCORE_ENVIRONMENT = "Development"
$api = Start-Process dotnet -PassThru -NoNewWindow -WorkingDirectory $root `
    -ArgumentList "bin\Debug\net11.0\PizzaWizard.dll", "--urls", "http://localhost:5135"
$web = Start-Process dotnet -PassThru -NoNewWindow -WorkingDirectory "$root\PizzaWizard.Web" `
    -ArgumentList "bin\Debug\net11.0\PizzaWizard.Web.dll", "--urls", "http://localhost:5200"

Write-Host ""
Write-Host "Order service: http://localhost:5135" -ForegroundColor Green
Write-Host "Order builder: http://localhost:5200" -ForegroundColor Green
Write-Host "Kitchen:       http://localhost:5200/kitchen.html" -ForegroundColor Green
Write-Host "Press Ctrl+C to stop both." -ForegroundColor Yellow

Start-Sleep -Seconds 2
Start-Process "http://localhost:5200"

try {
    Wait-Process -Id $api.Id, $web.Id
}
finally {
    foreach ($p in @($api, $web)) {
        if ($p -and -not $p.HasExited) { Stop-Process -Id $p.Id -Force -ErrorAction SilentlyContinue }
    }
}
