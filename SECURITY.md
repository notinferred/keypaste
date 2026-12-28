# Security

<a name="reporting-a-vulnerability"></a>

## Report a problem

**Email <security@keypaste.com>.** Please keep the details out of public issues, discussions and pull requests. GitHub's private reporting form is off.

Tell us what happened, how to make it happen again and what someone could do with it. Include your keypaste version or commit and your operating system. Use made-up data. Please leave out real passwords, keys, share links and vault files.

Any language is welcome. You can stay anonymous. You choose whether we credit you in the advisory and changelog. There's no bounty.

## What to report

We cover everything in this repository, including the app, command and bridge for AI tools. That includes our builds, releases and any dependencies that handle secrets. We also cover accounts, sharing, crash reports, newsletter signup, downloads and the update feed at `api.keypaste.com`, `share.keypaste.com` and `dl.keypaste.com`. Static pages and other people's deployments are outside this policy.

The [browser extension](https://github.com/notinferred/keypaste-extension) uses the same address. For a dependency, please tell its developers too. Reporting in one place doesn't notify the other. **If you're unsure, email us anyway.**

## What happens next

Security reports come first. We aim to reply within a week and coordinate disclosure with you within 90 days, sooner by agreement or if someone is exploiting the problem. We'll share a fix or a plan with a timeline as soon as we have one.

We disclose every security fix. We announce breaches as soon as we know about them and serious bugs in a release when the fix ships, sooner if someone is exploiting them.

<a name="supported-versions"></a>

## Keep keypaste updated

Only the latest version gets fixes. We ship them in a new release. Old downloads stay unchanged. See the [changelog](CHANGELOG.md) for known problems and what to do **before upgrading your vault**.

- <a name="verifying-a-release"></a>[Check a download](docs/verify-a-download.md)
- <a name="security-laws"></a>[Security laws](docs/security-model.md#security-laws)
- <a name="what-agents-may-do"></a>[What agents may do](docs/security-model.md#what-agents-may-do)
- <a name="browser-fill-100"></a>[Browser fill](docs/security-model.md#browser-fill)
