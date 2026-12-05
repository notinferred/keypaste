# keypaste token

keypaste 1.0.1 removed scoped tokens and bundles. `keypaste token` and every subcommand it had, `keypaste run --token` and `keypaste run --bundle` now say they were removed in 1.0.1 and point to Run in CI, run nothing and exit 1. The names stay reserved, so no later command takes them and a script written against them can't run something else.

Nothing replaces them yet. In CI, pipe the master password of a vault that holds only what the pipeline needs to `keypaste run --no-session`, as [Run in CI](../run-in-ci.md) shows.

Tokens already in a vault stay in its `.keypaste/tokens` group untouched, and the vault opens and saves as before. A token still works through a vault open in keypaste 1.0.0 until it expires, and a bundle, which can't be revoked, still opens with its token in 1.0.0's CLI, so rotate the values one covered once your job has moved ([T-32](../../THREATS.md#t-32--a-scoped-token-is-a-bearer-credential)).
