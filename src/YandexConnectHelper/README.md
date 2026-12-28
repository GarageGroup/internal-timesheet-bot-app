# Connect Yandex desktop helper

Connect Yandex opens corporate Yandex sign-in in the employee’s browser. The desktop helper forwards the browser callback over HTTPS to the Test Function App. Azure runs `yc`, verifies the account against the Telegram sender’s configured Yandex identity, and keeps the CLI profile and DPoP key.

## Build and distribute

1. Provide an Ed25519 public key as `trust-key.pem` for the legacy invitation reader. Keep its private key outside this repository. Telegram enrollment uses short-lived Azure session grants.
2. Run `npm ci` and `npm test` in this directory.
3. Run `npm run package:windows` on Windows. The build checks that the packaged executable loads its enrollment modules. Sign and distribute the Windows installer through the company’s usual release process.
4. Run `npm run package:mac` on a Mac for each supported architecture. Sign and notarize the app with your company Developer ID credentials and distribute the disk image. Install the app in Applications to register the Connect Yandex link.

The helper is pinned to the Test Function App HTTPS origin in `automatic.cjs`. Use a matching build if the deployment uses a different origin.

## Test with wiki-b

1. After the updated Azure package and Yandex settings are deployed to Test, install Connect Yandex 0.2.0 on the desktop you’ll use for sign-in.
2. In your private chat with the Test bot, send `/wikiconnect` and tap **Connect Yandex**. On the page that opens, select **Connect Yandex** and confirm that the browser can open the desktop app. If Telegram opens the page in its own browser, use its **Open in browser** menu first.
3. Complete corporate SSO with the Yandex account assigned to `wiki-b`. Wait for Telegram to confirm the connection, then send `/wiki <page-slug>` to open a pilot page that `wiki-b` can read.

For a retry, close the sign-in tab and request a new button with `/wikiconnect`.
