# Upgrade vaults

Each `v<version>/vault.kdbx` was written by that published release's own CLI, holding the shapes of keypaste's own data the vault upgrade converts (`Keypaste.Core.Upgrades`), and is never changed afterwards. `VaultUpgradeTests`, the CLI's and the app's upgrade tests and `KeePassXC/UpgradeTests` copy it and upgrade the copy. When no supported vault needs the upgrade any more, the upgrade and its vaults here are removed together.

The master password of every vault here is `keypaste-fixture-password`. These are test data and hold no real secret.

v1.0.2 was made on 2026-12-14 on macOS arm64 with `keypaste-1.0.2-osx-arm64.tar.gz` from `https://dl.keypaste.com/v1.0.2/`, checked against `SHA256SUMS`, with `HOME`, `KEYPASTE_HOME` and `KEYPASTE_VAULT` pointing at a scratch directory:

```sh
P=keypaste-fixture-password
printf '%s\n%s\n' $P $P | keypaste init vault.kdbx
printf '%s\n%s\n' $P stripe-password | keypaste set api/Stripe --username octo --url https://stripe.example/login
printf '%s\n%s\n' $P eu | keypaste set api/Stripe --field Region --plain
printf '%s\n%s\n' $P JBSWY3DPEHPK3PXP | keypaste set api/Stripe --field "GitHub 2FA"
printf '%s\n%s\n' $P tok-hidden-1 | keypaste set api/Stripe --field TOKEN
printf '%s\n%s\n' $P "first line of the memo" | keypaste set api/Stripe --field Memo --plain
printf -- '-----BEGIN CERTIFICATE-----\nMIIBfixture\n-----END CERTIFICATE-----\n' > cert.pem
printf '%s\n' $P | keypaste set api/Stripe --attach cert.pem
printf '%s\n' $P | keypaste project set shop API_KEY=sk-live-1
printf '%s\n' $P | keypaste project set shop DATABASE_URL=postgres://shop:pw@db.example/shop
printf '%s\n' $P | keypaste project set shop api_url=https://api.shop.example
printf '%s\n' $P | keypaste project set shop GITHUB_2FA=JBSWY3DPEHPK3PXP
printf '%s\n' $P | keypaste project set shop API_KEY=sk-prod-1 --stage prod
printf '%s\n' $P | keypaste project export shop --yes
printf '%s\n%s\n' $P deploy-password | keypaste set ops/Deploy --username deployer
printf '%s\n%s\n' $P "kp:///env/shop/.env#API_KEY" | keypaste set ops/Deploy --field SHOP_KEY --plain
```

It holds the home items `env/shop/.env` (`API_KEY`, `DATABASE_URL`, `GITHUB_2FA` and the lower-case `api_url`) and `env/shop/.env.prod` (`API_KEY`), the project's record with its variables' IDs, a `kp:///` reference to a home item's variable, an untyped setup key under a custom name, untyped plain and protected fields, and an attachment. 1.0.2's CLI wrote no field type; the tests add the `hidden` and `multiline` tokens its app's Type menu wrote, as that app wrote them.
