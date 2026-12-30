# Upgrade vaults

Each `v<version>/vault.kdbx` was written by that published release's own CLI, and `v1.0.2/notes.kdbx`, `v1.0.2/rules/` and `v1.1.2/rules/` by its own library, holding the shapes of keypaste's own data the vault upgrade converts (`Keypaste.Core.Upgrades`), and is never changed afterwards. `VaultUpgradeTests`, the CLI's and the app's upgrade tests and `KeePassXC/UpgradeTests` copy it and upgrade the copy. When no supported vault needs the upgrade any more, the upgrade and its vaults here are removed together.

The master password of every vault here is `keypaste-fixture-password`. These are test data and hold no real secret.

`v1.0.2/vault.kdbx` was made on 2026-12-14 on macOS arm64 with `keypaste-1.0.2-osx-arm64.tar.gz` from `https://dl.keypaste.com/v1.0.2/`, checked against `SHA256SUMS`, with `HOME`, `KEYPASTE_HOME` and `KEYPASTE_VAULT` pointing at a scratch directory:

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

`v1.0.2/notes.kdbx` holds the notes 1.0.2 masked beside those it showed, which only its app's Type menu could write. It was made on 2026-12-23 by a small program built against the `Keypaste.Core` of the tag `v1.0.2`, through the calls that app made (`AddEntry`, `EditItem` for a type, `SetFields` for the protection and the values, `AddTag`), and is never edited by a test's helper:

| Item | Field | Type and protection | 1.0.2 showed it |
|---|---|---|---|
| `home/Router` | `Recovery`, protected after it was typed, then changed | `multiline`, protected | masked |
| | `Plan` | `multiline` | in the clear |
| | `Steps`, several lines | none | masked |
| | `Address`, several lines | none | in the clear, by its name |
| `env/shop/.env` | `RELEASE_NOTES` | `multiline`, protected | masked |
| | `BANNER`, several lines | none | masked |

`v1.0.2/vault.kdbx` holds the home items `env/shop/.env` (`API_KEY`, `DATABASE_URL`, `GITHUB_2FA` and the lower-case `api_url`) and `env/shop/.env.prod` (`API_KEY`), the project's record with its variables' IDs, a `kp:///` reference to a home item's variable, an untyped setup key under a custom name, untyped plain and protected fields, and an attachment. 1.0.2's CLI wrote no field type; the tests add the `hidden` and `multiline` tokens its app's Type menu wrote, as that app wrote them.

`v1.0.2/rules/` holds a vault and the rules 1.0.2 sealed for it. It was made on 2026-12-25 on GitHub's Linux runner by a small program built against the `Keypaste.Core` of the tag `v1.0.2`, through the calls that app made (`SealedAgentRules.TryChange`). The published 1.0.2 lists these rules with `keypaste agents`, and refuses a file that says `format = 2`.

| File | What it is |
|---|---|
| `vault.kdbx` | A login, a card, an identity, a login in the project `shop` and that project's variables |
| `agents.toml` | The rules, which 1.0.2 kept as `agents/<vault key>.toml` |
| `agents.id` | The ID of the keypaste folder they were sealed in |
| `answers.tsv` | What 1.0.2 answered each agent for each field; an empty agent is one with no rules of its own |

`v1.1.2/rules/` holds a vault and the rules 1.1.2 sealed for it. It was made on 2026-12-30 on macOS arm64 by a small program built against the `Keypaste.Core` of the commit released as 1.1.2 (`24a243ce5`), through the calls that app made: a card's Always allow (`AgentYes`, `YesTerms`), an agent's page (`AgentAccessPage`) and `SealedAgentRules.TryChange`. The vault was sealed at another path, so its rules know it as one that moved. The same program refuses the file this keypaste writes in its place (`a newer keypaste wrote this file`), leaves it as it is, and doesn't follow its own file put back after that.

| File | What it is |
|---|---|
| `vault.kdbx` | The projects `shop` (`dev`, `production`) and `blog` (`dev`), and two logins in no project |
| `agents.toml` | The rules, which 1.1.2 kept as `agents/<vault key>.toml` |
| `agents.id` | The ID of the keypaste folder they were sealed in |
| `agent-connections.json` | The ID of each connected agent there, one of them disconnected since |
| `answers.tsv` | What 1.1.2 answered each agent for each action on each key on 2027-01-01; an empty agent is one without a name |
