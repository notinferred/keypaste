# Vendored password rules provenance

| Field | Value |
|---|---|
| Upstream file | <https://github.com/apple/password-manager-resources/blob/d21740609294a398b5d11f9bd607dcdc17085a9d/quirks/password-rules.json> |
| Upstream repository | [apple/password-manager-resources](https://github.com/apple/password-manager-resources) |
| Commit | `d21740609294a398b5d11f9bd607dcdc17085a9d`, 2026-11-30, the file's latest change when retrieved |
| Retrieved on | 2026-12-03 |
| Original work | Apple Inc. and the project's contributors |
| Licence | MIT; `LICENSE` is upstream's `LICENSE.md` from the same commit |
| Upstream size | 478 sites, 70,051 bytes, `\n` line endings |
| Second file | <https://github.com/apple/password-manager-resources/blob/d21740609294a398b5d11f9bd607dcdc17085a9d/quirks/shared-credentials.json>, the same commit, retrieved 2026-12-03: 161 groups (85 shared, 76 one-way), 28,006 bytes, `\n` line endings |

`password-rules.json` lists, for sites whose sign-up pages don't say so, the password rules they enforce, each written in the syntax of the HTML `passwordrules` attribute. `shared-credentials.json` lists sites that share one sign-in: a `shared` group joins its domains both ways, and a `from` and `to` pair carries a login from old domains to new ones. Both are vendored verbatim: each is upstream's bytes. `shared-credentials-historical.json` is not vendored, since it only widens matching further.

## The digest

**Each file's SHA-256 pin lives in exactly one place, `Keypaste.Core.SitePasswordRules.Digest` and `Keypaste.Core.Browser.SharedSignIns.Digest`, and is not restated here.** Each class hashes its embedded file at first use and throws when it does not match, so no recipe is preset, and no login listed on another site, from a file nobody reviewed.

## Licence

Upstream's `LICENSE.md` at the commit above is the MIT License, copyright 2020 - 2026 Apple Inc. Attribution is given in [THIRD_PARTY_NOTICES.md](../../THIRD_PARTY_NOTICES.md). The file is data, not code; keypaste's combined distribution remains AGPL-3.0-only.

## What the file is asserted to hold

[PasswordRulesTests](../../tests/Keypaste.Core.Tests/PasswordRulesTests.cs) reads this file, not the shipped resource: every site's rules parse, and every site either gets passwords that meet its rules or a refusal saying why, at most ten of them. [SitePasswordRulesTests](../../tests/Keypaste.Core.Tests/SitePasswordRulesTests.cs) holds it to the pinned digest and the site count.

## Re-vendoring a newer file

keypaste never fetches it at run time; an update is reviewed and vendored by hand.

1. Download `quirks/password-rules.json` and `quirks/shared-credentials.json` at a newer commit and read each diff: a rule that loosens a site's rules, or names a site it shouldn't, and any added or widened group, which lists a login on more sites (THREATS.md T-70), are the reason this is reviewed.
2. Replace `password-rules.json`, and `LICENSE` if it changed, and update the commit, dates and sizes here and in THIRD_PARTY_NOTICES.md.
3. Update `SitePasswordRules.Digest`, `SharedSignIns.Digest` and the counts `SitePasswordRulesTests` and `SharedSignInsTests` assert, and run `PasswordRulesTests`.
