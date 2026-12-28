# Инфраструктура и CI/CD Timesheet Telegram Bot

## Что управляется этим проектом

CI/CD бота создаёт или обновляет:

- Linux Function App с .NET 10 isolated;
- System Assigned Managed Identity Function App;
- привязку существующей User Assigned Managed Identity для доступа к Dataverse;
- агентскую User Assigned Managed Identity, Foundry account, project и развёртывания моделей;
- APIM бота в Resource Group приложения, маршруты `/bot/message`, `/oauth2/callback` и `/telegram/api`, named values и подписки;
- Telegram webhook на `/bot/message` после публикации кода;
- App Settings Function App;
- сборку, публикацию ZIP в Blob Storage и развёртывание кода при первом `install`.

CI/CD бота не создаёт и не изменяет:

- App Service Plan, Storage Account, Application Insights и UAMI Dataverse — это общие зависимости,
  создаваемые инфраструктурой Timesheet API;
- App Registration агента, роль `Timesheet.Agent.Invoke` и её назначение агентской UAMI бота —
  всё это настраивает CI/CD API до создания Function App бота;
- Azure Bot resource, Mini App и Static Web App; Telegram webhook направлен прямо в APIM;
- общий Storage Account релизных артефактов.

В Test есть дополнительные старые операции APIM (`provide-claims`, `oauth2/callback`,
`telegram/message/send`). Эти два приложения их не вызывают; `install.yml` настраивает
маршруты, которые реально используют текущий код и Telegram webhook. Существующие старые
операции при повторном `install` не удаляются.

## Workflow

- `build.yml` проверяет Bicep и shell-скрипты, собирает .NET 10 решение и запускает тесты.
- `install.yml` создаёт/обновляет Function App и APIM, публикует bootstrap ZIP через Blob Storage,
  проверяет health и устанавливает Telegram webhook.
  Если у новой Function App ключ ещё не сформирован, APIM сначала получает временное значение;
  после публикации кода `finalize-apim.sh` заменяет его реальным ключом и проверяет маршрут через APIM.
- `publish.yml` создаёт ZIP GitHub Release, публикует его в Blob Storage, скачивает тот же ZIP,
  разворачивает Test и проверяет health endpoint.
- `deploy.yml` вручную разворачивает существующий ZIP на Test или Prod без повторной сборки. Версию можно не указывать: тогда берётся последний релизный тег выбранной ветки (или сам тег, если workflow запущен от тега).
- `delete.yml` удаляет ZIP удалённого Release из Blob Storage и удаляет Git-тег.

`publish.yml` и `deploy.yml` перед публикацией кода обновляют настройки Function App тем же скриптом, что и шаг
`settings` (`update-function-app-settings.sh`): значения берутся из переменных и секретов выбранного GitHub
Environment, ресурсы Azure при этом не изменяются. Поэтому новая настройка релиза не требует отдельного запуска
`install.yml`. Если в выкатываемом релизе этого скрипта ещё нет, настройки остаются прежними.

### Выбор шагов `install.yml`

При запуске `install.yml` можно отключить ненужные части установки. По умолчанию включены все, кроме `code`.

| Параметр | Что делает |
| --- | --- |
| `infrastructure` | Разворачивает Bicep: Function App, агентскую UAMI, Foundry; назначает роль на Foundry |
| `apim` | Настраивает APIM бота и привязывает его к ключу Function App |
| `settings` | Обновляет настройки Function App, включая список операций агента |
| `code` | Собирает код ветки, с которой запущена установка, и выкатывает его как bootstrap-сборку, проверяет health. По умолчанию выключен |
| `prompt` | Публикует `Prompts/AgentSystem.md` из репозитория в Blob Storage |
| `webhook` | Настраивает Telegram webhook |

Код бота выкатывают релизы: `publish.yml` ставит новый релиз на Test, `deploy.yml` — выбранный релиз на Test или Prod.
Параметр `code` нужен только при первой установке среды, когда в Function App ещё нет кода: без него нельзя
привязать APIM и проверить health. В остальных случаях его включать не нужно: bootstrap-сборка заменит
выкаченный релиз кодом ветки, который через релиз не проходил.

