#!/usr/bin/env bash
set -euo pipefail

required=(
  AZURE_RESOURCE_GROUP_NAME
  AZURE_SUBSCRIPTION_ID
  FUNCTION_APP_NAME
  STORAGE_ACCOUNT_NAME
  APPLICATION_INSIGHTS_NAME
  DATAVERSE_MANAGED_IDENTITY_CLIENT_ID
  AGENT_MANAGED_IDENTITY_CLIENT_ID
  APIM_SERVICE_NAME
  DATAVERSE_SERVICE_URL
  BOT_APIM_SERVICE_NAME
  BOT_WEB_APP_BASE_ADDRESS
  WELCOME_IMAGE_URL
  TIMESHEET_LIMITATION_DAY_OF_MONTH
  FOUNDRY_PROJECT_ENDPOINT
  FOUNDRY_OPENAI_ENDPOINT
  FOUNDRY_CHAT_DEPLOYMENT_NAME
  FOUNDRY_VOICE_DEPLOYMENT_NAME
  AGENT_SIGN_IN_CLIENT_ID
  AGENT_TOKEN_ENCRYPTION_KEY
  TIMESHEET_API_AUDIENCE
  TIMESHEET_API_PATH
  TIMESHEET_SWAGGER_SUBSCRIPTION_KEY
)

for variable in "${required[@]}"; do
  [[ -n "${!variable:-}" ]] || { echo "Missing $variable" >&2; exit 1; }
done

# An unset GitHub variable leaves an existing Azure override untouched.
message_settings=()
add_message_limit() {
  local name="$1" key="$2" value="${!1:-}"
  [[ -n "$value" ]] || return 0
  if [[ ! "$value" =~ ^[1-9][0-9]{0,9}$ ]] || (( value > 2147483647 )); then
    echo "$name must be a positive 32-bit integer" >&2
    exit 1
  fi
  message_settings+=("Agent__Message__${key}=$value")
}

add_message_limit AGENT_MAX_TEXT_LENGTH MaxTextLength
add_message_limit AGENT_MAX_SCHEDULED_REQUEST_LENGTH MaxScheduledRequestLength
add_message_limit AGENT_MAX_SCHEDULED_REQUEST_COUNT MaxScheduledRequestCount
add_message_limit AGENT_MAX_RULE_LENGTH MaxRuleLength
add_message_limit AGENT_MAX_RULE_COUNT MaxRuleCount

storage_key="$(az storage account keys list \
  --resource-group "$AZURE_RESOURCE_GROUP_NAME" \
  --account-name "$STORAGE_ACCOUNT_NAME" \
  --query '[0].value' \
  --output tsv \
  --only-show-errors)"
[[ -n "$storage_key" ]] || { echo 'Storage account key was not found' >&2; exit 1; }

storage_connection="DefaultEndpointsProtocol=https;AccountName=$STORAGE_ACCOUNT_NAME;AccountKey=$storage_key;EndpointSuffix=core.windows.net"
insights_connection="$(az monitor app-insights component show \
  --resource-group "$AZURE_RESOURCE_GROUP_NAME" \
  --app "$APPLICATION_INSIGHTS_NAME" \
  --query connectionString \
  --output tsv \
  --only-show-errors)"
[[ -n "$insights_connection" ]] || { echo 'Application Insights connection string was not found' >&2; exit 1; }

# The agent: the chat model, user sign-in and the Timesheet API as an agent tool.
sign_in_tenant_id="$(az account show --query tenantId --output tsv --only-show-errors)"
shared_apim_address="https://${APIM_SERVICE_NAME}.azure-api.net"
timesheet_api_path="${TIMESHEET_API_PATH#/}"

agent_settings=(
  "${message_settings[@]}"
  "Agent__Foundry__ProjectEndpoint=$FOUNDRY_PROJECT_ENDPOINT"
  "Agent__Foundry__ModelId=$FOUNDRY_CHAT_DEPLOYMENT_NAME"
  "Agent__Foundry__ManagedIdentityClientId=$AGENT_MANAGED_IDENTITY_CLIENT_ID"
  "Agent__Voice__Endpoint=$FOUNDRY_OPENAI_ENDPOINT"
  "Agent__Voice__DeploymentName=$FOUNDRY_VOICE_DEPLOYMENT_NAME"
  "Agent__Voice__ModelId=${FOUNDRY_VOICE_MODEL_NAME:-$FOUNDRY_VOICE_DEPLOYMENT_NAME}"
  "Agent__SignIn__TenantId=$sign_in_tenant_id"
  "Agent__SignIn__ClientId=$AGENT_SIGN_IN_CLIENT_ID"
  "Agent__SignIn__RedirectUri=https://${BOT_APIM_SERVICE_NAME}.azure-api.net/oauth2/callback"
  "Agent__SignIn__TokenEncryptionKey=$AGENT_TOKEN_ENCRYPTION_KEY"
  'Agent__Tools__0__Name=Timesheet'
  'Agent__Tools__0__Type=OpenApi'
  "Agent__Tools__0__Url=${shared_apim_address}/swagger/${TIMESHEET_SWAGGER_NAME:-timesheet}/swagger.json"
  "Agent__Tools__0__BaseAddress=${shared_apim_address}/${timesheet_api_path%/}/"
  "Agent__Tools__0__Audience=$TIMESHEET_API_AUDIENCE"
  "Agent__Tools__0__SpecificationSubscriptionKey=$TIMESHEET_SWAGGER_SUBSCRIPTION_KEY"
)

