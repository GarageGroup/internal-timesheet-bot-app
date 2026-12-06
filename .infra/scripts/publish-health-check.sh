#!/usr/bin/env bash
set -euo pipefail

# Publishes the health check of the bot in the shared Health Check API of the integration API Management.
# An administrator of the shared API Management runs it once for an environment and again after the key of the
# HealthCheck function is rotated. The delivery workflows do not run it: their identity has no access to the shared
# API Management and does not need it, they only call the published address.
required=(AZURE_SUBSCRIPTION_ID AZURE_RESOURCE_GROUP_NAME FUNCTION_APP_NAME APIM_SERVICE_NAME APIM_RESOURCE_GROUP)
for variable in "${required[@]}"; do
  [[ -n "${!variable:-}" ]] || { echo "Missing $variable" >&2; exit 1; }
done

# The shared API Management may live in another subscription of the same tenant
apim_subscription="${APIM_SUBSCRIPTION_ID:-$AZURE_SUBSCRIPTION_ID}"
health_path="${TIMESHEET_BOT_HEALTH_NAME:-timesheet-bot}"
[[ "$health_path" =~ ^[a-z0-9][a-z0-9-]{0,62}$ ]] || { echo 'TIMESHEET_BOT_HEALTH_NAME must contain lowercase letters, digits and hyphens' >&2; exit 1; }

script_dir="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
action="${1:-deploy}"
case "$action" in
  deploy) command=(create) ;;
  what-if) command=(what-if --result-format ResourceIdOnly) ;;
  *) echo 'Usage: publish-health-check.sh [deploy|what-if]' >&2; exit 1 ;;
esac

az deployment group "${command[@]}" \
  --subscription "$apim_subscription" \
  --resource-group "$APIM_RESOURCE_GROUP" \
  --name "timesheet-bot-health-$health_path" \
  --mode Incremental \
  --template-file "$script_dir/../health-check-api/main.bicep" \
  --parameters \
    "apimServiceName=$APIM_SERVICE_NAME" \
    "functionAppName=$FUNCTION_APP_NAME" \
    "functionResourceGroup=$AZURE_RESOURCE_GROUP_NAME" \
    "functionSubscriptionId=$AZURE_SUBSCRIPTION_ID" \
    "healthPath=$health_path" \
  --query 'properties.outputs.healthAddress.value' \
  --output tsv \
  --only-show-errors