Чтобы обновить только промпт, оставьте включённым один параметр `prompt`: установка займёт меньше минуты.
Если `infrastructure` отключён, развёртывание не выполняется, а значения для остальных шагов читаются
из существующих ресурсов; для первой установки среды он обязателен.

## Что должно существовать заранее

Для каждой среды до первого `install.yml` должны существовать:

1. Resource Group приложения либо право администратора создать её.
2. Успешно выполненный API `install.yml`: он создаёт App Service Plan, Storage Account, Application Insights,
   Dataverse User Assigned MI и API Web App.
3. Azure deployment App Registration с Service Principal.
4. Telegram-бот и его token в настройках API Web App; Mini App URL и welcome image URL.
5. Общий artifact Storage Account; контейнер релизов создаст `install.yml`.
6. GitHub Environments с точными именами `Test` и `Prod`.

Client Secret для deployment App Registration не используется: GitHub входит через OIDC.

## Shell-скрипт для администратора

Скрипт выполняется администратором один раз для каждой среды. Администратору нужны права создать
Resource Group и назначить `Contributor`.

Ниже приведён полный скрипт для Test с подтверждённым Client ID deployment-приложения.

```shell
az login --tenant 69879a40-68bb-4b30-941b-eb9692ddd9b4

export GITHUB_ORG='GarageGroup'
export GITHUB_REPO='internal-timesheet-bot-app'
export GITHUB_ENVIRONMENT='Test'

export AZURE_DEPLOY_APP_ID='a9205b63-de76-4b11-9e61-0e4c6be04991'

export AZURE_SUBSCRIPTION_ID='73a6f94e-bfb4-4926-a9dd-09228d53a2a5'
export AZURE_RESOURCE_GROUP_NAME='rg-garage-timesheet-test'
export AZURE_LOCATION='westeurope'

set -euo pipefail

required=(
  GITHUB_ORG
  GITHUB_REPO
  GITHUB_ENVIRONMENT
  AZURE_DEPLOY_APP_ID
  AZURE_SUBSCRIPTION_ID
  AZURE_RESOURCE_GROUP_NAME
  AZURE_LOCATION
)

for variable in "${required[@]}"; do
  [[ -n "${!variable:-}" ]] || { echo "Не задана переменная $variable" >&2; exit 1; }
done

subject="repo:${GITHUB_ORG}/${GITHUB_REPO}:environment:${GITHUB_ENVIRONMENT}"
credential_name="github-${GITHUB_REPO}-${GITHUB_ENVIRONMENT,,}"

create_federated_credential() {
  local app_id="$1"
  local existing
  local parameters

  existing="$(az ad app federated-credential list \
    --id "$app_id" \
    --query "[?name=='$credential_name'].name | [0]" \
    --output tsv \
    --only-show-errors)"

  if [[ -z "$existing" ]]; then
    parameters="$(jq -n \
      --arg name "$credential_name" \
      --arg subject "$subject" \
      '{
        name: $name,
        issuer: "https://token.actions.githubusercontent.com",
        subject: $subject,
        audiences: ["api://AzureADTokenExchange"]
      }')"

    az ad app federated-credential create \
      --id "$app_id" \
      --parameters "$parameters" \
      --output none \
      --only-show-errors
  fi
}

create_federated_credential "$AZURE_DEPLOY_APP_ID"

az account set --subscription "$AZURE_SUBSCRIPTION_ID"

if [[ "$(az group exists \
  --name "$AZURE_RESOURCE_GROUP_NAME" \
  --output tsv \
  --only-show-errors)" == false ]]; then
  az group create \
    --name "$AZURE_RESOURCE_GROUP_NAME" \
    --location "$AZURE_LOCATION" \
    --tags \
      'application=garage-timesheet-bot' \
      "environment=${GITHUB_ENVIRONMENT,,}" \
      'managedBy=github-actions' \
    --output none \
    --only-show-errors
fi

application_scope="/subscriptions/$AZURE_SUBSCRIPTION_ID/resourceGroups/$AZURE_RESOURCE_GROUP_NAME"
az role assignment create \
  --assignee "$AZURE_DEPLOY_APP_ID" \
  --role 'Contributor' \
  --scope "$application_scope" \
  --output none \
  --only-show-errors

echo 'GitHub OIDC и Azure RBAC настроены.'
```