# The health check of the bot also asks the health check of the Timesheet API, published by the shared Health Check API.
# Without the key the bot does not check the Timesheet API; the other checks still work.
if [[ -n "${TIMESHEET_HEALTH_SUBSCRIPTION_KEY:-}" ]]; then
  agent_settings+=(
    "Agent__Health__TimesheetUrl=${shared_apim_address}/health/${TIMESHEET_HEALTH_NAME:-timesheet}"
    "Agent__Health__SubscriptionKey=$TIMESHEET_HEALTH_SUBSCRIPTION_KEY"
  )
else
  echo '::warning::TIMESHEET_HEALTH_SUBSCRIPTION_KEY is not set: the health check of the bot does not check the Timesheet API.'
fi

# The prompt blob lives in the storage account of the Function App. The names match publish-agent-prompt.sh.
agent_settings+=(
  "Agent__Prompt__ContainerName=${AGENT_PROMPT_CONTAINER_NAME:-agent}"
  "Agent__Prompt__BlobName=${AGENT_PROMPT_BLOB_NAME:-AgentSystem.md}"
)

# All operations of the API are available to the model except the excluded ones. The defaults exclude operations
# that make no sense in a chat (the Mini App sign-in and sign-out), return too much data or have no described request.
add_operations() {
  local setting="$1" operations index
  read -r -a operations <<< "$2"
  for index in "${!operations[@]}"; do
    agent_settings+=("Agent__Tools__0__${setting}__${index}=${operations[$index]}")
  done
}

add_operations AllowedOperations "${TIMESHEET_ALLOWED_OPERATIONS:-}"
add_operations ExcludedOperations "${TIMESHEET_EXCLUDED_OPERATIONS:-sign-in-user sign-out-user get-last-projects subscribe-to-notifications}"

# Only these operations are executed right away. Every other operation, including one added to the API later,
# is executed after the user presses the Confirm button.
add_operations NoConfirmationOperations "${TIMESHEET_NO_CONFIRMATION_OPERATIONS:-get-periods get-tags get-timesheets search-users get-timesheets-by-users get-pto-requests get-projects search-projects get-profile get-subscriptions update-profile}"

# After these operations the bot reads the user settings (the language) from Dataverse again.
add_operations UserSettingsOperations "${TIMESHEET_USER_SETTINGS_OPERATIONS:-update-profile}"

# The Outlook calendar MCP server is an optional second tool: an environment without CALENDAR_MCP_URL has no calendar.
# The server takes the user token issued for the sign-in application itself and exchanges it for a Microsoft Graph token.
if [[ -n "${CALENDAR_MCP_URL:-}" ]]; then
  agent_settings+=(
    'Agent__Tools__1__Name=Calendar'
    'Agent__Tools__1__Type=Mcp'
    "Agent__Tools__1__Url=$CALENDAR_MCP_URL"
    "Agent__Tools__1__Audience=${CALENDAR_MCP_AUDIENCE:-api://$AGENT_SIGN_IN_CLIENT_ID}"
    # When the calendar server is not available the bot keeps working without the calendar
    'Agent__Tools__1__IsOptional=true'
  )

  # Reading the calendar, finding people and reading their free and busy time run right away;
  # creating, changing, cancelling and answering need the button
  read -r -a calendar_operations <<< "${CALENDAR_NO_CONFIRMATION_OPERATIONS:-list_meetings find_people get_meeting get_my_profile get_schedule}"
  for index in "${!calendar_operations[@]}"; do
    agent_settings+=("Agent__Tools__1__NoConfirmationOperations__${index}=${calendar_operations[$index]}")
  done
fi

