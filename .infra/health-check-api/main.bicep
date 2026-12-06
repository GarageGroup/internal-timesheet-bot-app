// Publishes the health check of the bot in the shared Health Check API of the integration API Management,
// where every service publishes its health check: GET /health/<healthPath>.
// The template is deployed to the resource group of the shared API Management by an administrator of it.
targetScope = 'resourceGroup'

param apimServiceName string
param functionAppName string
param functionResourceGroup string
param functionSubscriptionId string = subscription().subscriptionId
// The shared API where the services publish their health checks
param healthCheckApiName string = 'health-check-api'
// The segment of the health address: /health/<healthPath>
param healthPath string = 'timesheet-bot'

resource apim 'Microsoft.ApiManagement/service@2024-05-01' existing = {
  name: apimServiceName
}

resource functionApp 'Microsoft.Web/sites@2024-04-01' existing = {
  name: functionAppName
  scope: resourceGroup(functionSubscriptionId, functionResourceGroup)
}

var operationName = '${healthPath}-health'
var keyName = '${operationName}-function-key'

// The key of the HealthCheck function only, not a key of the whole Function App. It is read here,
// so it is never a deployment parameter or an output
resource functionKey 'Microsoft.ApiManagement/service/namedValues@2024-05-01' = {
  parent: apim
  name: keyName
  properties: {
    displayName: keyName
    secret: true
    value: listKeys('${functionApp.id}/functions/HealthCheck', '2024-04-01').default
  }
}

resource healthCheckApi 'Microsoft.ApiManagement/service/apis@2024-05-01' existing = {
  parent: apim
  name: healthCheckApiName
}

resource healthOperation 'Microsoft.ApiManagement/service/apis/operations@2024-05-01' = {
  parent: healthCheckApi
  name: operationName
  properties: {
    displayName: 'Timesheet Bot health'
    description: 'Checks the Timesheet Telegram bot and the services its agent cannot work without.'
    method: 'GET'
    urlTemplate: '/${healthPath}'
    responses: [{ statusCode: 200, description: 'The bot and its required services are healthy.' }]
  }
}

// The subscription key of the caller is not sent to the Function App
resource healthOperationPolicy 'Microsoft.ApiManagement/service/apis/operations/policies@2024-05-01' = {
  parent: healthOperation
  name: 'policy'
  properties: {
    format: 'rawxml'
    value: replace(replace('''
      <policies>
        <inbound>
          <base />
          <set-backend-service base-url="__FUNCTION_URL__" />
          <rewrite-uri template="/health" copy-unmatched-params="false" />
          <set-header name="x-functions-key" exists-action="override">
            <value>{{__FUNCTION_KEY_NAME__}}</value>
          </set-header>
          <set-query-parameter name="code" exists-action="delete" />
          <set-header name="Ocp-Apim-Subscription-Key" exists-action="delete" />
          <set-query-parameter name="subscription-key" exists-action="delete" />
        </inbound>
        <backend><base /></backend>
        <outbound><base /></outbound>
        <on-error><base /></on-error>
      </policies>
      ''', '__FUNCTION_URL__', 'https://${functionApp.properties.defaultHostName}'), '__FUNCTION_KEY_NAME__', functionKey.properties.displayName)
  }
}

output healthAddress string = '${apim.properties.gatewayUrl}/${healthCheckApi.properties.path}/${healthPath}'