Для Prod скрипт повторяется с `GITHUB_ENVIRONMENT='Prod'`, production Client ID, subscription,
Resource Group и location. `GITHUB_ENVIRONMENT` сохраняет регистр имени GitHub Environment; нижний
регистр для имени OIDC credential и Azure tag формируется автоматически через `${GITHUB_ENVIRONMENT,,}`.

## Repository variables и secrets

Эти значения используются задачами без выбранного GitHub Environment.

| Имя | Тип | Назначение |
| --- | --- | --- |
| `AZURE_ARTIFACT_NAME` | Variable | Базовое имя ZIP, например `internal-timesheet-bot` |
| `AZURE_ARTIFACT_ACCOUNT_NAME` | Variable | Общий artifact Storage Account |
| `AZURE_ARTIFACT_CONTAINER_NAME` | Variable | Blob Container релизов; будет создан при установке |
| `AZURE_ACCOUNT_KEY_ARTIFACT` | Secret | Ключ artifact Storage Account |

## GitHub Environment variables

### Azure

| Имя | Test-значение или назначение |
| --- | --- |
| `DEPLOY_CLIENT_ID` | Client ID Azure deployment App Registration |
| `DEPLOY_TENANT_ID` | `69879a40-68bb-4b30-941b-eb9692ddd9b4` |
| `DEPLOY_SUBSCRIPTION_ID` | `73a6f94e-bfb4-4926-a9dd-09228d53a2a5` |
| `AZURE_RESOURCE_GROUP_NAME` | `rg-garage-timesheet-test` |
| `AZURE_LOCATION` | `westeurope`; используется при создании Function App |
| `AZURE_NAME_POSTFIX` | `test` |
| `FUNCTION_APP_NAME` | `func-internal-gtimesheet-test` |
| `APP_SERVICE_PLAN_NAME` | `asp-garage-timesheet-test` |
| `STORAGE_ACCOUNT_NAME` | `stinternalgtimesheettest` |
| `APPLICATION_INSIGHTS_NAME` | `appi-internal-gtimesheet-test` |
| `DATAVERSE_MANAGED_IDENTITY_NAME` | `id-internal-gtimesheet-test` |
| `API_WEB_APP_NAME` | `app-garage-timesheet-service-test`; Web App API в той же Resource Group |
| `APIM_SERVICE_NAME` | `apim-integration-platform-test-01`; общий APIM, через который бот вызывает Timesheet API |
| `BOT_APIM_SERVICE_NAME` | `apim-garage-timesheet-test`; APIM бота в Resource Group приложения |
| `BOT_APIM_LOCATION` | `northeurope` для нового Test; для существующего APIM регион сохраняется |
| `BOT_APIM_PUBLISHER_EMAIL` | `pm@garage-group.io` для Test; адрес publisher нового APIM бота |
| `BOT_APIM_PUBLISHER_NAME` | `Garage Group` для Test; имя publisher нового APIM бота |

App Service Plan, Storage, Application Insights и обе UAMI должны существовать. Bicep использует их как
shared dependencies. Для уже существующей Function App её фактическая локация сохраняется; совпадение
с `AZURE_LOCATION` не проверяется. Существующие tags Function App также сохраняются, включая
служебные Application Insights links; для новой Function App добавляются project/environment tags.

### Интеграции приложения

