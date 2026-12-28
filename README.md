# internal-timesheet-bot-app

## Yandex connection and Wiki pilot

In the dev bot, send `/wiki team/project/page` in your private chat to read a Yandex Wiki page by slug. Any Telegram sender who has connected their Yandex account can use the command in a private chat with the bot. The command calls the selected Wiki MCP read tool directly and sends the page as text in the same chat.

To enroll from Telegram, install [Connect Yandex 0.2.0](src/YandexConnectHelper/README.md), open a private chat with the Test bot, and send `/wikiconnect`. Tap **Connect Yandex**, open the desktop app from the browser, and complete corporate SSO. Azure runs `yc` with an automatically generated profile `tg-<Telegram sender ID>` in a temporary worker directory, initializes file-backed DPoP, reads the signed-in account's `identity.cloud_uid` from the Wiki current-user endpoint, saves the profile files (the refresh token and the DPoP keys) encrypted with the sign-in token key together with the identity in the `TimesheetBotYandexConnect` table, and sends confirmation to the private chat.

Configure the dev deployment with these settings. Omit the `Agent:Yandex` section to disable the pilot.

```text
Agent__Yandex__OrganizationId=<Yandex Cloud organization ID>
Agent__Yandex__YcExecutable=<absolute path to yc or yc.exe>
Agent__Yandex__Wiki__PageReadTool=<exact MCP page-details read tool name from Inspector>
Agent__Yandex__Connect__PublicOrigin=https://func-internal-gtimesheet-test.azurewebsites.net
Agent__Yandex__Connect__FederationId=<existing Yandex SAML federation ID>
```

For Test the release script maps these settings from the GitHub Environment `Test` variables:
`YANDEX_ORGANIZATION_ID`, `YANDEX_YC_EXECUTABLE`, `YANDEX_WIKI_PAGE_READ_TOOL`, `YANDEX_CONNECT_PUBLIC_ORIGIN`,
`YANDEX_CONNECT_FEDERATION_ID`. A release applies them automatically. An empty or missing `YANDEX_ORGANIZATION_ID`
leaves the pilot disabled: the next release deletes the previously set `Agent__Yandex__*` settings
from the Function App, so turning the pilot off is clearing the variables and running a release. The same release
also removes the obsolete `Agent__Yandex__Connect__CredentialDirectory` setting, and the `YANDEX_CONNECT_CREDENTIAL_DIRECTORY`
variable can be deleted from the environment.

No per-user settings are needed: the Telegram-to-Yandex mapping is automatic. The first `/wikiconnect` of a Telegram sender creates the CLI profile `tg-<Telegram sender ID>` in a temporary directory, and after the browser sign-in the bot saves the profile files encrypted to the `TimesheetBotYandexConnect` table row `user-<Telegram sender ID>` together with the account's `identity.cloud_uid` and `username`. Every `/wiki` read restores the profile into a fresh private temporary directory, obtains an IAM token for that profile, saves the profile back when the CLI refreshed the token, and re-checks `identity.cloud_uid` against the stored value before opening a Wiki MCP session; a mismatch or a missing connection asks the sender to connect again.

Select the page-details tool that accepts a `slug` and returns the page's JSON `content`. Verify the tool in Inspector before adding its name. The bot obtains IAM tokens on demand and checks the Yandex user identity before opening a Wiki MCP session.

For deployment, the Linux Functions worker needs `yc`, util-linux `script`, the existing `Agent:SignIn:TokenEncryptionKey`, and write access to its Azure Tables storage. No persistent credential directory is used: the profile files are stored encrypted in the table row and are restored into a private temporary directory that is deleted after every CLI run. The launch URL must match the helper's configured HTTPS origin. Apply the settings to Test along with the updated Functions package before testing. The existing Yandex federation supplies browser sign-in. [Yandex CLI sign-in and DPoP documentation](https://yandex.cloud/en/docs/cli/operations/authentication/auth-without-gui#example-of-authenticating-over-an-ssh-tunnel), [DPoP setup](https://yandex.cloud/en/docs/iam/concepts/authorization/refresh-token#token-dpop-init).

For acceptance, have A and B run `/wiki` for both test slugs. Compare the results with their access in the browser. A group chat and an unlinked sender should receive no Wiki content. Repeat the two-user check after the original IAM tokens have expired and the bot process has restarted. A successful repeat needs no browser login or confirmation.