# The production calendar is an optional third tool: an environment without PRODUCTION_CALENDAR_PATH has none.
# It answers whether a day or the days of a period are working days. Its OpenAPI specification is published by the shared
# Swagger API, like the Timesheet one, and is read with the same key. The API itself is called with the subscription key
# of the bot, without a user token.
# The index is fixed: the bot reads the tools in order and a gap left by an absent Outlook calendar is harmless.
if [[ -n "${PRODUCTION_CALENDAR_PATH:-}" ]]; then
  [[ -n "${PRODUCTION_CALENDAR_SUBSCRIPTION_KEY:-}" ]] ||
    { echo 'Missing PRODUCTION_CALENDAR_SUBSCRIPTION_KEY: it is required when PRODUCTION_CALENDAR_PATH is set' >&2; exit 1; }

  production_calendar_path="${PRODUCTION_CALENDAR_PATH#/}"
  agent_settings+=(
    'Agent__Tools__2__Name=ProductionCalendar'
    'Agent__Tools__2__Type=OpenApi'
    "Agent__Tools__2__Url=${shared_apim_address}/swagger/production-calendar/swagger.json"
    "Agent__Tools__2__BaseAddress=${shared_apim_address}/${production_calendar_path%/}/"
    "Agent__Tools__2__SubscriptionKey=$PRODUCTION_CALENDAR_SUBSCRIPTION_KEY"
    "Agent__Tools__2__SpecificationSubscriptionKey=$TIMESHEET_SWAGGER_SUBSCRIPTION_KEY"
    # When the production calendar is not available the bot keeps working without it
    'Agent__Tools__2__IsOptional=true'
  )

  # The model gets only the operations that read the calendar, and they run right away. The operation that rewrites
  # a year and any operation added to the API later stay hidden from the model
  production_calendar_operations=(get-production-calendar-day get-production-calendar-days)
  for index in "${!production_calendar_operations[@]}"; do
    agent_settings+=(
      "Agent__Tools__2__AllowedOperations__${index}=${production_calendar_operations[$index]}"
      "Agent__Tools__2__NoConfirmationOperations__${index}=${production_calendar_operations[$index]}"
    )
  done
fi

# The Yandex connection pilot is optional: an environment without YANDEX_ORGANIZATION_ID has no Yandex access,
# and the settings of a previously enabled pilot are deleted below. The settings themselves are listed
# in the Yandex connection section of the root README.
if [[ -n "${YANDEX_ORGANIZATION_ID:-}" ]]; then
  for variable in YANDEX_YC_EXECUTABLE YANDEX_WIKI_PAGE_READ_TOOL YANDEX_CONNECT_PUBLIC_ORIGIN \
    YANDEX_CONNECT_FEDERATION_ID YANDEX_CONNECT_CREDENTIAL_DIRECTORY; do
    [[ -n "${!variable:-}" ]] || { echo "Missing $variable: it is required when YANDEX_ORGANIZATION_ID is set" >&2; exit 1; }
  done

  agent_settings+=(
    "Agent__Yandex__OrganizationId=$YANDEX_ORGANIZATION_ID"
    "Agent__Yandex__YcExecutable=$YANDEX_YC_EXECUTABLE"
    "Agent__Yandex__Wiki__PageReadTool=$YANDEX_WIKI_PAGE_READ_TOOL"
    "Agent__Yandex__Connect__PublicOrigin=$YANDEX_CONNECT_PUBLIC_ORIGIN"
    "Agent__Yandex__Connect__FederationId=$YANDEX_CONNECT_FEDERATION_ID"
    "Agent__Yandex__Connect__CredentialDirectory=$YANDEX_CONNECT_CREDENTIAL_DIRECTORY"
  )

  # An enabled pilot without enrolled users is meaningless, and every user needs all three values: the Telegram
  # sender ID, the profile name in the yc CLI store and the Yandex Cloud user ID the identity is checked against.
  # The loop reads consecutive indices and stops at the first index with no user variables at all.
  yandex_user_index=0
  while true; do
    user_id_variable="YANDEX_USER_${yandex_user_index}_TELEGRAM_ID"
    user_profile_variable="YANDEX_USER_${yandex_user_index}_PROFILE"
    user_cloud_id_variable="YANDEX_USER_${yandex_user_index}_CLOUD_USER_ID"
    user_id="${!user_id_variable:-}"
    user_profile="${!user_profile_variable:-}"
    user_cloud_id="${!user_cloud_id_variable:-}"

    [[ -n "$user_id" || -n "$user_profile" || -n "$user_cloud_id" ]] || break

    [[ -n "$user_id" ]] ||
      { echo "Missing $user_id_variable: it is required when $user_profile_variable or $user_cloud_id_variable is set" >&2; exit 1; }
    [[ -n "$user_profile" ]] ||
      { echo "Missing $user_profile_variable: it is required when $user_id_variable is set" >&2; exit 1; }
    [[ -n "$user_cloud_id" ]] ||
      { echo "Missing $user_cloud_id_variable: it is required when $user_id_variable is set" >&2; exit 1; }

    agent_settings+=(
      "Agent__Yandex__Users__${yandex_user_index}__TelegramUserId=$user_id"
      "Agent__Yandex__Users__${yandex_user_index}__Profile=$user_profile"
      "Agent__Yandex__Users__${yandex_user_index}__CloudUserId=$user_cloud_id"
    )
    yandex_user_index=$((yandex_user_index + 1))
  done

  [[ "$yandex_user_index" -gt 0 ]] ||
    { echo 'Missing YANDEX_USER_0_TELEGRAM_ID: at least one user is required when YANDEX_ORGANIZATION_ID is set' >&2; exit 1; }