| Имя | Test-значение или назначение |
| --- | --- |
| `DATAVERSE_SERVICE_URL` | `https://garage-stage.crm4.dynamics.com/` |
| `BOT_WEB_APP_BASE_ADDRESS` | URL Test Mini App |
| `WELCOME_IMAGE_URL` | URL изображения приветствия |
| `TIMESHEET_LIMITATION_DAY_OF_MONTH` | `10` |

`AZURE_CLIENT_ID` привязан к Dataverse UAMI; к моделям Foundry бот обращается под отдельной агентской UAMI.
`TelegramBot__BaseAddress` и `Bot__FileUrlTemplate` рассчитываются из `BOT_APIM_SERVICE_NAME`.
`TelegramBot__ApiKey` берётся из подписки `TelegramApiSubscription` APIM; это не Telegram token.

### Агент

Агент работает внутри бота: модель в Azure AI Foundry сама решает, когда вызывать подключённые API.
Бот не зависит от Agent API сервиса и ничего не читает из его настроек, кроме Telegram token.

| Имя | Назначение |
| --- | --- |
| `FOUNDRY_ACCOUNT_NAME` | Имя Foundry account; Test использует `ai-timesheet-test` |
| `FOUNDRY_PROJECT_NAME` | Имя Foundry project; Test использует `ai-timesheet-test` |
| `FOUNDRY_LOCATION` | Регион нового Foundry account; у существующего регион сохраняется |
| `FOUNDRY_SUBSCRIPTION_ID`, `FOUNDRY_RESOURCE_GROUP` | Подписка и Resource Group Foundry, если он размещён не в Resource Group приложения. Такой Foundry считается внешним: установка его не разворачивает и не меняет, а только использует. Deployment App Registration нужна роль `Reader` на самом Foundry account |
| `FOUNDRY_CHAT_*`, `FOUNDRY_VOICE_*` | Необязательные параметры развёртываний моделей; по умолчанию `gpt-5-mini` и `whisper` |
| `AGENT_SIGN_IN_CLIENT_ID` | Client ID App Registration `bot-internal-gtimesheet-signin-<среда>`, через которую пользователи входят в бота |
| `TIMESHEET_API_AUDIENCE` | Application ID URI приложения, для которого Mini App получает токен, без имени scope: `api://func-garage-dataverse-claims-<среда>.azurewebsites.net/<client id>` |
| `TIMESHEET_API_PATH` | URL suffix основного Timesheet API в общем APIM; Test использует `timesheet` |
| `TIMESHEET_SWAGGER_NAME` | Сегмент Swagger route; по умолчанию `timesheet` |
| `TIMESHEET_HEALTH_NAME` | Сегмент адреса health check Timesheet API в общем Health Check API (`/health/<name>`); по умолчанию `timesheet` |
| `TIMESHEET_BOT_HEALTH_NAME` | Сегмент адреса health check бота в общем Health Check API (`/health/<name>`); по умолчанию `timesheet-bot`. Должен совпадать со значением, с которым запускался `publish-health-check.sh` |
| `TIMESHEET_ALLOWED_OPERATIONS` | Operation ID через пробел, доступные модели. По умолчанию пусто: доступны все операции API |
| `TIMESHEET_EXCLUDED_OPERATIONS` | Operation ID через пробел, которые модели недоступны. По умолчанию `sign-in-user sign-out-user get-last-projects subscribe-to-notifications` |
| `AGENT_MAX_TEXT_LENGTH` | `Agent__Message__MaxTextLength`. Длина входящего сообщения. По умолчанию 2000 |
| `AGENT_MAX_SCHEDULED_REQUEST_LENGTH` | `Agent__Message__MaxScheduledRequestLength`. Длина инструкции по расписанию. По умолчанию 500 |
| `AGENT_MAX_SCHEDULED_REQUEST_COUNT` | `Agent__Message__MaxScheduledRequestCount`. Число запросов по расписанию на пользователя. По умолчанию 10 |
| `AGENT_MAX_RULE_LENGTH` | `Agent__Message__MaxRuleLength`. Длина пользовательского правила. По умолчанию 300 |
| `AGENT_MAX_RULE_COUNT` | `Agent__Message__MaxRuleCount`. Число правил на пользователя. По умолчанию 20 |
| `TIMESHEET_NO_CONFIRMATION_OPERATIONS` | Operation ID через пробел, которые модель выполняет сразу. Любая другая операция, в том числе добавленная в API позже, выполняется только после нажатия кнопки «Подтвердить». По умолчанию операции чтения и `update-profile` |
| `TIMESHEET_USER_SETTINGS_OPERATIONS` | Operation ID через пробел, которые меняют настройки пользователя (язык); после них бот заново читает профиль из Dataverse. По умолчанию `update-profile` |
| `CALENDAR_MCP_URL` | Необязательный адрес MCP-сервера календаря Outlook в общем APIM, например `https://<apim>.azure-api.net/calendar-mcp/mcp`. Если не задан, календаря у агента нет |
| `CALENDAR_MCP_AUDIENCE` | Audience токена пользователя для MCP-сервера календаря. По умолчанию `api://<AGENT_SIGN_IN_CLIENT_ID>`: сервер принимает токен приложения входа и обменивает его на токен Microsoft Graph |
| `CALENDAR_NO_CONFIRMATION_OPERATIONS` | Инструменты календаря через пробел, которые выполняются без кнопки «Подтвердить». По умолчанию `list_meetings find_people get_meeting get_my_profile get_schedule`: без `get_schedule` в этом списке бот не показывает занятость участников в карточке встречи; создание, изменение, отмена и ответ на приглашение всегда подтверждаются |
| `PRODUCTION_CALENDAR_PATH` | Необязательный URL suffix API производственного календаря в общем APIM: `production-calendar-test` для Test, `production-calendar-prod` для Prod. Если не задан, бот не отвечает на вопросы о рабочих днях. OpenAPI-описание бот читает из общего Swagger API (`/swagger/production-calendar/swagger.json`) с ключом `TIMESHEET_SWAGGER_SUBSCRIPTION_KEY`, поэтому в окружении должна быть выложена версия сервиса календаря, которая публикует там описание; если описание недоступно, бот работает без календаря |

