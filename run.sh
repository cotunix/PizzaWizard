#!/usr/bin/env bash
# Starts the order service (API) and the order builder (web UI) in the background, then runs the
# kitchen console in this terminal. Press Q in the kitchen console (or Ctrl+C) to stop everything.
# Logs: logs/api.log, logs/web.log.  Use --no-kitchen to run just the API and web UI.
set -euo pipefail
cd "$(dirname "$0")"

echo "Building..."
dotnet build PizzaWizard.slnx --nologo -v quiet
mkdir -p logs

export ASPNETCORE_ENVIRONMENT=Development
# Run the built apps directly (not "dotnet run") so stopping them doesn't leave child processes behind.
(exec dotnet bin/Debug/net11.0/PizzaWizard.dll --urls http://localhost:5135 >logs/api.log 2>&1) &
API=$!
(cd PizzaWizard.Web && exec dotnet bin/Debug/net11.0/PizzaWizard.Web.dll --urls http://localhost:5200 >../logs/web.log 2>&1) &
WEB=$!
trap 'kill $API $WEB 2>/dev/null || true; echo "Stopped the order service and the order builder."' EXIT

echo
echo "Order service: http://localhost:5135   (log: logs/api.log)"
echo "Order builder: http://localhost:5200   (log: logs/web.log)"

if [[ "${1:-}" == "--no-kitchen" ]]; then
  echo "Press Ctrl+C to stop."
  wait
else
  sleep 2
  dotnet PizzaWizard.Kitchen/bin/Debug/net11.0/PizzaWizard.Kitchen.dll http://localhost:5135
fi