fi

# Indexed settings (operation lists, Yandex users) leave stale entries behind when a list becomes shorter
# or is removed. Settings with the given prefix that are not part of the new configuration are deleted before
# the new ones are applied. For the Yandex prefix this also removes every Yandex setting of a previously
# enabled pilot when YANDEX_ORGANIZATION_ID is not set: disabling the pilot is unsetting the variables
# and running a release.
delete_stale_settings() {
  local prefix="$1" existing stale_names name setting is_current
  existing="$(az functionapp config appsettings list \
    --resource-group "$AZURE_RESOURCE_GROUP_NAME" \
    --name "$FUNCTION_APP_NAME" \
    --query "[?starts_with(name, '$prefix')].name" \
    --output tsv \
    --only-show-errors)"
  stale_names=()
  for name in $existing; do
    is_current=false
    for setting in "${agent_settings[@]}"; do
      [[ "${setting%%=*}" == "$name" ]] && { is_current=true; break; }
    done
    [[ "$is_current" == true ]] || stale_names+=("$name")
  done
  if [[ "${#stale_names[@]}" -gt 0 ]]; then
    az functionapp config appsettings delete \
      --resource-group "$AZURE_RESOURCE_GROUP_NAME" \
      --name "$FUNCTION_APP_NAME" \
      --setting-names "${stale_names[@]}" \
      --output none \
      --only-show-errors
  fi
}

delete_stale_settings 'Agent__Tools__'
delete_stale_settings 'Agent__Yandex__'

telegram_subscription_url="https://management.azure.com/subscriptions/$AZURE_SUBSCRIPTION_ID/resourceGroups/$AZURE_RESOURCE_GROUP_NAME/providers/Microsoft.ApiManagement/service/$BOT_APIM_SERVICE_NAME/subscriptions/TelegramApiSubscription/listSecrets?api-version=2024-05-01"
telegram_api_key="$(az rest --method POST --url "$telegram_subscription_url" --query primaryKey --output tsv --only-show-errors)"
[[ -n "$telegram_api_key" ]] || { echo 'Telegram APIM subscription key was not found' >&2; exit 1; }
telegram_base_address="https://${BOT_APIM_SERVICE_NAME}.azure-api.net/telegram/api/"

az functionapp config appsettings set \
  --resource-group "$AZURE_RESOURCE_GROUP_NAME" \
  --name "$FUNCTION_APP_NAME" \
  --settings \
    "FUNCTIONS_EXTENSION_VERSION=~4" \
    "FUNCTIONS_WORKER_RUNTIME=dotnet-isolated" \
    "WEBSITE_USE_PLACEHOLDER_DOTNETISOLATED=1" \
    "SCM_DO_BUILD_DURING_DEPLOYMENT=false" \
    "AzureWebJobsStorage=$storage_connection" \
    "APPLICATIONINSIGHTS_CONNECTION_STRING=$insights_connection" \
    "AZURE_CLIENT_ID=$DATAVERSE_MANAGED_IDENTITY_CLIENT_ID" \
    "BlobBotStorage__AccountName=$STORAGE_ACCOUNT_NAME" \
    "BlobBotStorage__AccountKey=$storage_key" \
    "Dataverse__ServiceUrl=$DATAVERSE_SERVICE_URL" \
    "TelegramBot__ApiKey=$telegram_api_key" \
    "TelegramBot__BaseAddress=$telegram_base_address" \
    "Bot__FileUrlTemplate=${telegram_base_address}{0}" \
    "Bot__WebAppBaseAddress=$BOT_WEB_APP_BASE_ADDRESS" \
    "AgentVoice__MaxFileSizeBytes=5242880" \
    "Welcome__ImageUrl=$WELCOME_IMAGE_URL" \
    "TimesheetEdit__LimitationDayOfMonth=$TIMESHEET_LIMITATION_DAY_OF_MONTH" \
    "${agent_settings[@]}" \
  --output none \
  --only-show-errors

# Settings of the removed Timesheet agent API are deleted, so they do not look like they are still in use.
az functionapp config appsettings delete \
  --resource-group "$AZURE_RESOURCE_GROUP_NAME" \
  --name "$FUNCTION_APP_NAME" \
  --setting-names Agent__Enabled AgentApi__ManagedIdentityClientId AgentApi__Audience AgentApi__BaseAddress Agent__SignIn__ManagedIdentityClientId \
  --output none \
  --only-show-errors

echo "Function App settings configured for $FUNCTION_APP_NAME."