Лимиты AGENT_MAX_* задаются положительными целыми числами в GitHub Environment. При первом внедрении выберите Settings, Code и Prompt в Install бота. Для последующих изменений достаточно Settings. При публикации релиза настройки также применяются через update-function-app-settings.sh. Пустая или отсутствующая переменная сохраняет существующее значение в Azure. Для возврата к исходному лимиту укажите его явно. Длина считается в единицах UTF-16 после нормализации текста.

#### Подключение Яндекс (пилот Test)

Пилот Яндекс-подключения включается переменной `YANDEX_ORGANIZATION_ID` в GitHub Environment; скрипт настроек
проставляет соответствующие настройки `Agent__Yandex__*` (полный список настроек и их смысл — секция
Yandex connection в корневом README). Все переменные ниже — обычные variables, не secrets.

| Имя | Назначение |
| --- | --- |
| `YANDEX_ORGANIZATION_ID` | ID организации Yandex Cloud. Пусто или не задано — пилот выключен |
| `YANDEX_YC_EXECUTABLE` | Абсолютный путь к `yc` на воркере Linux Function App |
| `YANDEX_WIKI_PAGE_READ_TOOL` | Имя MCP-инструмента чтения Wiki-страницы |
| `YANDEX_CONNECT_PUBLIC_ORIGIN` | HTTPS-origin Function App для launch URL хелпера |
| `YANDEX_CONNECT_FEDERATION_ID` | ID существующей SAML-федерации Яндекса |

