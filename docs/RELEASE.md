# Releases

What keypaste has published, how a release is cut, and how an installation is verified. [release-targets.json](../release-targets.json) is the definition: it owns the matrix, publication dates and what each target claims. [CHANGELOG](../CHANGELOG.md) records changes by version.

## States

Every release claim uses one of four states, with version, platform and evidence.

| State | Required evidence |
|---|---|
| Implemented | Source and relevant behavior checks pass. |
| Packaged | A versioned distributable exists, its contents are checked and its checksum is recorded. |
| Published | That distributable is available at a permanent, anonymous public URL. |
| Installation-verified | The public download is verified, installed and exercised on the claimed OS and CPU architecture, with retained results. |

Expiring CI artifacts do not establish publication. A source build, a CLI demo or a green pipeline does not establish a release. Every advertised behavior needs evidence from the version that contains it.

keypaste.com's product labels map onto these states:

- **Beta**: at least one part is Published (pre-1.0), and its page says which parts are only Implemented.
- **Building**: Implemented, at most Packaged internally, nothing Published.
- **Planned**: not yet Implemented.

<a id="current-distribution--2026-09-07"></a>
<a id="current-distribution"></a>

## Published releases

The public release is 1.0.2, the desktop app and the CLI and MCP bridge, at `https://dl.keypaste.com/v1.0.2/`, published on 2026-12-11. Later source changes are Unreleased in CHANGELOG.

| Release | Implemented | Packaged | Published | Installation-verified |
|---|---|---|---|---|
| `v1.0.2` desktop app and CLI | Tag `v1.0.2` at `34ed5591` | As 1.0.1, with `.deb`, `.rpm` and the Linux repository archive; release run 48683965917 on the tag's ci run 48683966033, whose `preinstall` installed the exact files through Homebrew, Scoop, apt and dnf before publishing | 2026-12-11; advertised after `install.yml` run 48693705436 passed; the update feed, Homebrew tap and Scoop bucket name it (run 48695823959), and the signed apt and dnf repository serves it (run 48697227806) | On runner images, not on the OS floors: `install.yml` run 48693705436 ran the published install blocks on `ubuntu-24.04`, `ubuntu-22.04-arm`, `macos-15` and `windows-2025`, and run 48697452883 installed through the public Homebrew tap, Scoop bucket and apt and dnf repository. The manual desktop checklist is still to be run on each platform |
| `v1.0.1` desktop app and CLI | Tag `v1.0.1` at `76774a67` | As 1.0.0; release run 47959692542 on the tag's ci run 47959692470, notarization runs 47965600733 and 47966288064 | 2026-12-08; advertised after `install.yml` run 47975051814 passed, and the update feed names it (run 47980599111) | On runner images, not on the OS floors: `install.yml` ran the published install blocks on `ubuntu-24.04`, `ubuntu-22.04-arm`, `macos-15` and `windows-2025`. The manual desktop checklist is still to be run on each platform |
| `v1.0.0` desktop app and CLI | Tag `v1.0.0` at `c48b40bc` | The macOS DMG (Developer ID, notarized and stapled), the Windows MSI (Authenticode), the Linux AppImage, four CLI archives, checksums, a release manifest and Sigstore attestations; release run 46570242176, app run 46570241888, notarization runs 46573830267 and 46574022500 | 2026-12-01; advertised after `install.yml` run 46575865876 passed, and the update feed names it | On runner images, not on the OS floors: `install.yml` ran the published install blocks on `ubuntu-24.04`, `ubuntu-22.04-arm`, `macos-15` and `windows-2025`, each creating a vault and injecting a value into a child. The manual desktop checklist is still to be run on each platform |
| `v0.3.0` CLI and MCP bridge | Tag `v0.3.0` | Four archives with checksums, a release manifest and a Sigstore attestation bundle | 2026-09-16; every asset fetched anonymously from the origin and its attestation checked | On runner images, not on the OS floors: `install.yml` ran the published install blocks on `ubuntu-24.04` (x64), `ubuntu-22.04-arm` (arm64), `macos-15` and `windows-2025` on 2026-09-16 and 2026-10-05 (F.50), each creating a vault and injecting a value into a child |
| `v0.2.0` | Tag | Four archives with checksums | 2026-09-10; superseded, with the defects SECURITY names | On runner images on all four targets (R.0c) |
| `v0.1.0` | Tag | Four archives with checksums | 2026-07-28; superseded, with the defects SECURITY names | On runner images for Linux x64, macOS and Windows; Linux arm64 not verified |

Superseded releases stay available and immutable. 0.4.0 and 0.5.0 are never published. `v0.5.0-rc.1` is an unadvertised release candidate.

**The desktop app's first release is 1.0.0**, published on 2026-12-01 for Windows x64, macOS arm64 and Linux x64, with the CLI/MCP at the same number on its four targets. `ci.yml`'s package jobs sign the MSI and the DMG, and the AppImage is unsigned and published on its build attestation, as the Linux CLI is. A desktop release is complete when every target it advertises is Published and Installation-verified.

## Distribution matrix

