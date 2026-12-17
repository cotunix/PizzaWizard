#!/usr/bin/env bash
# Starts the order service (API) and the order builder (web UI) together. Ctrl+C stops both.
set -euo pipefail
cd "$(dirname "$0")"

echo "Building..."
dotnet build PizzaWizard.slnx --nologo -v quiet

export ASPNETCORE_ENVIRONMENT=Development
# Run the built apps directly (not "dotnet run") so stopping them doesn't leave child processes behind.
(exec dotnet bin/Debug/net11.0/PizzaWizard.dll --urls http://localhost:5135) &
API=$!
(cd PizzaWizard.Web && exec dotnet bin/Debug/net11.0/PizzaWizard.Web.dll --urls http://localhost:5200) &
WEB=$!
trap 'kill $API $WEB 2>/dev/null || true' EXIT INT TERM

echo
echo "Order service: http://localhost:5135"
echo "Order builder: http://localhost:5200"
echo "Kitchen:       http://localhost:5200/kitchen.html"
echo "Press Ctrl+C to stop both."
wait