Переменных на отдельных сотрудников нет: сопоставление Telegram-пользователя и аккаунта Яндекса выполняется
автоматически. При первом `/wikiconnect` бот сам создаёт профиль `yc` с именем `tg-<Telegram ID>` во временной
папке воркера, а после входа сохраняет файлы профиля (refresh-токен и DPoP-ключи) зашифрованными ключом
`Agent:SignIn:TokenEncryptionKey` вместе с `identity.cloud_uid` (и `username`) из ответа `/v1/users/me`
в строку `user-<Telegram ID>` таблицы `TimesheetBotYandexConnect`. При каждом чтении `/wiki` бот восстанавливает
профиль во временную папку, получает IAM-токен, при изменении сохраняет файлы профиля обратно в таблицу
и сверяет `cloud_uid` токена с сохранённым значением. Постоянный каталог учётных данных на воркере
не нужен: использовавшуюся переменную `YANDEX_CONNECT_CREDENTIAL_DIRECTORY` можно удалить из Environment.

При пустом `YANDEX_ORGANIZATION_ID` скрипт удаляет из Function App все ранее выставленные настройки
`Agent__Yandex__*` (включая устаревшие `Agent__Yandex__Users__*` прежних релизов), поэтому отключение
пилота — очистить переменные в Environment и выкатить релиз.

`publish.yml` и `deploy.yml` передают в скрипт настроек все variables выбранного Environment автоматически,
поэтому изменения переменных выше подхватываются без правок workflow. `install.yml` перечисляет переменные
явно.

#### Системный промпт

Промпт агента хранится в коде: `src/AzureFunc/Prompts/AgentSystem.md`. При каждой выкатке (`install.yml`,
`publish.yml`, `deploy.yml`) шаг `Publish agent prompt` публикует его из пакета в Blob Storage Function App:
контейнер `agent`, blob `AgentSystem.md` (имена можно изменить переменными `AGENT_PROMPT_CONTAINER_NAME` и
`AGENT_PROMPT_BLOB_NAME`).

Бот читает промпт из blob и кэширует его на 5 минут, поэтому текст можно править прямо в Storage Account
без выкатки: изменение подхватится само. Если blob отсутствует, пуст или недоступен, используется промпт из пакета.

Ручная правка живёт до следующей выкатки: она заменит blob текстом из кода. Изменение, которое должно
остаться, нужно перенести в файл в репозитории.

`.infra/main.bicep` создаёт агентскую User Assigned Managed Identity `<Function App>-agent`, Foundry account,
project и развёртывания моделей. Foundry разворачивается, только если он находится в Resource Group приложения.
Внешний Foundry (так устроен Prod: account общий и лежит в Resource Group интеграционной платформы) должен
существовать заранее вместе с развёртываниями моделей из `FOUNDRY_CHAT_*` и `FOUNDRY_VOICE_*`. Identity нельзя удалять и пересоздавать: её principal ID зарегистрирован
как federated credential в App Registration входа и в назначении роли на Foundry.

`Agent__SignIn__RedirectUri` строится из `BOT_APIM_SERVICE_NAME` и ведёт на route `oauth2/callback`,
который создаёт `.infra/apim/main.bicep`. Этот же адрес должен быть указан как Redirect URI в
App Registration входа. Client Secret не нужен: приложение подтверждает себя токеном агентской identity.

Шаг `Grant agent access to Foundry` назначает агентской identity роль `Cognitive Services User` на
Foundry account. Если роль уже назначена, шаг ничего не делает. Для первого назначения Deployment
App Registration нужно право `Microsoft.Authorization/roleAssignments/write` на этом account; роль
`Contributor` его не даёт, поэтому один раз роль можно назначить вручную.

Политика основного Timesheet API в общем APIM должна разрешать Client ID из `AGENT_SIGN_IN_CLIENT_ID`:
в проекте сервиса это переменная `APIM_BOT_SIGN_IN_CLIENT_ID`.

## GitHub Environment secrets

