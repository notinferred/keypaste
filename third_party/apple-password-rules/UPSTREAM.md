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

The file lists, for sites whose sign-up pages don't say so, the password rules they enforce, each written in the syntax of the HTML `passwordrules` attribute. It is vendored verbatim: `password-rules.json` is upstream's bytes.

## The digest

**The SHA-256 pin lives in exactly one place, `Keypaste.Core.SitePasswordRules.Digest`, and is not restated here.** `SitePasswordRules` hashes the embedded file the first time a site's rules are looked up and throws when it does not match, so no recipe is preset from a file nobody reviewed.

## Licence

Upstream's `LICENSE.md` at the commit above is the MIT License, copyright 2020 - 2026 Apple Inc. Attribution is given in [THIRD_PARTY_NOTICES.md](../../THIRD_PARTY_NOTICES.md). The file is data, not code; keypaste's combined distribution remains AGPL-3.0-only.

## What the file is asserted to hold

[PasswordRulesTests](../../tests/Keypaste.Core.Tests/PasswordRulesTests.cs) reads this file, not the shipped resource: every site's rules parse, and every site either gets passwords that meet its rules or a refusal saying why, at most ten of them. [SitePasswordRulesTests](../../tests/Keypaste.Core.Tests/SitePasswordRulesTests.cs) holds it to the pinned digest and the site count.

## Re-vendoring a newer file

keypaste never fetches it at run time; an update is reviewed and vendored by hand.

1. Download `quirks/password-rules.json` at a newer commit and read the diff: a rule that loosens a site's rules, or names a site it shouldn't, is the reason this is reviewed.
2. Replace `password-rules.json`, and `LICENSE` if it changed, and update the commit, dates and sizes here and in THIRD_PARTY_NOTICES.md.
3. Update `SitePasswordRules.Digest` and the site count `SitePasswordRulesTests` asserts, and run `PasswordRulesTests`.