| OS / CPU | RID | Public CLI/MCP | OS floor | Floor evidence | Desktop package in CI | Public desktop installer |
|---|---|---|---|---|---|---|
| Windows x64 | `win-x64` | ZIP with the Authenticode-signed command. 1.0.2: Scoop's `keypaste` | Windows 10 1809 or later | `cited`; .NET 11 floor, no installation on the floor; on Windows 10 Home and Pro, which Microsoft no longer supports, keypaste works but runs on a system [.NET 11 does not list or test](https://github.com/dotnet/core/blob/main/release-notes/11.0/supported-os.md) | Self-contained ZIP; per-user MSI, Authenticode-signed by a release tag's run and `main`'s weekly run and unsigned by every other run | Signed MSI since 1.0.0. Scoop's `keypaste-app` installs its files since 1.0.2. The `keypaste.keypaste` winget manifest uses the MSI and needs a separate submission |
| macOS ARM64 | `osx-arm64` | tar.gz with the notarized command. 1.0.2: Homebrew's formula `keypaste` | macOS 15 or later | `cited`; .NET 11 floor, no installation on the floor | Self-contained tar.gz; `keypaste.app` in a DMG, signed with keypaste's Developer ID (app run 44921556401), checked from the mounted image, and notarized and stapled by `notarize.yml` | Stapled DMG since 1.0.0. Homebrew's cask `keypaste` installs the same DMG since 1.0.2 |
| Linux x64 | `linux-x64` | tar.gz. 1.0.2: Homebrew's formula `keypaste` | glibc 2.35 | `container-check`; Debian 12 runs it, Alpine refuses it | Self-contained tar.gz; unsigned AppImage; `.deb` and `.rpm` with their unsigned apt and dnf metadata; glibc 2.39 | Unsigned AppImage since 1.0.0, with its hash and build attestation. The signed apt and dnf repository serves the `.deb` and `.rpm` since 1.0.2 |
| Linux ARM64 | `linux-arm64` | tar.gz. 1.0.2: Homebrew's formula `keypaste` | glibc 2.35 | `unverified`; same build inputs as x64, no container check | Self-contained tar.gz; unsigned AppImage; `.deb` and `.rpm`, named in the same apt and dnf metadata as x64's; built and checked on `ubuntu-24.04-arm`; glibc 2.39 | From 1.1.0: the AppImage unsigned, with its hash and build attestation, and the `.deb` and `.rpm` through keypaste's signed apt and dnf repository; `install-desktop.yml` checks all three formats on `ubuntu-24.04-arm` and `upgrade-desktop.yml` exercises the AppImage |
| macOS Intel | `osx-x64` | From 1.1.0: tar.gz built and gated on `macos-15-intel`; Homebrew's formula `keypaste` | macOS 15 or later | `cited`; .NET 11 floor, no installation on the floor | Self-contained tar.gz; `keypaste.app` in its own DMG, not a universal binary, built, signed and checked on `macos-15-intel` as the ARM64 DMG is, and notarized by `notarize.yml` | From 1.1.0: the stapled DMG and Homebrew's cask `keypaste`; `install-desktop.yml` and `upgrade-desktop.yml` install it on `macos-15-intel` |
| Windows ARM64 | `win-arm64` | From 1.1.0: ZIP built, signed and gated on `windows-11-arm`; Scoop's `keypaste` | Windows 11 or later | `cited`; .NET 11 floor, no installation on the floor | Self-contained ZIP; per-user arm64 MSI, built, signed and checked on `windows-11-arm` as the x64 MSI is | From 1.1.0: the signed MSI, Scoop's `keypaste-app` and winget's arm64 installer; `install-desktop.yml` and `upgrade-desktop.yml` install it on `windows-11-arm` |
| Linux musl x64 | `linux-musl-x64` | Planned for 1.1.0 stable only, subject to the candidate check below | Alpine 3.23 | `container-check`. The [native x64 check](https://github.com/notinferred/keypaste/actions/runs/50642649175/job/156266132374) installed the archive on Alpine 3.23.8 and verified it with KeePassXC 2.7.11. | None; the app has no musl build | None |

- The desktop Linux packages have a higher floor because `ci.yml`'s package jobs build on `ubuntu-24.04` and `ubuntu-24.04-arm` and the CLI's `release.yml` on `ubuntu-22.04` and `ubuntu-22.04-arm`.
- A desktop package is published only when the definition offers it (`internal: false`) and records it signed under a policy that is not `none`; while any package is held back, the publish job refuses the whole release, CLI included.
- The Linux AppImage is not signed. Check its published hash and GitHub build attestation. [require-release-assets.sh](../scripts/require-release-assets.sh) accepts `signed: false` with `unsigned_basis: attestation` only for the `linux-x64` and `linux-arm64` AppImages when their component names the attestation workflow.
- The `.deb` and `.rpm` are not signed themselves. Each has a build attestation. On both CPUs, apt and dnf check each package's SHA-256 through the same [signed repository metadata](#linux-repository). Only the `.deb` and `.rpm` for `linux-x64` and `linux-arm64` and the single `linux-x64` metadata archive may use `signed: false` with `unsigned_basis: repository`.
- Before the first publication of `linux-musl-x64`, `"publish": "release"` builds and checks the CLI archive on a candidate and keeps it in `checked-linux-musl-x64`. Staging takes only `dist-*`, so the candidate neither publishes nor records this archive. The stable tag requires the [successful archive check](../scripts/require-musl-candidate.sh) in the latest recorded candidate's release run for that version and checks its own archive too.
- To defer that first publication, change the field to `"publish": "none"` and remove the planned download from the installation page. When recording the first stable archive, remove the field so subsequent candidates include it. [The publication policy](../scripts/lib/published-by.jq) applies to new tags. Published records retain their inventories, and no future release can drop an already published RID.
- A source route does not establish tested binary support.
- A new target needs an explicit minimum version and native verification, Intel macOS included.

## Floor evidence

Each target's OS floor in the definition carries one of these `floor_evidence` values. [verify-release-matrix.sh](../scripts/verify-release-matrix.sh) reads this table and enforces each value's requirement.

| `floor_evidence` | Meaning | Gate requirement |
|---|---|---|
| `container-check` | A repository check runs the binary in a named compatibility image | An `os_floor`. For `linux-x64`, Debian 12 must run the glibc binary and Alpine must refuse it. For `linux-musl-x64`, a clean Alpine 3.23 container must install the archive and run it before adding KeePassXC to check vault compatibility. |
| `runner-image` | The floor follows from the build image | An `os_floor`. NativeAOT and the self-contained app link against the build machine's glibc. |
| `unverified` | The asserted floor has no supporting run | An `os_floor` and a `floor_caveat` reproduced on every page stating the floor. |
| `cited` | An external source states the floor | An `os_floor`, `floor_citation` and `floor_caveat`; this does not establish an observed installation. |
| `none` | No floor is claimed | No `os_floor`. |

`macOS 15` and `Windows 10 1809` are cited .NET 11 floors, and keypaste has no recorded installation on them. The Linux x64 check establishes Debian 12 compatibility, not the stated glibc 2.35 minimum. Every recorded installation, CLI/MCP and internal desktop alike, ran on runner images above these floors.

## Cutting a release

1. Refresh the vendored Public Suffix List with [update-public-suffix.sh](../scripts/update-public-suffix.sh), as an ordinary commit. A tag refuses a list more than 60 days old.
2. Set the source version and add a whole-line `## <version>` heading to CHANGELOG that matches it exactly, prerelease suffix included.
3. Optionally, try the real-tool jobs early: `gh workflow run ci.yml --ref main -f only_tools=true` while `main` is at the release commit. That run is never release evidence; it only shows a tool failure before the tag.
4. Create the tag `v<version>` at the commit from steps 1 and 2, once it is on `main`, as the organization's GitHub App: `gh api repos/notinferred/keypaste/git/refs -f ref=refs/tags/v<version> -f sha=<commit>` with the App's token. The ruleset "protect release tags" lets only an organization admin and the App create, move or delete it, so a release, its runs and its deployments carry the App's name, never a person's. The tag starts its own `ci.yml` run, which runs every job, the real AI tools included, and signs and attests the desktop candidates. That run is the release's evidence: no other run at the commit counts.
5. `release.yml` waits for the tag's ci run and refuses unless it is green with its tools, desktop, `package-signed` and `scripts + workflows` jobs ([require-green-gates.sh](../scripts/require-green-gates.sh)). When it refuses:
   - A runner or infrastructure failure: re-run the tag run's failed jobs with `gh run rerun <id> --failed`, then the release run's failed jobs.
   - A flaky tools job: the same re-run, since the gate reads each job's latest attempt; then record the flake to diagnose, as [Spending](../CONTRIBUTING.md#spending) says.
   - A check that really fails: fix it on `main` and cut a new version. A pushed release tag is not moved or reused, and the new version needs its own CHANGELOG heading.
   - The guard's 40-minute wait ran out: nothing was uploaded, so re-run the release run once the tag's ci run has finished.

   `release.yml` then runs the [checks only a tag reaches](#checks-only-a-tag-reaches) and builds and tests the binaries.
6. `release.yml`'s `notarize` job submits the macOS packages to Apple's notary service and waits for its answers, up to 90 minutes; no run fails while Apple works, and nothing is dispatched by hand. Once Apple has notarized them, the same run takes the stapled DMG, stages and attests the release, installs it through every package manager ([Installing before publication](#installing-before-publication)), publishes, and verifies what the public origin serves. It then copies a finished version to GitHub, or rehearses the copy for a candidate ([GitHub mirror](#github-mirror)). The run ends green unless a finished version's copy fails, which leaves the release itself complete. If Apple has not answered in 90 minutes, the job fails and nothing was uploaded: re-run the release run's failed jobs, which submit again. If an install fails, nothing was uploaded: fix it on `main` and cut a new version, as for any check that really fails.
7. Record each published component in `published[]` by hand with `advertised: false`. Take `rids` from the files published for that version. For the app, also record the public package kinds for each RID in `package_kinds`. For the CLI/MCP, also record `desktop_extension: true` when the version published the Claude Desktop extension. Check these lists against the tag's definition and attested manifests. Older versions must still verify and remain available for rollback when a later version adds a platform or package.
8. Dispatch `install.yml` with that `version` to exercise the published download before any page points at it.
9. Once it passes, mark the version advertised and update [install.md](install.md) and the other download pages. Until then, the last verified release stays advertised. For a release with the desktop app, once that commit is on `main`, dispatch `update-feed.yml` with the version and an optional one-line note, so installed copies offer it, and sign the Linux repository on your own computer, from a checkout of that commit: `KEYPASTE_REPO_SIGNING_KEY="$(keypaste get <item> --field KEYPASTE_REPO_SIGNING_KEY --reveal)" scripts/sign-linux-repo.sh <version>`, which hands the signatures to `publish-linux-repo.yml` ([Linux repository](#linux-repository)). Once `update-feed.yml` has written the tap and bucket and `publish-linux-repo.yml` the repository, dispatch `install.yml` with the `version` and `-f routes=true`: it installs through the public Homebrew tap, Scoop bucket and apt and dnf repository on clean runners and records each result. Then submit winget's manifests, as the **Package managers** item under [Last known good and recovery](#last-known-good-and-recovery) says. The after-publish install only records the result: if it fails, the version is withdrawn and the fix ships as the next patch version, through [Withdrawing a bad release](#withdrawing-a-bad-release).
10. Record the result under [Published releases](#published-releases), keeping a successful run for every claimed result; the Installation-verified column cites the `install.yml` runs, routes included. In the same change, the version's record moves together: its row and the paragraph above it, [FEATURES](FEATURES.md)' line for the version, and each Unreleased mark in [SECURITY](../SECURITY.md#guarantees-and-limits), [THREATS](../THREATS.md) and FEATURES that the version carries, which becomes its number. keypaste.com's Help and Developers pages then sync to the commit from step 9 that advertises it, not the tag, whose install guide still names the version before, so the site describes the version it offers.

A release rests on CI's evidence alone: the [manual desktop checklist](desktop-checklist.md) is no release gate. Its items are what CI does not yet observe, and each moves into CI where it can be automated.

The first tag after a change to how a release is gated or built is a release candidate, `v<version>-rc.<n>`, left unadvertised, so a defect in the pipeline uses up a candidate's version rather than a release's. A candidate's run stays green when its GitHub rehearsal fails, so read its `rehearse the GitHub mirror` job before tagging the finished version.

Published paths are immutable. An upload that stops partway uses up its version, so recovery is a new version number, as [Last known good and recovery](#last-known-good-and-recovery) describes.

### Installing before publication

Since a published version can't be changed, the before-publish install is the blocking gate, and it must use the exact files and checksums that will be published, with no rebuild in between. So `release.yml` publishes to dl.keypaste.com in three jobs. `stage` gathers the files, writes `SHA256SUMS` and the manifests, attests them and keeps them as one artifact. `preinstall` installs from that artifact on clean runners, and `publish` uploads the same artifact once every route passed, after checking each hash and attestation again.

| Route | Runner | Installs |
|---|---|---|
| Homebrew | `macos-15` and `macos-15-intel` | The cask, on the stapled DMG, and the formula, on the macOS CLI archive, from a local tap |
| Scoop | `windows-2025` and `windows-11-arm` | `keypaste-app`, on the MSI, and `keypaste`, on the CLI ZIP, from a local bucket, with Scoop pinned by commit; `keypaste-app`'s `keypaste:` links and `.kdbx` Open with are checked after its install, after a forced update and after its uninstall |
| apt and dnf | `ubuntu-24.04` and `ubuntu-24.04-arm` | The `.deb` in clean Ubuntu 24.04 and Debian 13 containers and the `.rpm` in Fedora 43, through the release's repository metadata signed with a throwaway key |

[publish-package-managers.sh](../scripts/publish-package-managers.sh) writes the Homebrew and Scoop entries from the staged manifests, the same writer that later pushes them, pointed at the staged folder instead of dl.keypaste.com, so what is tested is what is published. [exercise-package-managers.sh](../scripts/exercise-package-managers.sh) and [exercise-linux-packages.sh](../scripts/exercise-linux-packages.sh) install each entry, check that `keypaste --version` is the release's, that an app entry installed the app, and that `keypaste update` names the route that installed it, then uninstall it and find nothing left. On macOS and Linux they also answer `keypaste uninstall` in a terminal, as a person does, and find keypaste, its package's record and its files in `~/.keypaste` gone; on Windows that is checked by hand ([desktop-checklist](desktop-checklist.md)).

## Last known good and recovery

A release is promoted as last known good by being advertised, and recovered from by being withdrawn and replaced by a later version. No published path is rewritten or deleted, since a copy, a checksum or an attestation someone already holds must keep matching what the origin serves.

### What marks last known good

- **The pointer.** The last known good release of a component is the highest version in the definition's `published[]` for that component with `advertised: true`, never a prerelease, wherever its entry sits in the list. Steps 8 to 10 of [Cutting a release](#cutting-a-release) promote a version by setting that flag, by hand, after its installation is verified. [verify-release-matrix.sh](../scripts/verify-release-matrix.sh) holds [install.md](install.md) to the last advertised entry in the list, which is the same version unless a backport was appended after a higher release, and keypaste.com's repository holds its download page to the definition on `main`.
- **The feed's copy.** `latest.json` names the version installed desktop apps are offered. It follows the definition's pointer for the app: [publish-update-feed.sh](../scripts/publish-update-feed.sh) writes only a version advertised there, and moves back only to the last known good once the version it names is no longer advertised. It reads the production bucket back only from `https://dl.keypaste.com`, and any other bucket only from another origin.
- **Promotion and withdrawal.** Both require explicit approval and a reviewed commit to `main`. Dispatch `update-feed.yml` manually from `main`. Its `contents: read` job holds the only credential for writing `latest.json`. `release.yml` writes only new version prefixes and refuses a nonempty prefix.

### Withdrawing a bad release

A release is bad when a defect it carries should stop new installations of it: data loss, a security defect, or a package that does not install. Each step can be undone, as noted.

1. **Withdraw it from the pointer.** In one commit to `main`, set `advertised: false` on each of the version's `published[]` entries, add the defect to its `known_defects`, and point [install.md](install.md) back at the last known good version. Run `bash scripts/verify-release-matrix.sh` before pushing; it fails while any page still names the withdrawn version. The entries stay: `published[]` is append-only. Undo: revert the commit.
2. **Move the feed and the package managers back.** `gh workflow run update-feed.yml --ref main -f version=<last known good> -f back_to_last_known_good=true`, with an optional `-f notes=…`. It refuses unless the version the feed names is no longer advertised and the version given is the last known good. Copies older than the last known good are then offered it; copies already on the withdrawn version are offered nothing, since the app never offers a version below its own (`UpdateFeed.IsOfferedTo`). A copy that was offered the withdrawn version before the move reads the feed again when its person chooses Update, and refuses with nothing downloaded once the feed no longer names that version (`UpdateRefusal.NoLongerOffered`). Once the feed has moved, the same run's [publish-package-managers.sh](../scripts/publish-package-managers.sh) `push <last known good>` writes the Homebrew tap and Scoop bucket back to that version.

   Move apt and dnf back with freshly signed metadata. Older signatures remain valid indefinitely. `gh workflow run publish-linux-repo.yml --ref main -f version=<last known good> -f prepare_back_to=true` rebuilds that version's metadata from its published packages, dated now, and keeps it as the run's `back-to-<version>`. On the local signing computer, `KEYPASTE_REPO_SIGNING_KEY="$(keypaste get <item> --field KEYPASTE_REPO_SIGNING_KEY --reveal)" scripts/sign-linux-repo.sh --back-to <last known good> <that run's id>` signs it and dispatches its publication. [publish-linux-repo.sh](../scripts/publish-linux-repo.sh) and the signing script refuse unless the live repository names a version the definition no longer advertises and the version given is the last known good. Both require exactly that release’s packages, a later apt `Release` date and a higher dnf `revision` than that release had. The one rehearsal used a staging copy and a throwaway key. `install-desktop.yml` run 48194895977, dispatched with `-f rehearsal=true -f dev=true -f back_to=true` on a ci run's packages, ran [rehearse-linux-back-to.sh](../scripts/rehearse-linux-back-to.sh). There the real `--prepare-back-to` and `--back-to` moved a local origin from a withdrawn version back to the last known good, refused the old metadata signed again, and apt on Ubuntu 24.04 and dnf on Fedora 43 then installed from what the origin served. The provenance check and the upload were stand-ins, since no attested release or bucket credential was used.

   Undo: advertise the version again (step 1's revert), then dispatch `update-feed.yml` with it, without `back_to_last_known_good`, and sign its repository again with `sign-linux-repo.sh <version>`.
3. **Move keypaste.com back.** Point its download page at the last known good in keypaste.com's repository, and once the page is deployed, run that repository's disclosure check against the served page. Undo: revert that commit.
4. **Tell people.** From 1.1.0, edit the version's [GitHub release](https://github.com/notinferred/keypaste/releases): mark it as a pre-release, which takes its Latest label away, and put the defect and the version to use instead at the top of its notes. Its files stay. Undo: remove the mark and the warning. Add the defect under the withdrawn version in [CHANGELOG](../CHANGELOG.md) and, for a security defect, in [SECURITY](../SECURITY.md) with a GitHub security advisory. The MCP bridge never checks for updates, the CLI checks only when someone runs `keypaste update`, and a desktop app already on the withdrawn version sees an offer only once a later release exists, so these notices and step 5 are how those people learn of it.
5. **Replace it.** Cut a new version through [Cutting a release](#cutting-a-release), with the fix or with the last known good's code reverted onto `main`, at a version above the withdrawn one. Promoting it moves the feed forward, which reaches every copy on the withdrawn version; its `notes` say what the withdrawn version got wrong. Nothing undoes a published version; a defect in the replacement is withdrawn the same way.

The withdrawn version's files stay at their paths, with their checksums and attestations, and pages stop naming them.

**When no other release is advertised**, withdrawing one leaves no last known good. The pages then offer no download, only a source build, until step 5's replacement is promoted:

- Step 1 replaces [install.md](install.md)'s install blocks with one marked `<!-- install:source -->` that points to [Building from source](install.md#building-from-source). `verify-release-matrix.sh` accepts nothing advertised only while each component's highest release is unadvertised and records its defects ([all-withdrawn.jq](../scripts/lib/all-withdrawn.jq)). It then requires the source block, no other install block and no published origin on the pages that carried the download, and it still requires the upgrade notice for the withdrawn version. It skips the OS floor checks, since no page offers a package.
- Step 2 is skipped. There is no earlier version to move the feed back to. Copies on the withdrawn version are offered nothing until a later release, so the feed keeps naming it.
- In step 3, keypaste.com's `release.js` sets `withdrawn`, so its download page names no download and points to building from source and its Download buttons lead to that page. The same commit syncs its Help and Developers pages to the `main` commit that carries step 1's install.md, since they are copies of the docs and would otherwise keep the withdrawn install commands. That repository's disclosure check then refuses any page that still names a withdrawn download.
- `install.yml`'s weekly run, with a blank version, installs nothing and says so. A published version that is named still installs, from the install page its tag published, since install.md no longer has its blocks. Its origin job still checks that every published file stays at its path, starting from the last published origin.

### A partial upload

An upload that stopped partway was never advertised, so the pointer, the feed and the pages still name the last known good, and none of them moves. Its prefix keeps what it holds: `publish-release.sh` refuses a prefix that is not empty, so the version cannot be completed or retried. Leave it out of `published[]`, name it as never published under [Published releases](#published-releases), as 0.4.0 and 0.5.0 are, and cut the next version through [Cutting a release](#cutting-a-release).

- **Package managers.** 1.0.2: the Homebrew tap `notinferred/homebrew-keypaste` and the Scoop bucket `notinferred/scoop-keypaste` follow the feed, since `update-feed.yml` writes them for the version it offers. [Withdrawing a bad release](#withdrawing-a-bad-release)'s step 2 moves them back to the last known good with the feed, and step 5's promotion moves them forward. winget's `keypaste.keypaste` does not follow the feed: `publish-package-managers.sh winget <version> <dir>` renders its manifests for the signed MSI from the same release manifest. Submit them manually in a pull request to `microsoft/winget-pkgs`. A withdrawn version stays in winget until a pull request there removes it.
- **Browser extension stores.** The extension ships separately through the Chrome Web Store, Microsoft Edge Add-ons and Firefox Add-ons, and a browser updates it only to a higher version. A bad extension version is replaced by resubmitting the last known good extension at a higher version to each store, whose review sets how soon it arrives. Once Chrome, Edge and Firefox all list a new extension version, one product commit raises the `extension` pin and `ExtensionVersions.Expected` to it, so Settings never calls an extension behind that a browser can't update yet. The extension's versions are a line of their own, three numbers by [Semantic Versioning](https://semver.org), since the stores take no `-rc` suffix and a fourth number breaks it: they need not match the app's, the app names the oldest it works with in `ExtensionVersions.Expected`, and a page naming both calls it the extension's version (decided on 2026-12-10, when its 1.0.3 shipped with app 1.0.2).

### Rehearsal

The rehearsal moves a feed through a withdrawal and back, against a bucket that no installed copy reads; the app's origin is fixed in code (`UpdateClient.Origin`), so nothing reaches the public channel.

- **On every ci run.** `publish-update-feed.sh --selftest` runs each refusal and each move, the move back included, against a fake bucket and origin.
- **With credentials.** It needs a separate R2 bucket with a public URL, never `keypaste-public-dl`, and an R2 token scoped to that bucket alone. From `keypaste/`, with `R2_BUCKET`, `R2_ACCOUNT_ID`, `AWS_ACCESS_KEY_ID` and `AWS_SECRET_ACCESS_KEY` naming it, `AWS_DEFAULT_REGION=auto`, `KEYPASTE_FEED_ORIGIN` set to its public URL, and `KEYPASTE_RELEASE_DEFINITION` set to a scratch definition listing app releases `9.0.0` and `9.0.1`, both advertised:
  1. Upload an empty `v9.0.0/keypaste-app-9.0.0-manifest.json` and `v9.0.1/keypaste-app-9.0.1-manifest.json`, then run `scripts/publish-update-feed.sh 9.0.0` and `scripts/publish-update-feed.sh 9.0.1`: the bad release is now offered.
  2. Run `scripts/publish-update-feed.sh --back-to 9.0.0`: it refuses, since 9.0.1 is still advertised. Set 9.0.1 `advertised: false` in the scratch definition and run it again: the read-back shows 9.0.0.
  3. Undo it: advertise 9.0.1 again and run `scripts/publish-update-feed.sh 9.0.1`. Then withdraw it again, move back again, add `9.0.2` with its manifest, advertised, and run `scripts/publish-update-feed.sh 9.0.2`: the replacement moves the feed forward.
  4. On a throwaway branch, set the current release's entries `advertised: false` and run `bash scripts/verify-release-matrix.sh` to see each page step 1 would change; then delete the branch.
  5. Keep each command's output as the rehearsal's evidence, then delete the bucket and its token.

## Release requirements

Advertise a target, or change its public install URL, only after these pass.

1. **One version and supported matrix.** The definition records each advertised target's runner, CPU, package format, OS floor and evidence, apart from `source_only` routes. Each component records whether it `publishes`, its origin, and the workflow whose attestation covers it. `published` is append-only, keyed on version **and** component. Workflows and publication allowlists derive from the definition; projects and download pages are checked against it.
2. **Installable desktop packages.** A signed Windows installer, a Linux AppImage tested on its runtime floor, and a signed, notarized macOS DMG of `keypaste.app` (3.5b). A package is published only where the definition records it signed under a policy that is not `none`, apart from the Linux AppImage, published unsigned on its build attestation. Until then it is internal, unsigned and refused by the publication path.
3. **Publisher verification.** Check the Windows signature, publisher and timestamp, and macOS signing, notarization and Gatekeeper assessment (3.5b). The macOS CLI of `v0.3.0` and earlier is unsigned and unnotarized, as disclosed; from 1.0.0 it is notarized, and Gatekeeper looks its ticket up online. A signature does not guarantee [SmartScreen reputation](https://learn.microsoft.com/en-us/windows/apps/package-and-deploy/smartscreen-reputation). Every CLI/MCP asset from `v0.3.0` on carries a build attestation ([SECURITY](../SECURITY.md#verifying-a-release)); it authenticates origin and is not a signature or a reproducibility claim.
4. **Anonymous public installation.** Download every promised asset without credentials, verify hashes and signatures, install without an SDK, and exercise the released workflows: injection, approval and setup. Desktop checks cover native rendering, vault operations and CLI/app interoperability, such as creating a vault in the app and opening it with the CLI. CLI patches do not depend on unfinished desktop features.
5. **Complete publication before promotion.** [release-completion.sh](../scripts/release-completion.sh) writes the completion record and verifies the public assets before any download page, package-manager entry or update channel changes.
6. **Upgrade, uninstall and recovery.** Test upgrades with existing vaults, settings and client connections, and interrupted upgrades. Uninstall keeps user vaults. Keep previous installers and record backward readability. Automatic updates need a verified update path. 4.7d and 4.7e2 hold this evidence for internal candidates; 4.7c2 records the first real-release upgrade.
7. **Retained evidence.** Record the commit, tag, hashes, URLs, signing identity, tested OS/CPU versions, installation and GUI observations, upgrade results and known limits, with durable links. Artifact expiry must not erase release evidence.

A signing claim needs a verified identity and delivered files. Package managers and agent marketplaces carry a version only after it is published and verified. Marketing and announcements are not release gates.

<a id="what-exists"></a>

## Pipeline

### CLI and MCP build

[release.yml](../.github/workflows/release.yml) builds the CLI/MCP natively on each target the definition lists, on a runner of its own CPU, and tests the NativeAOT binaries, KeePassXC compatibility included, before publication. Each target runs `bash scripts/verify.sh aot` with `KEYPASTE_RELEASE_VERSION` set, from a fresh restore, as ci's `aot` job runs it for linux-x64. A target built on `ubuntu-22.04` for its glibc floor runs it `--prepare-only`, and the `keepassxc` job reads its packaged archive with KeePassXC 2.7 on `ubuntu-24.04` (or `-arm`) with `--test-only`, since 22.04 packages KeePassXC 2.6; publish waits for both. `linux-musl-x64` builds on `ubuntu-24.04` in containers, since GitHub's own steps don't run in Alpine: [musl-cli.sh](../scripts/musl-cli.sh) runs `verify.sh aot --prepare-only` in .NET's Alpine 3.24 SDK image, the oldest Alpine the pinned SDK ships for, then verifies the archive checksum and installs the packaged CLI on a clean Alpine 3.23. The installed CLI reports its version and runs `--selftest` before any extra packages are installed. The `--test-only` phase checks what it writes with Alpine's own KeePassXC 2.7.11. The `aot-musl` job in ci exercises the same path with a test archive. Its gates leave out the demo pages and the app driver's approval and policy gates, since no app is built for musl. A dispatch builds and verifies without publishing. Each archive's `THIRD_PARTY_NOTICES.md` must list exactly the NuGet packages it ships: after a dependency change, restore both solutions and run [third-party-notices.sh](../scripts/third-party-notices.sh) `generate`.

### Publication

[publish-release.sh](../scripts/publish-release.sh) is the only writer of version prefixes in the R2 bucket, [publish-update-feed.sh](../scripts/publish-update-feed.sh) the only writer of `latest.json`, and [publish-linux-repo.sh](../scripts/publish-linux-repo.sh) the only writer of the Linux repository's metadata. [publish-github-release.sh](../scripts/publish-github-release.sh) is the only writer of GitHub Releases, which hold a copy.

- It rechecks hashes, adds source and licences, writes a manifest and Sigstore bundle per component into one version prefix, and limits which files upload.
- It refuses unless a listing shows the prefix empty and a positive control lists an existing release. [verify-release-destination.sh](../scripts/verify-release-destination.sh) tests these refusals without credentials.
- Desktop packages are not rebuilt: `release.yml` takes the tag's `ci.yml` run, holds each package to [verify-desktop-candidate.sh](../scripts/verify-desktop-candidate.sh), then attests what it publishes.
- What uploads is the artifact `release.yml`'s `stage` job made, after `preinstall` installed it through every package manager ([Installing before publication](#installing-before-publication)).
- [verify-provenance.sh](../scripts/verify-provenance.sh) checks the public bytes after upload and on `install.yml`'s Linux leg.
- macOS publishes from `notarize.yml`, which `release.yml`'s `notarize` job calls with the tag's ci run and its own run. The `notarized` job then holds what it notarized to both with [require-notarized-macos.sh](../scripts/require-notarized-macos.sh): the stapled DMG seals the same code as the one `ci.yml` attested for the tag and Gatekeeper accepts it, and the notarized CLI archive is this run's own bytes, whose code runs quarantined. The publish job then publishes the stapled DMG and attests it.

[verify-release-matrix.sh](../scripts/verify-release-matrix.sh) holds the definition, workflows, projects and download pages to each other. keypaste.com's repository checks its own download page.

### GitHub mirror

From 1.1.0, each finished version is also a [GitHub Release](https://github.com/notinferred/keypaste/releases), a copy of what dl.keypaste.com serves. Updates, Homebrew, Scoop, winget, apt and dnf read dl.keypaste.com alone.

- **Contents.** Every file [release-completion.sh](../scripts/release-completion.sh) names for the version's components: packages, archives, source, checksums, manifests and attestation bundles. A target added to the definition is included without another list. GitHub adds its own source archives, which leave out the submodules, so use `keypaste-<version>-source.tar.gz`.
- **Notes.** The text under the version's CHANGELOG heading, with its relative links pointed at the tag. GitHub refuses very long notes, so past 120,000 characters they stop after the last whole entry that fits and link to the rest.
- **Order.** The `mirror on GitHub` job starts after `publish` has verified dl.keypaste.com, so its failure cannot stop or change the release. It downloads the public files again and checks their attestations, fills a draft that only people who can write to the repository see, compares each file's size and SHA-256 with GitHub's, and only then publishes it. It refuses if the tag no longer names the released commit.
- **Permission.** The job's token has `contents: write`, which no other job in `release.yml` has. The step that downloads the files does not receive the token.
- **Candidates.** The `rehearse the GitHub mirror` job does the same download and checks with a read-only token, reads the real tag, and copies to a simulated GitHub. Nothing appears on GitHub.
- **Latest.** GitHub labels the release Latest as soon as it is published, before the version is advertised here.

When `mirror on GitHub` fails, the run turns red and the release on dl.keypaste.com is unaffected. Re-run that job alone from the same run, which GitHub allows for 30 days: it resumes the draft, sends only what is missing, clears an upload that broke off, and writes nothing if the release is already complete. It never changes a published release. If it reports a conflict, compare the draft with dl.keypaste.com. Delete a draft that is wrong and re-run the job, and never move the tag. If the `publish` job itself fails after its upload, the copy is skipped, and re-running `publish` refuses because the version is already there, so that version stays without a GitHub copy.

### Update feed

`https://dl.keypaste.com/latest.json`, `{"schema": 1, "version": "1.0.1", "notes": "…"}`, is the one mutable file on the origin: the release the desktop app's updater offers. The app builds every other address from its version, `v<version>/keypaste-app-<version>-<rid>.<ext>` and its `.sha256`, so the feed cannot point elsewhere. [update-feed.yml](../.github/workflows/update-feed.yml), dispatched by hand on `main`, runs [publish-update-feed.sh](../scripts/publish-update-feed.sh), which writes it only for a release version the definition records published for the app and advertised, whose desktop manifest the bucket holds, and that is later than the version the feed names now, or, after a withdrawal, is the last known good ([Withdrawing a bad release](#withdrawing-a-bad-release)). Unreleased: once the feed has moved, the same run's [publish-package-managers.sh](../scripts/publish-package-managers.sh) writes the Homebrew cask and formula and the Scoop entries for that version, from its release manifests, with a token the notinferred GitHub App mints for those two repositories alone. The feed is not signed: no key the pipeline holds is one the app could check, so the installed bytes carry the checks instead ([THREATS](../THREATS.md) T-67).

### Linux repository

Since 1.0.2, the apt and dnf repository at dl.keypaste.com has served the x64 desktop app and its command. Version 1.1.0 adds arm64. Both require glibc 2.39 or later on Ubuntu 24.04+, Debian 13+ or a supported Fedora release. The package manager handles updates and the app's own updater stays off.

`ci.yml` builds the `.deb` and `.rpm` from each AppImage's payload. The Linux repository job collects both CPUs' packages into one set of metadata. It keeps the archive name `keypaste-app-<version>-linux-x64-repository.tar.gz` for compatibility. The apt indexes live under `dists/stable/main/binary-amd64` and `dists/stable/main/binary-arm64`. A single `rpm/repodata` covers both architectures. `release.yml` publishes the archive and packages in the version's folder. [publish-linux-repo.sh](../scripts/publish-linux-repo.sh) publishes the signed metadata and public keys at the stable repository paths.

The packages rely on the app turning off .NET's diagnostics port itself on Linux ([THREATS](../THREATS.md) T-18), since nothing in them sets the variable: a commit without that change must not build them, so it merges before or with them.

Sign the metadata locally with [sign-linux-repo.sh](../scripts/sign-linux-repo.sh). Keep the repository key out of CI and automation. `keypaste get` puts the vault field straight into the environment of that one command, after you type the vault's master password. Never put it in a file, a shell profile or an argument. The script checks the release's attestation and requires an advertised version newer than the live one for a normal promotion. It imports the key into a temporary, memory-backed GnuPG home and removes it on exit ([SECURITY](../SECURITY.md#security-laws) law 4). It leaves `~/.gnupg` untouched.

The script checks the signatures and dispatches [publish-linux-repo.yml](../.github/workflows/publish-linux-repo.yml) on `main` through the local `gh` login. Only `InRelease`, `Release.gpg` and `repomd.xml.asc` go to the workflow. The bucket credentials stay in CI. The workflow verifies every signature against `packaging/linux/keypaste.asc` and the exact metadata from the attested release. It refuses an older version outside the [withdrawal procedure](#withdrawing-a-bad-release). It accepts the same version again to finish an interrupted upload and compares what dl.keypaste.com serves with the verified files, including each apt index and the dnf package list named by `repomd.xml`.

The repository uses Ed25519, which apt's `gpgv` and `sqv` and dnf's repository check accept on the supported systems. The key has no expiry because expiration would stop updates until every installation obtained a new key.

People are given two sources, never asked to write their own: `https://dl.keypaste.com/keypaste.sources` for apt, whose `Signed-By` names `/etc/apt/keyrings/keypaste.gpg`, the folder Debian's [third-party repository guidance](https://wiki.debian.org/DebianRepository/UseThirdParty) gives a key added by hand rather than by a package, where the install steps put `keypaste.gpg` once its fingerprint matches, and `https://dl.keypaste.com/keypaste.repo` for dnf, with `repo_gpgcheck=1`. Both are committed in `packaging/linux/`, carried in each release's repository archive, which [verify-linux-packages.sh](../scripts/verify-linux-packages.sh) holds to the committed files, and uploaded by `publish-linux-repo.sh` from that attested archive. [install.md](install.md)'s apt and dnf blocks, when they are added, fetch these files, and have people check the key's fingerprint before apt or dnf trusts it. [exercise-linux-packages.sh](../scripts/exercise-linux-packages.sh), in `release.yml`'s `preinstall` and in `install.yml`'s `routes`, installs through exactly the files the origin serves, fetched as people fetch them, and refuses a `keypaste.repo` without `repo_gpgcheck=1` or a `keypaste.sources` whose `Signed-By` is not `/etc/apt/keyrings/keypaste.gpg`.

The `.deb` and `.rpm` are also direct downloads in the version's folder, each with its `.sha256` beside it and a line in `SHA256SUMS`, which [require-release-assets.sh](../scripts/require-release-assets.sh) requires before anything uploads. The repository's signature does not cover that path, so a page that offers them directly tells people to check that SHA-256; [install.md](install.md) offers no direct `.deb` or `.rpm` download today.

dnf checks the signature on `repomd.xml` (`repo_gpgcheck=1`) and, through it, each package's SHA-256; the `.rpm` carries no signature of its own (`gpgcheck=0`), since signing it would change the bytes the release attested. dnf5 drops a repository whose `repomd.xml` signature is bad and installs nothing from it, though `dnf makecache` still exits 0, so [exercise-linux-packages.sh](../scripts/exercise-linux-packages.sh) checks the install and dnf's reason instead.

**The key.** Created on 2026-12-08: Ed25519, fingerprint `B7B828BFC6A72D4E39CB8B8672C6AE44B93394E3`, its public key committed as `packaging/linux/keypaste.asc`.

**Creating the key, once.** On a Mac with GnuPG (`brew install gnupg`), in a terminal at the repository's root. The keypaste app stays open with the vault unlocked: each command below sends its change to the app, which asks you to allow it, so no master password or key file is typed in the terminal. Two things come first. A terminal runs `keypaste` only once it is linked: Settings › General › keypaste in a terminal › Link. And the command reaches the vault Settings › General › Default vault names, so that must be the vault that is to hold the key; otherwise give `--vault <path>` to each command.

Paste each block on its own and answer the app before pasting the next: a command waits about a minute for the app's answer, and lines pasted behind it can be read by that command rather than run by the shell.

1. Create the item that will hold the revocation certificate. This also shows the app is reached: the terminal says the app has the vault open and will ask you to allow the change. If it asks for a master password instead, press Control-C: the app does not have this vault unlocked.

   ```sh
   keypaste set "keypaste repository revocation" --generate --notes "Revocation certificate for keypaste's apt and dnf repository key"
   ```

2. Make the key in a GnuPG home on a RAM disk, so the secret never touches the drive, and write the public key into the repository:

   ```sh
   ram="$(hdiutil attach -nomount ram://32768 | awk '{print $1}')"
   diskutil erasevolume HFS+ kp-key "$ram"
   export GNUPGHOME=/Volumes/kp-key/gnupg && mkdir -m 700 "$GNUPGHOME"
   gpg --batch --passphrase '' --quick-generate-key 'keypaste repository <contact@keypaste.com>' ed25519 sign never
   fpr="$(gpg --with-colons --list-secret-keys | awk -F: '$1 == "fpr" {print $10; exit}')"
   echo "$fpr"
   gpg --armor --export "$fpr" > packaging/linux/keypaste.asc
   ```

3. Put the secret key in the vault. Piped, `keypaste project set` reads the value as one line from standard input, so it goes from `gpg` to the app without a clipboard, a terminal paste or a file on the drive:

   ```sh
   { gpg --export-secret-keys "$fpr" | base64 | tr -d '\n'; echo; } |
     keypaste project set keypaste-repository KEYPASTE_REPO_SIGNING_KEY --stage release
   ```

4. Attach the revocation certificate GnuPG made, then take the RAM disk away:

   ```sh
   keypaste set "keypaste repository revocation" --attach "$GNUPGHOME/openpgp-revocs.d/$fpr.rev"
   ```

   ```sh
   gpgconf --kill gpg-agent && hdiutil detach "$ram"
   ```

Commit `packaging/linux/keypaste.asc` through a pull request; the first publication puts the key at `https://dl.keypaste.com/keypaste.gpg` and `keypaste.asc`. [install.md](install.md) gains the apt and dnf blocks, with the key's fingerprint, together with the first signed repository.

**At each desktop release**, complete installation verification before [step 9](#cutting-a-release). On the signing computer, use a checkout of `main` with `gpg`, `jq`, `curl`, Python 3 and an authenticated `gh`, and run the following command.

```sh
KEYPASTE_REPO_SIGNING_KEY="$(keypaste get <item> --field KEYPASTE_REPO_SIGNING_KEY --reveal)" scripts/sign-linux-repo.sh <version>
```

The command asks for the vault's master password, then the script signs and dispatches `publish-linux-repo.yml`; the repository is live once that run passes, which the script's last line shows how to find.

**Rotating or revoking the key.** No installed copy fetches the key again by itself: a person's keyring holds the key they downloaded. So a new key, after a compromise or a loss, means every person runs the install page's key step again; until then their updates fail with a signature error rather than installing anything. To rotate, create the new key as above, replace `packaging/linux/keypaste.asc`, the fingerprint on the install page and the vault field in one pull request, sign the next release with it, and say so in CHANGELOG and on keypaste.com's download page. To revoke a compromised key as well, make a RAM disk and GnuPG home as in step 2 of creating the key, save the vault's certificate there with `keypaste get "keypaste repository revocation" --attachment <old fingerprint>.rev -o "$GNUPGHOME/old.rev"`, delete the colon GnuPG put at the start of its `-----BEGIN` line, import the old public key and then `old.rev`, and publish `gpg --armor --export <old fingerprint>` beside the new key, so a person who checks it sees the old one revoked; apt and dnf themselves never see the revocation. Detach the RAM disk afterwards, as in step 4.

### Desktop packages

[ci.yml](../.github/workflows/ci.yml) packages each desktop target the definition lists, on a runner of its own CPU, runs a vault selftest, attests archives built from a tag and keeps them seven days. Its `package-signed` job, which alone holds the permissions to sign in to Azure and attest, runs for a `v*` tag's push and for the weekly schedule on `main`; `package` runs the same steps unsigned for any other run, a push to `main` and a dispatch included. [package-desktop.sh](../scripts/package-desktop.sh) `<rid>` does the publishing and packaging; the workflow keeps the signing steps between its `payload` and `package` phases, and builds and signs the MSI. Every payload carries the NativeAOT `keypaste` beside the app, so a client connected from the app can start `keypaste mcp`; from an AppImage, it reaches it through `~/.local/bin/keypaste`.

| Target | Package | Checked by |
|---|---|---|
| `win-x64`, `win-arm64` | Per-user MSI | [verify-windows-installer.sh](../scripts/verify-windows-installer.sh), without installing: metadata, a major upgrade that also replaces its own version, no signature on a package recorded unsigned, payload, bridge and the per-user PATH entry |
| `linux-x64`, `linux-arm64` | Unsigned AppImage from [build-linux-appimage.sh](../scripts/build-linux-appimage.sh) | [verify-linux-appimage.sh](../scripts/verify-linux-appimage.sh), without running it: desktop entry, AppStream record, payload, and that `AppRun cli` and `AppRun cli mcp` start `keypaste` and the bridge |
| `linux-x64`, `linux-arm64` | [build-linux-packages.sh](../scripts/build-linux-packages.sh) uses nfpm, pinned by SHA-256, to build each `.deb` and `.rpm`. One unsigned apt and dnf metadata archive covers both CPUs. | [verify-linux-packages.sh](../scripts/verify-linux-packages.sh) checks the name, version, CPU and glibc floor without installing. It checks for the absence of package scripts and compares `/usr/lib/keypaste` byte for byte with the AppImage payload. It checks both `/usr/bin` links, the desktop entry and the `keypaste:` link handler. With `--repository`, it checks that the metadata names exactly those packages by SHA-256 under `v<version>/`. |
| `osx-arm64`, `osx-x64` | `keypaste.app` in a DMG, from [build-macos-app.sh](../scripts/build-macos-app.sh) and [build-macos-dmg.sh](../scripts/build-macos-dmg.sh) | `build-macos-app.sh`, launching through LaunchServices with `--selftest`; [check-macos-card.sh](../scripts/check-macos-card.sh) holds the unlock card to being a panel, in the package job and, for `osx-arm64`, again on macOS 26; [verify-macos-cli-link.sh](../scripts/verify-macos-cli-link.sh) for the `/usr/local/bin/keypaste` link |

Each check requires byte-identical payloads that pass `--selftest`. The selftest renders no window, and a native file's presence does not prove it loads.

- **File association.** Each package declares `.kdbx` without taking its default: an Alternate handler in macOS's `Info.plist`, the MIME type `application/x-keepass2` in the Linux `.desktop` entry, and the per-user ProgId `keypaste.Vault` in the MSI, removed on uninstall. Only an installation shows whether the desktop then hands the file over. On Linux it reaches a file manager only through an AppImage integration tool.
- **macOS look.** macOS gives an app the window buttons and corners of the release whose SDK its executable names, and .NET's prebuilt host names an older one than the library that makes keypaste's windows. [macos-app-sdk.sh](../scripts/macos-app-sdk.sh) writes the library's SDK into `keypaste-app` before it is signed, leaves the least macOS it runs on alone, and refuses a bundle whose two differ or whose SDK is older than macOS 26's.
- **ICU.** The desktop uses the system's ICU. On Linux without libicu it starts with invariant globalization: ISO dates and code point sorting. [verify-no-icu.sh](../scripts/verify-no-icu.sh) holds this.
- **Notifications** (Q.14) are Implemented, and no person has seen one. On Windows only the MSI posts them, through its Start menu shortcut's AppUserModelID `com.keypaste.app`, and the locked notice is always the app's own window. On macOS only an app bundle posts them, permission is asked at the first one that isn't a request's, Focus can hold them, and whether an unsigned bundle can be given permission is untried. On Linux they need a notification server that shows actions.

### Signing and notarization

Both components use `signing.policy: authenticode` on Windows. Microsoft Artifact Signing uses the `keypaste` Public Trust profile of `notinferred-signing`. [Check the Windows installer](help/install-keypaste.md#check-the-windows-installer) gives the exact name to expect on the signature and how to verify it.

- **macOS.** The `signing.macos` policy is `developer-id`. [sign-macos.sh](../scripts/sign-macos.sh) signs the payload, the bundle inside-out and the DMG under the hardened runtime. A tag of `ci.yml`, and every `release.yml` run, refuses without the identity. Only `ci.yml`'s `package-signed` job, and a dispatch with `-f signing_rehearsal=true`, receive the Developer ID certificate; every other run, a branch push, a plain dispatch or a fork's pull request, signs its macOS code ad hoc. `ci.yml` does not notarize, and `release.yml` publishes only what `notarize.yml` notarized. [notarize.yml](../.github/workflows/notarize.yml) submits the ci run's bundle, DMG and code, and the release run's CLI code, collects Apple's verdicts, staples the bundle and DMG, and uploads the notarized packages. The archives' bare Mach-O cannot hold a ticket, so Gatekeeper looks it up online. `release.yml` calls it to submit and wait in one job; outside a release it is dispatched twice, `mode=submit` and then `mode=finish`, which uploads nothing while any verdict is pending and is dispatched again later. [verify-macos-signature.sh](../scripts/verify-macos-signature.sh) checks the result.
- **macOS provisioning profile.** A Developer ID `keypaste.app` embeds [embedded.provisionprofile](../packaging/macos/embedded.provisionprofile), Apple's Developer ID profile for `com.keypaste.app`, and takes the keychain entitlements it authorizes, which Touch ID needs ([TN3137](https://developer.apple.com/documentation/technotes/tn3137-on-mac-keychains)). The profile holds nothing secret: every value in it is readable from the signed app. `sign-macos.sh` refuses a profile for another app or team, or one that has expired, and the bundle's `--selftest` fails when the keychain does not admit it. It also grants time-sensitive notices, which `sign-macos.sh` passes on. The profile made on 2026-11-23 expires on 2044-11-18; renewing it is a commit replacing the file before then, and `security cms -D -i packaging/macos/embedded.provisionprofile` shows its dates; no other build takes these entitlements, since a program that has them without a profile does not start.
- **Windows.** [sign-windows.sh](../scripts/sign-windows.sh) signs the Windows files keypaste compiles and the MSI, and signs nothing while `signing.policy` is `none`. `ci.yml`'s `package-signed` job and `release.yml` sign in to Azure as the app registration `keypaste-signing`, named by the repository's `KEYPASTE_SIGNING_*` variables, whose one federated credential, `keypaste-environment-release`, named repository, kind, then name, admits the GitHub environment `release`. Both signing jobs declare that environment, and its deployment rule admits only `v*` tags and the `main` branch, so a new release tag needs no new credential and no other ref can sign in. The repository sends GitHub's ID-based subject (`use_immutable_subject`), so the credential's subject is `repo:notinferred@128833665/keypaste@1358644975:environment:release`, which a renamed or transferred repository cannot claim; the name-based form `repo:notinferred/keypaste:…` is refused (Azure's AADSTS700213). So keypaste's identity signs only on `main` and `v*` tags, and in `ci.yml` only for a tag's push and `main`'s weekly schedule, since its unsigned `package` job sets `KEYPASTE_SIGNS=false`; on any other ref, such as a branch or a pull request, the files stay unsigned with a notice, and nothing from that run is a release candidate. A `signing_rehearsal` dispatch of `ci.yml` on such a ref signs with a runner-trusted certificate, checks it with [verify-windows-signature.sh](../scripts/verify-windows-signature.sh), shows a changed byte refused, and uploads nothing.
- **Linux.** Nothing signs Linux binaries. Each Linux AppImage, x64 and from 1.1.0 arm64, is not signed; verify it with its published hash and GitHub's build attestation ([SECURITY](../SECURITY.md#verifying-a-release)), as for the Linux CLI archives. The attestation shows which repository, workflow and tag built the bytes; it is not a publisher signature, and a desktop does not check it when the AppImage starts. 1.0.2: the apt and dnf repository's metadata is signed with keypaste's repository key on a local computer, never in CI, and `publish-linux-repo.yml` uploads it after verifying each signature with the committed public key ([Linux repository](#linux-repository)).

## Checks only a tag reaches

A dispatch rehearses the build without publishing. These paths need a tag, so they need separate evidence.

| Gated path | Other coverage |
|---|---|
| Green gates: the tag's own `ci.yml` run passed, with its real-tools, desktop and `package-signed` jobs | [require-green-gates.sh](../scripts/require-green-gates.sh), exercised by [verify-green-gates.sh](../scripts/verify-green-gates.sh) |
| A whole-line `## <version>` CHANGELOG heading | [require-changelog-section.sh](../scripts/require-changelog-section.sh) |
| Tag matches the source version | [require-tag-matches-source.sh](../scripts/require-tag-matches-source.sh) |
| Public Suffix List at most 60 days old | [require-public-suffix-fresh.sh](../scripts/require-public-suffix-fresh.sh) `--selftest` |
| Only declared assets, counts and hashes become public | [require-release-assets.sh](../scripts/require-release-assets.sh) |
| R2 credentials reach the intended bucket | `publish-release.sh --check` on credentialed dispatches |
| Desktop prerelease suffix reaches binary, archive and installer | None; needs a candidate tag |
| Upload reaches the intended destination | Fake-AWS fixtures test refusal only |
| The GitHub copy matches dl.keypaste.com | `publish-github-release.sh --selftest` against a simulated GitHub, and a candidate's rehearsal. Only a finished version writes to GitHub |
| Source tarball and `SHA256SUMS` agree | None outside publication |
| The tag's `ci.yml` run is found and its artifacts downloaded | `require-green-gates.sh --run-id`, exercised by `verify-green-gates.sh` |
| `notarize.yml`'s DMG and CLI archive are held to the tag's | [require-notarized-macos.sh](../scripts/require-notarized-macos.sh) `--selftest`; Gatekeeper's verdict only on a tag |
| keypaste's Authenticode identity signs, and Azure admits the tag | None; `ci.yml`'s weekly run on `main` signs with it, and a tag needs its own credential |
| Every published asset and manifest is attested | [verify-provenance.sh](../scripts/verify-provenance.sh) `--selftest` |
| The staged release installs through Homebrew, Scoop, apt and dnf | The writers' and checks' `--selftest`s, `publish-package-managers.sh`'s running `brew style` and `brew audit --strict` on the cask and formula where Homebrew is installed; ci's `install-acts` installs each run's own `.deb` and `.rpm` through apt and dnf |

[verify-release-preflight.sh](../scripts/verify-release-preflight.sh) exercises the changelog, version and asset checks with negative controls. These selftests run in ci's `scripts + workflows` job, so the tag's own run proves them at the release's commit; `release.yml`'s guard reruns only the provenance, green-gate and release destination checks, since the runners that decide there use their own jq, gh and aws. Move testable tag-only decisions into scripts; credential access and tag inputs still need operational evidence.

## Installation verification

An installation is verified from the published bytes, checked against their hashes and provenance, on each claimed OS and CPU. [Published releases](#published-releases) records the results.

| Workflow | Installs | Establishes |
|---|---|---|
| [install.yml](../.github/workflows/install.yml), weekly or dispatched | The [install.md](install.md) blocks on fresh runners for each published CLI/MCP target, including Alpine 3.23 in a container on native x64 when that version includes the musl archive | The version and the bridge, then a new vault and a value injected into a child. Its `version` input can exercise an unadvertised candidate in `published[]`. Not later setup or use, and not the desktop |
| `install.yml` dispatched with `routes` | Only the platforms published for that version. Homebrew's cask and formula on Apple Silicon and Intel Macs, Scoop's two entries on Windows x64 and Arm, and apt and dnf on Linux x64 and arm64. The Linux checks use clean Ubuntu 24.04, Debian 13 and Fedora 43 containers and pin the key to `packaging/linux/keypaste.asc` | The same checks as [Installing before publication](#installing-before-publication), on what the public routes serve; the job summary is the record. A failure means withdrawing the version |
| [install-desktop.yml](../.github/workflows/install-desktop.yml), dispatched with a tag and its ci run; ci's `install-acts` also runs it, advisory, on each run's own Linux package | The MSI, AppImage or DMG on a fresh runner, after [verify-desktop-candidate.sh](../scripts/verify-desktop-candidate.sh) checks hash and attestation; the `.deb` in clean Ubuntu 24.04 and Debian 13 containers and the `.rpm` in a clean Fedora 43 one, on an x64 and an arm64 runner, each through the one repository metadata signed with a throwaway key and served as `https://dl.keypaste.com` inside the container | [exercise-desktop-install.sh](../scripts/exercise-desktop-install.sh) and [exercise-desktop-acts.sh](../scripts/exercise-desktop-acts.sh) drive the installed app, with screenshots in the `acts-<rid>` artifact. [exercise-linux-packages.sh](../scripts/exercise-linux-packages.sh) first shows apt (gpgv on Ubuntu, sqv on Debian) or dnf5 (`repo_gpgcheck=1`, reading the metadata's `xml:base`) refuse the metadata once changed after signing, then installs each package through the signed repository with its system's dependencies, checks the version, `--selftest` with native Argon2, the desktop entry and that `keypaste update` names apt or dnf, then removes it and finds none of its files left. These checks use staged packages and a throwaway key |
| [upgrade-desktop.yml](../.github/workflows/upgrade-desktop.yml), dispatched with a published CLI/MCP version | Three unpublished candidates at distinct versions from one commit | [exercise-desktop-upgrade.sh](../scripts/exercise-desktop-upgrade.sh) runs install, upgrade, an interrupted install, a refused downgrade and uninstall, hashing user data at every step (4.7d, 4.7e2), then on Linux the AppImage's removal of itself |

A tag install selects the platforms shipped with that version. It needs the original, unexpired candidate artifacts and their build attestations. An upgrade builds new candidates for each platform with a matching published CLI. Before tagging, rehearse both workflows on the same commit. The install rehearsal takes packages from a successful CI run. The upgrade rehearsal builds its own CLI and signs the macOS test bundles with Developer ID. Neither rehearsal verifies attestations or counts as release evidence.

No workflow observes native rendering, a browser download's SmartScreen or Gatekeeper prompt, or a person's use. The [manual desktop checklist](desktop-checklist.md) lists them; no release waits on it.