| Имя | Назначение |
| --- | --- |
| `AGENT_TOKEN_ENCRYPTION_KEY` | Ключ шифрования refresh-токенов пользователей: 32 случайных байта в Base64 (`openssl rand -base64 32`). При смене ключа всем пользователям придётся войти заново |
| `TIMESHEET_SWAGGER_SUBSCRIPTION_KEY` | Ключ подписки `TimesheetSwaggerSubscription` общего APIM; нужен боту, чтобы читать OpenAPI-описание Timesheet API |
| `TIMESHEET_HEALTH_SUBSCRIPTION_KEY` | Ключ подписки `TimesheetHealthSubscription` общего APIM на Health Check API. С ним поставка проверяет health check бота после выкладки, а health check бота — health check Timesheet API. Без него шаг `health` поставки не пройдёт |
| `PRODUCTION_CALENDAR_SUBSCRIPTION_KEY` | Ключ отдельной подписки бота на API производственного календаря в общем APIM. С этим ключом бот вызывает API; описание читается ключом `TIMESHEET_SWAGGER_SUBSCRIPTION_KEY`. Обязателен, если задана переменная `PRODUCTION_CALENDAR_PATH`: без него обновление настроек завершится ошибкой |



Telegram token бот получает из настроек API Web App, куда его записывает API `install.yml`.
Отдельный secret с токеном в репозитории бота не нужен.

Publish profiles, Function keys и Azure Client Secret больше не хранятся в GitHub. Deployment идёт
через OIDC. Health check после выкладки вызывается через общий Health Check API ключом подписки APIM;
ключ функции нужен только первой установке (`install.yml`), которая читает его из Function App и маскирует в логе.

#### Health check бота в общем Health Check API

Health check бота опубликован в общем APIM так же, как у остальных сервисов:
`GET https://<APIM_SERVICE_NAME>.azure-api.net/health/timesheet-bot` с ключом подписки на `health-check-api`
(например, `TimesheetHealthSubscription`). `deploy.yml` и `publish.yml` после выкладки вызывают именно этот адрес
и ждут в ответе номер выложенной версии, поэтому проверяется весь путь до бота, а не только Function App.

Операцию публикует `.infra/scripts/publish-health-check.sh` (шаблон `.infra/health-check-api/main.bicep`):
secret Named Value с ключом функции `HealthCheck`, операция `timesheet-bot-health` в `health-check-api` и её policy,
которая направляет запрос на `/health` Function App и подставляет ключ. Общий API скрипт не создаёт и не меняет.

Скрипт запускает администратор общего APIM — workflows его не вызывают: у их identity нет доступа к общему APIM,
и он им не нужен. Запускать нужно один раз для окружения, до первой поставки с этой проверкой, и повторно после
ротации ключа функции `HealthCheck`. Нужны права на запись в общий APIM (API Management Service Contributor)
и на чтение ключей Function App бота.

```bash
AZURE_SUBSCRIPTION_ID=<subscription Function App> AZURE_RESOURCE_GROUP_NAME=<её Resource Group> \
FUNCTION_APP_NAME=<Function App> APIM_SERVICE_NAME=<общий APIM> APIM_RESOURCE_GROUP=<его Resource Group> \
APIM_SUBSCRIPTION_ID=<его subscription, если другая> bash .infra/scripts/publish-health-check.sh what-if
```

`what-if` только показывает изменения; `deploy` (или запуск без аргумента) применяет их и выводит адрес.

## Порядок первого запуска

1. Создать Azure deployment App Registration бота и выполнить административный shell-скрипт для Test.
2. Заполнить repository variables/secrets и GitHub Environment `Test`.
3. Запустить API `install.yml` для `Test`; он создаст общие ресурсы, агентскую UAMI,
   настроит общий APIM и опубликует код API.
4. Запустить bot `install.yml` для `Test`, включив параметр `code`: это первая установка, в Function App ещё нет кода; он создаст Function App и APIM бота, подключит обе UAMI,
   опубликует код, проверит health и установит webhook Telegram.
5. Проверить пользовательский сценарий в боте. Для последующих версий создавать GitHub Release:
   `publish.yml` развёртывает Test, а `deploy.yml` переносит тот же ZIP на Prod.

Read-only Azure `what-if` для нового APIM-шаблона на существующем Test не показал удаления или замены
ресурсов. Он показал обновление Timesheet API, операций и политик APIM с той же маршрутизацией.
Отдельно при установке ожидается изменение существующей Function App:

- runtime stack `DOTNET-ISOLATED|8.0` → `DOTNET-ISOLATED|10.0`;
- включение HTTP/2;
- отключение FTPS;
- явная фиксация TLS 1.2 и 64-bit worker.

Существующие System Assigned/UAMI identities и служебные Application Insights tags сохраняются.
Azure при подготовке файлов не изменялся.

Все изменения Azure, Entra ID и production-параметров должны фиксироваться в проектной документации
без публикации секретных значений.

## .NET 10 Function worker

Для этого проекта важно оставить в `AzureFunc.csproj` параметры
`FunctionsEnableWorkerIndexing=false`, `FunctionsEnableExecutorSourceGen=false` и
`FunctionsAutoRegisterGeneratedFunctionsExecutor=false`. Они повторяют конфигурацию
рабочих .NET 10 Function-проектов AMBY. Без них `worker.config.json` содержит
`workerIndexing: true`: локальный Azure Functions Core Tools 4.8.0 запускает worker,
но сообщает `No job functions found`, хотя `functions.metadata` содержит функции.
С параметрами выше `workerIndexing: false`, функции индексируются хостом.

При ручной ZIP-публикации проверьте, что пути внутри архива используют `/`, а
`host.json`, `functions.metadata` и `worker.config.json` лежат в корне. На Windows
`Compress-Archive` записывает вложенные пути с `\`; такой архив не следует
публиковать без проверки. Маршрут `/health` имеет `authLevel: Function`, поэтому
прямой запрос без `x-functions-key` корректно возвращает 401.

CI/CD запускает `.infra/scripts/validate-function-package.sh` после публикации и
перед развёртыванием готового ZIP. Скрипт проверяет индексирование, наличие
`HealthCheck`, `HandleBotHttp`, `HandleBotEntity`, корневые файлы и пути архива.
Обычный deploy также останавливается до публикации, если Function App не настроена
на `DOTNET-ISOLATED|10.0`. После публикации остаётся проверка `/health` с ключом.

## Источники NuGet

23.11.2026 восстановление решения проверено только из nuget.org с отдельной конфигурацией,
пустым кэшем пакетов и отключённым HTTP-кэшем. Все прямые и транзитивные зависимости доступны
публично. Из build, install и publish удалено подключение приватного Azure Artifacts feed,
который возвращал HTTP 401 и задерживал Restore. Credentials приватного feed больше не нужны.
Изменение одобрено владельцем для коммита; проверка новых workflow в GitHub ещё не выполнялась.

## Чтение списаний коллег в Test

- Сначала проверьте установку Timesheet.Manager в API и обновление его Swagger. Для обычного пользователя все три операции должны отсутствовать в доступных функциях модели. Общая спецификация кэшируется на 10 минут, доступ вычисляется для каждого токена отдельно. Серверные проверки обязательны.
- Обновите настройки бота и опубликуйте код и AgentSystem.md. Если заданы собственные TIMESHEET_ALLOWED_OPERATIONS или TIMESHEET_NO_CONFIRMATION_OPERATIONS, добавьте search-users, get-timesheets-by-users и get-pto-requests в соответствующие списки. Все три метода только читают данные. Для Test при проверке использовались значения по умолчанию в скрипте.
- После обновления роли получите новый токен через /logout и повторный вход. Проверьте однофамильцев, поиск по почте, отсутствие деактивированных сотрудников, вывод за период и отдельные итоги за одинаковую дату для двух сотрудников. Повторите без роли. Если инструмент недоступен, бот не должен заменять результат личными записями пользователя.
- После обновления контракта PTO опубликуйте сначала API с обновлением Swagger, затем бот с Code и Prompt. Проверьте, что выдача за период содержит только активные согласованные заявки, включая отгулы на полдня. При проверке пропусков такой отгул не освобождает от списания за весь день.
