# Contributing to keypaste

[SECURITY](SECURITY.md#security-laws) holds the security laws. No proposal overrides them. The [code map](docs/ARCHITECTURE.md) shows where each concern lives.

## Rules for a change

- Keep a change focused and include its documentation. Document a feature only one front end has.
- Put shared feature logic in `Keypaste.Core`. The CLI and the desktop use it.
- Changes on the secret path require tests: encryption, injection, the agent bridge and secret display.
- Use KDBX4 through the vendored library, and implement no cryptography. Only files under `src/Keypaste.Core/Internal/` may reference KeePassLib types outside `third_party/KeePassLib`.
- Every KDBX file keypaste writes must open in real KeePassXC. CI checks both directions.
- A new dependency needs a pinned version, regenerated lock files and its one-line reason beside it in `Directory.Packages.props`.
- A change's check is a test in the test project that owns its surface. A script is only for what a test cannot do ([Scripts](#scripts)).
- Consult [RELEASE](docs/RELEASE.md) before changing a published installation claim.
- A comment that cites an ID from a document outside this repository gets that ID replaced with its one-line reason when its file is next changed, since a reader of this repository cannot open the document.

## How a change is verified

Seventeen rules, each short enough to check a change against; the sections below hold the detail. Version 1, 2026-12-08: first written. Version 2, 2026-12-08: rule 17 adds how a change to CI is made, and rules 10, 11 and 13 point to it and to the install gate. Version 3, 2026-12-22: rules 4, 8 and 10 make every pull request into `main` wait for its own `ci ok`, so a failure on another system shows before the merge.

Code

1. **Portability.** keypaste supports Windows, macOS and Linux on each CPU and system [release-targets.json](release-targets.json) lists for the CLI and the app. Text is English with resources and pseudo-locales, and any culture may run it. Code assumes no OS, path separator, line ending, installed library, text length or culture, and a shell script runs on the bash 3.2 macOS ships (`ScriptRulesTests`).
2. **Testability.** Time reaches code through a `TimeProvider` a test replaces; network calls go through a seam a test fakes; files live in a directory the test owns.

Tests

3. **Determinism.** No real clock, no network, no shared state, no order dependence: a test waits for a condition with a deadline, never for a fixed time, and passes alone and in any order.
4. **Placement.** A check runs in the earliest tier that can run it ([Verification](#verification)): pre-push on this machine (about 30 seconds to 5 minutes), a pull request into `main` or a release branch's push on every runner (17 minutes at p50, 33 at p95), the weekly schedule for depth, and the tag for the release.
5. **Flake policy.** A flaky test is fixed or quarantined that day with a `flaky` issue naming an owner and a fix-by date, and is never retried until green and left ([Testing](#testing)). A test on the secret, injection, sync or bridge path is fixed, never quarantined.

Local setup

6. **The one command.** `bash scripts/verify.sh <profile>` runs every check, `prepush` before a push to a release branch or a branch bound for one, and each CI job calls a profile by name.
7. **Pinned versions.** The SDK in `global.json` with no roll-forward; packages in `Directory.Packages.props` and restored from lock files; actions by commit; container images and the lint image by digest. Dependabot proposes updates monthly, and a rule test refuses one tag pinned to two digests.

CI

8. **What blocks.** A pull request into `main` waits for its `ci ok`, and a release is blocked until its tag's own `ci ok` passes. `ci ok` requires every job to pass or be skipped by design. A new job starts advisory and blocks once it has gone green in 10 runs in a row, as `install-acts` does; a blocking job that flakes goes back to advisory until it is fixed.
9. **Failure classes.** `ci-verdict.sh` labels each failed job: cancelled or infra (rerun), timed out, unconfirmed on a first attempt (rerun once), regression (fix the change), inherited (fails on the commit before too: revert or fix apart), and a job that passed on rerun is warned of as a flake ([CI](#ci)).
10. **Merge rule.** A pull request merges into `main` once its `ci ok` passes on its final commit, whether it comes from a task branch or a release branch. A task branch merges into its release branch once `verify.sh prepush` passes on its commit. Either one also waits for the run rule 17 asks for when it changes CI. A release branch that breaks is fixed by reverting the change first, and the fix follows in a new pull request.

Release

11. **Release gate.** A tag's own ci run, on the exact tagged commit, runs every job on every runner, the tools jobs and full `Stress` counts included; `release.yml` publishes nothing until it is green. The desktop packages that run built are the ones published. One known exception: the CLI archives are built once more in `release.yml`, which runs the binary's gates on those exact bytes but not the full suites, since ci's native build runs on Linux alone; both builds come from the same commit and lock files ([RELEASE](docs/RELEASE.md#cutting-a-release)). Before anything uploads, `release.yml`'s `preinstall` installs the exact files publication uploads through Homebrew, Scoop, apt and dnf, and publishes nothing unless every route passes.
12. **Branching.** Work for a release lands on `release/<version>`, cut from `main`, and the branch merges into `main` when the release ships. Published paths never change, so a fix to a published release is a new version.
13. **Rollback.** A bad release is withdrawn from the pointer and replaced by a later version, as [Last known good and recovery](docs/RELEASE.md#last-known-good-and-recovery) describes; the procedure was rehearsed on the test bucket on 2026-12-04. A release that fails to install through a public route after publication is withdrawn and its fix ships as the next patch version.

Upkeep

14. **Ownership.** A gate is advertised, withdrawn or overridden only in a reviewed commit that says why. The author of a change that breaks a release branch reverts it.
15. **Security.** Every job holds the least permission it needs; signing secrets reach only the signed packaging and release jobs; a fork's pull request waits for approval and gets no secret; third-party actions are pinned by commit.
16. **Change process.** These rules change by a pull request that raises the version above and says what changed in one line.
17. **Changing CI.** A change to CI goes through a pull request that states its area, tier and class and why, and gets one run of the workflow that exercises it: a full run on its final commit before merge, or, for a change only `release.yml` runs, the next release candidate after merge; related changes share one pull request, so the run is paid once ([Changing CI](#changing-ci)).

## Setup

Clone with the submodules. KeePassLib with Twofish, `Keypaste.Infrastructure` and the extension are each pinned to a commit ([projects](docs/ARCHITECTURE.md#projects)).

```sh
git clone --recurse-submodules https://github.com/notinferred/keypaste
```

In a clone made without them, and after a pull that moves a pin, run `git submodule update --init`. A change to a submodule is made and merged in its own repository, then its new commit is pinned here.

Keep `extension` pinned to its `main` so the tests exercise the extension that will ship with keypaste. Moving the pin leaves the version Settings expects alone. Raise that version only once all three stores offer the update.

You need:

- the .NET SDK that `global.json` pins, in `~/.dotnet`
- Git and jq
- a running Docker, for the pinned actionlint image
- GNU timeout: built into Git Bash and Linux, `gtimeout` from coreutils on macOS

## Testing

Each test class carries one `[Trait("Level", …)]`, chosen by the most it touches, because `verify.sh` chooses tests by label rather than by name:

| Level | The class |
|---|---|
| `Unit` | stays in memory |
| `Integration` | uses real disk, vault files, pipes or sockets, within the test process |
| `Process` | starts a real process |
| `UI` | drives the headless app |
| `Rules` | reads source, workflow or script text, not behaviour |

A class gets a `[Trait("Needs", …)]` only where a script must treat it differently:

| Needs | Effect |
|---|---|
| `Alone` | In Core.Tests and Desktop.Tests only, runs in a process of its own: `SaveTimingTests` for holding the process's one save gate, and `ProjectTableSpeedTests`, with nothing beside it, since other tests' memory slows what it times |
| `CultureFree` | Reads no culture, so the culture runs skip it |
| `LinuxOnly` | Only Linux's desktop jobs run it ([CI](#ci)) |
| `Stress` | Scales its repetitions with `KEYPASTE_TEST_SCALE`; the scaled runs select it |

`TestLabelRulesTests` fails a test class with no `Level`, with a value outside these tables, or that calls `TestScale.Of` without `Needs=Stress`.

- Assert on behaviour, and name the test after it.
- No fixed sleeps: poll with `Eventually.Holds` until the condition holds, within a timeout. A check that nothing happened first waits for a positive marker.
- Inject time with `FakeTimeProvider` or `ManualClock`.
- Skip with `Assert.SkipWhen`, never `return`, which reports a pass. A test on a mandatory path whose tool may be missing gets a `…=required` switch that CI sets, as `KEYPASTE_KEEPASSXC` does.
- No test-only branches in `src/`.
- Prefer real objects or fakes to mocks.
- A test for a fixed bug cites the bug's ID in a comment.
- A failure says what was expected, what happened, and enough context to find the cause without a rerun.

A change that touches a test file brings that file up to these rules in the same change. Nothing is rewritten in bulk.

A change lands once the checks its merge rule asks for pass ([How a change is verified](#how-a-change-is-verified), rule 10). A flaky test is a defect: when one fails a run, it is fixed or quarantined that day, and never rerun until green and left. Quarantine skips it with `[Fact(Skip = "Quarantined: #<issue>")]` and a GitHub issue labelled `flaky` that names an owner and a date for the fix; the fix removes the skip. A test on the secret, injection, sync or bridge path is fixed rather than quarantined.

### Scripts

A check is a C# test first. A script is for what only a script can do: check the shipped binary, package, sign, release or run CI's plumbing.

- It lives in `scripts/`, and its first comment says in one sentence what it does.
- Something calls it: a workflow, `verify.sh`, another script, a project or a document. A one-off stays out of the repository.
- A script that guards the release path has a `--selftest` that drives its refusals with fixtures.
- `verify.sh` shellchecks every script and runs every `--selftest` it finds, so neither needs listing.

`ScriptRulesTests` fails a script that nothing but the plan table and itself names, and one with no purpose line.

## Verification

Work in short bursts that leave nothing running. Long suites run in CI.

| Command | When | Does |
|---|---|---|
| `bash scripts/verify.sh prepush` | Before each push to a release branch or a branch bound for one | Checks only what the branch changes since the commit [the plan](#the-plan) compares a local branch with, working tree included: `bash -n` on changed scripts, with shellcheck and actionlint where installed or Docker runs, and their selftests; `verify-release-matrix.sh` when `release-targets.json` changed; `dotnet format` of the changed C# files; a build of each solution [the plan](#the-plan) says it affects; `third-party-notices.sh check` for the CLI and the app when `Directory.Packages.props`, a lock file, a project or `global.json` changed and both solutions built; the test classes the changed files declare or name (`FooTests` for `Foo.cs`); and the `Unit` and `Rules` tests of each test project compiled against a changed project. It checks the branch's final state only, since an earlier commit never lands on its own ([Commits](#commits)). A tree that passed once, by its hash, is not checked again, so a rebase onto the same code or a reworded message runs nothing. It prints what it skipped and why |
| `bash scripts/verify.sh test <class or tests/project>...` | For the classes a change touches | Builds their projects and the programs their tests start, runs them, and stops the build servers |
| `bash scripts/verify.sh compat` | With `keepassxc-cli` on `PATH`, or `KPXC_CLI` pointing at it | The shipped `keypaste` builds the fixture, then keypaste and KeePassXC each change a vault the other must read back |
| `bash scripts/verify.sh plan` | To see which CI jobs a branch's change runs | Prints the areas the change affects against the commit [the plan](#the-plan) compares it with |
| `bash scripts/verify.sh <profile>` | The runners' command; each CI job calls one profile by name | Runs that profile |

On Windows, `./scripts/verify.ps1` takes the same arguments and selects Git Bash. The one gate a change touches may run locally too. `compile` still builds both solutions and checks every file's format, with no test.

The checks run in four tiers, each catching what the one before it leaves out:

| Tier | Where | Runs |
|---|---|---|
| Pre-push | This machine, `verify.sh prepush`, about a minute when warm for a one-line change to Core, and about 15 seconds for documents alone, which build only `ScriptRulesTests` | What the change touches: its scripts and their selftests, workflows, format, the affected solutions' build and its own test classes, plus the `Unit` and `Rules` tests of the test projects compiled against what it changed, none for documents alone. No whole suite |
| Per change | ci, a pull request into `main` or a push to a release branch | Every job [the plan](#the-plan) says the change can affect, on every runner, with each `Stress` class's repetitions at a quarter (`KEYPASTE_TEST_SCALE=0.25`) |
| Weekly | ci, the schedule | Everything, plus `cultures-full` (Core's whole suite under each culture, the `CultureFree` classes included), `scaled-tests` (the `Stress` classes at four times their counts, on all three systems), `branded-browsers` and `tools`. The first three are advisory |
| Tag | ci, a version tag | Every job but the weekly-only ones, the `tools` jobs included, with `Stress` classes at their full counts: the release's evidence |

With no argument, `verify.sh` runs every profile but `desktop-app` and `desktop-screens`, which `desktop` runs together, `compat`, `tools`, `aot`, `extension`, `extension-browsers`, `compile`, `prepush`, `cultures-full`, `scaled` and `plan`. The workflows call `plan`, `format`, `backend`, `integration`, `desktop`, `desktop-app`, `desktop-screens`, `desktop-gates`, `aot`, `extension-browsers`, `scripts`, `workflows`, `cultures-full`, `scaled` and `tools`. `desktop` includes the consistency tests, `desktop-gates` drives the app, the CLI and an agent as processes, runs the gates that need the app to answer agents (approval and policy) with `tests/Keypaste.AppDriver` holding the vault as the app does, and, on Linux and macOS runners or with `KEYPASTE_CLIPBOARD_MARKERS=1`, reads the clipboard's markers (on macOS, your own pasteboard), and `format` runs `dotnet format` once over every project. `aot` publishes the CLI with NativeAOT and runs the shipped binary's gates, the app's among them with the app driver it builds, in ci's `aot` job and in `release.yml`'s build job; on Linux, where the binary builds on Ubuntu 22.04 for its glibc floor and that release packages KeePassXC 2.6, below [SECURITY](SECURITY.md#security-laws) law 14's 2.7, `aot --prepare-only` builds and `aot --test-only` runs KeePassXC's gates on the same binary on Ubuntu 24.04, in ci's `aot-keepassxc` job and `release.yml`'s `keepassxc` job. The musl CLI runs both halves in Alpine containers through `scripts/musl-cli.sh`, in ci's `aot-musl` job and `release.yml`'s build job, without the app's gates. On Linux, `extension` builds, lints and tests the browser extension, then loads both builds, pairs and fills with them. CI runs the Playwright tests separately in two parts for Chromium and three for Firefox. `extension-browsers` runs the rest, including the checks of the packaged pages and shortcut. `bash scripts/verify.sh --help` owns the profile list and its prerequisites. `scripts/package-desktop.sh <rid>` publishes and packages the desktop app for this machine's RID as ci's package jobs do, unsigned when run without a phase. Other operating systems and public installation have their own gates.

### Lock files

Restore with `dotnet restore --locked-mode`. Don't pass `-r`: the lock files record every runtime identifier, so pick a RID only when publishing.

A dependency or `RuntimeIdentifiers` change regenerates the lock files with `dotnet restore --force-evaluate` over `keypaste.slnx`, `keypaste.app.slnx` and the consistency project.

An Avalonia update can also change how the whole app looks on macOS, since a library built with a newer SDK gives keypaste that SDK's look: compare pictures of the app before and after, then take it.

## Pushing a branch

A task branch bound for `main` needs only the test classes it touches run on this machine, with `bash scripts/verify.sh test <class>...`, since its pull request's `ci` run checks the rest. Open the pull request when the work is complete: opening it, and each push to it after that, starts a run.

On a branch bound for a release branch, or on a release branch, commit and run `bash scripts/verify.sh prepush`, which records the commit it passed at. `bash scripts/dev.sh` names prepush when it has not passed at the commit it pushes, and never runs it. It pushes a release branch and follows the `ci` run the push starts, which runs every job [the plan](#the-plan) says the whole release can affect, on every runner ([Every run](#ci)); on a task branch, whose push starts no run, it refuses at once. It prints each job as it finishes and stops at the first failure with that job's log and [ci-verdict.sh](scripts/ci-verdict.sh)'s label for it: the command that reruns it, or the one that reproduces it. `--wait` waits for every job instead. It opens no pull request. It follows only a run created after its own push, and refuses when origin already holds the commit or the branch is not a release branch, since ci runs on no other branch's push. GitHub can deliver a push event minutes late, so `dev.sh` waits up to 30 minutes for the run to appear and says so while it waits; it follows the run for up to 90 minutes, and stops after 5 failed `gh` calls in a row with the error. A wait that runs out exits 2 with the run's address.

A change for a release lands first on its release branch, `release/<version>`, once `verify.sh prepush` passes; that branch's push run then tests what the whole release affects on every runner. The release branch merges into `main` by squash through a pull request once that run is green, as one commit whose changes each keep their own commit on the release branch, and `main`'s push runs nothing. The release tag's own run is the one check that blocks a release: a failure there is the next work, fixed on the release branch and tagged again as a new candidate.

Iterate a runner-only probe on a branch with `gh workflow run <workflow> --ref <branch>`, with no local run or commit on `main` per attempt, and integrate once it passes. A new workflow needs its file on `main` once before it can be dispatched; later attempts run the branch's copy.

Four dispatches run what a push does not:

- `gh workflow run ci.yml --ref <branch>` checks a task branch that has no pull request into `main`: it runs each job [the plan](#the-plan) says the branch's change can affect, on every runner the job has ([Spending](#spending) says when).
- `gh workflow run ci.yml --ref <branch> -f tag_tier=true` runs every job a version tag's run does, as a pull request that changes CI needs ([Changing CI](#changing-ci)).
- `gh workflow run ci.yml --ref <branch> -f branded_browsers=true` also fills logins in each runner's own browsers, as the weekly run does.
- `gh workflow run install-desktop.yml --ref <branch> -f ci_run_id=<run> -f rehearsal=true -f dev=true [-f runner=ubuntu-24.04]` installs an existing successful ci run's packages, built at any commit, and performs the install exercise and the desktop acts with the branch's scripts, with no new package build; never evidence.

## CI

| Workflow | Runs on |
|---|---|
| `ci.yml` | A push to a `release/**` branch and every version tag, a pull request into `main`, dispatch and a weekly schedule; a version tag's run is the release's evidence and packages its desktop candidates |
| `update-feed.yml` | Dispatch on `main` only: writes `latest.json`, the release installed copies offer ([RELEASE](docs/RELEASE.md#update-feed)) |
| `install-desktop.yml` | Called by ci's `install-acts` on the run's own Linux package; dispatched with a tag and its ci run for a release, or with `rehearsal` and `dev` on any ci run's packages |

The workflow files own the exact triggers.

- **Every run** runs each job whose area [the plan](#the-plan) says the change can affect, on every runner the job has: the backend's tests, integration and compatibility on Linux, Windows and macOS; the AOT publish, and what KeePassXC 2.7 reads of its binary; the desktop's tests and gates on all three; the extension; and the packages for every target. A task branch's push runs nothing. A release branch's push plans against its merge-base with `main` and runs everything the whole release affects, on every runner; a failure there holds the release branch's merge into `main`. A push of documents alone runs only `checks` and the rules job; `main`'s push runs nothing; a task branch's pull request into `main` and a dispatch on a task branch plan that branch's change, on every runner; a tag, a fork's or Dependabot's pull request, the schedule, a dispatch on `main` or a release branch, and a tag-tier or signing dispatch plan everything. ci's `tools` jobs run on a version tag, the weekly schedule and a dispatch with `-f tools=true` or `-f only_tools=true`, the last running nothing else. A release counts only its tag's own run ([RELEASE](docs/RELEASE.md#cutting-a-release)).
- **Pull requests.** A pull request into `main` is tested by its `pull_request` run, on the merge with `main`: a task branch's runs what its change affects, a fork's or Dependabot's everything. A pull request into any other branch starts no ci run. A Dependabot branch's push starts no ci run, so its pull request's run is its only one; when `dependency-notices.yml` commits regenerated lock files to a `dependabot/nuget/**` branch, which starts no workflow, close and reopen the pull request, so its run tests that commit; a dispatched run does not count toward the merge. Do the same after changing a pull request's base to `main`, which starts no run either. A release branch's pull request into `main` tests nothing again, since the branch's push run already tested the same commit: its `pull_request` run skips every job but `ci ok`, which waits for that push run and reports its `ci ok`, so the two `ci ok` checks on the commit always agree. It waits up to 30 minutes for a push run to appear, then fails: rerun its failed jobs if the run has appeared since, or push a new commit. After rerunning a failed push run, rerun the pull request's `ci ok` too.
- **install-acts** installs the run's own Linux package on a fresh runner and performs the install exercise and the desktop acts, through `install-desktop.yml`, when the package jobs run, which is when packaging is planned; a tag's run skips it, since a tag's packages are installed by `install-desktop.yml`'s own dispatch. It is advisory until it has gone green in 10 runs in a row, counting release branches' push runs and `main`'s schedule runs: a failure in its install and acts is a warning that fails neither `ci ok` nor the run, and `ci ok`'s summary says how many green runs in a row it has on `main` ("install-acts: 6 of 10 green in a row"). A cancel, or a failure of the call itself, such as wrong inputs or permissions, still fails `ci ok`. The one switch is the plan job's `install_acts_blocks` output in `ci.yml`; set it to `'true'` to make install-acts block like every other job.
- **macos-card** starts the run's own `osx-arm64` bundle on macOS 26 and holds its unlock card to being a panel ([check-macos-card.sh](scripts/check-macos-card.sh)), whenever the package jobs run. The other macOS jobs run on macOS 15, whose AppKit doesn't put the class of its own on the app's windows that once kept the card from becoming one. It is advisory until it has gone green in 10 runs in a row, counted as `install-acts`' are and shown in `ci ok`'s summary; the plan job's `macos_card_blocks` output is its switch. A tag's run has it too, and its failure there is only a warning, so read its result before releasing.
- **Advisory jobs.** `install-acts` and `macos-card` while they are advisory; `branded-browsers`, which the schedule runs, or a dispatch with `-f branded_browsers=true`, to fill logins in each runner's own Chrome, Edge and Firefox and a pinned Brave and LibreWolf (`verify-browser-fill.sh --branded`), since those browsers change with the runner's image, not with a commit; and the schedule's `cultures-full` and `scaled-tests`, the depth each change's run trades for time. On `main`'s schedule runs, the `advisory-report` job, the only one that may write issues, keeps one open issue per advisory job, titled `ci advisory: <job>` and labelled `ci-advisory`: it opens it or comments with the run's link when the job fails, and closes it when the job passes again ([ci-advisory.sh](scripts/ci-advisory.sh)). A branch's advisory failure shows only in its run.
- **Time to a verdict.** Measured from 2026-11-16 to 12-02: Linux backend alone took 10.6 minutes at p50 and 17.1 at p95, and a full run 17 at p50 and 33 at p95, bounded by the desktop and macOS jobs and macOS's queue. A release branch's push takes about the full run's when the release plans the desktop or packaging, as any change under `src/` does. A push of documents alone takes 1 to 2 minutes.
- **Caches.** `.github/actions/setup` installs the SDK and keeps the caches, named by what they hold and never by job, so the jobs on one runner OS share them. A cache entry is written once and never updated, so only a job that fills an entry completely saves it, and the others only restore it.
  - **NuGet:** one entry per OS over every lock file's hash, with no fallback key. One job a run saves it, since a second packs every package only to find the entry taken: the format job on Linux, and the Windows test and macOS jobs, or the desktop and desktop-macos jobs where the plan runs no backend. The others restore it and download anything it lacks. A writer that fails saves nothing, so the next run downloads the packages again.
  - **Native libraries:** `artifacts/native/<rid>`, keyed by the OS, the runner image, the RID and the hash of `scripts/build-libsodium.sh`, `scripts/build-argon2.sh` (which hold the pinned versions) and `scripts/lib/native-stamp.sh`. It is saved only by jobs that build every library their runner carries and run no third-party code that could change them first: the test, macOS, aot, desktop and desktop-macos jobs. The extension job, which runs npm packages and downloaded browsers, only restores it. A build is skipped only while its stamp names the pinned source, the build script and each built file's SHA-256. Otherwise the scripts build from verified source, as they do locally.
  - **Pinned downloads:** `scripts/fetch-pinned-asset.sh`'s files, kept per set and checked against their pins on every use. The sets are `keepassxc`, `browsers`, `branded-browsers`, `ai-tools` and `packaging`.
  - **Playwright:** the extension jobs keep each Playwright browser and apt's `.deb` files by OS, browser and extension lock file.
  - **Fresh:** `release.yml` caches nothing, and ci's package jobs keep only their pinned downloads. Both restore NuGet fresh and build the native libraries from source.
- **Order.** Every job needs only `plan`, or nothing, so all of them start together and a failure in one never hides another's verdict, except those that take another job's output: the package jobs take `targets`' list, and `aot-keepassxc` takes `aot`'s binary. Each builds once per runner and runs everything that build serves, as the desktop job does, except that on Linux and Windows the tests that draw the screens have a job of their own, `desktop-screens`, since one runner would take about 90 minutes for both.
- **Packaging.** `package` and `package-signed` run the same steps. `package-signed` holds `id-token` and `attestations: write`, to sign in to Azure and attest a tag's packages, and runs only for a `v*` tag's push and for the weekly schedule on `main`, which proves signing still works between releases: the plan job's `signed_packages`, the one condition for it. `package` holds `contents: read` alone and packages unsigned for every other run, a push or a dispatch on `main` included, with `KEYPASTE_SIGNS=false` so `sign-windows.sh` signs nothing there; it is given no signing secret, so its macOS code is signed ad hoc, except on a dispatch with `-f signing_rehearsal=true`, where a person asked for the Windows rehearsal and the macOS Developer ID. `linux-repository` and `linux-repository-signed`, named `package (linux repository)` and `package-signed (linux repository)` so a tag's run requires the signed one as it does every `package-signed` job, split the same way: after every Linux target's package job, they write the one apt and dnf metadata archive naming every CPU's `.deb` and `.rpm`, and the signed one attests it.
- **Timings.** Every `verify.sh` run ends with a table of each step's seconds and result, which a CI step also writes to its job summary with the 15 slowest tests and the slowest classes. The test reports behind them are TRX files in `artifacts/test-results/<profile>/`, kept for 7 days as an artifact of the test, macOS, desktop, desktop-screens and desktop-macos jobs; locally, `bash scripts/slowest-tests.sh artifacts/test-results/<profile>` lists them.
- **Container images** are named by digest with their tag beside it, in workflows, scripts and Dockerfiles, as `WorkflowRulesTests` requires. Dependabot refreshes only `scripts/container/Dockerfile`; to refresh an image elsewhere, or match one Dependabot moved, take the index digest from `docker buildx imagetools inspect <name>:<tag>` and write it everywhere that tag is pinned, since the test refuses one tag pinned to two digests.
- **Cancellation.** Runs on `main` and tags are never cancelled, and each commit and event there has its own concurrency group. On any other branch a newer run cancels the one before it.
- **The merge check.** `ci ok` aggregates every job and fails unless each succeeded or was skipped, so a job no runner acquired fails it; an advisory job runs with `continue-on-error`, so its failure reads as success there and is labelled a warning, but any job cancelled in the run, advisory or not, fails it. It runs on a cancelled run too and fails it, since a skipped check would read as a pass for a commit nothing finished checking. When it fails, [ci-verdict.sh](scripts/ci-verdict.sh) labels each failed job, and the labels never change the verdict: cancelled, when a newer push or a person stopped it, with the rerun command; timed out, when its time limit ended it (a hang in a test, or a slow runner), with both commands; infra, when it ran no step, stopped with no failed step, or failed in a step that sets up, installs, downloads or uploads while the change touched nothing such a step reads ([the plan](#the-plan)'s `setup`), with the rerun command; otherwise regression, with the failed step's command to reproduce it, `bash scripts/verify.sh <profile>` for most. `main`'s ruleset does not enforce it, so whoever merges checks that it passed on the pull request's final commit; a skipped or missing `ci ok` is not a pass.
- **Fork pull requests** wait for approval before their workflows run.
- **Linux-only checks.** A desktop test marked `Needs=LinuxOnly`, such as `StateChecks`, runs in Linux's desktop jobs alone, `StateChecks` in `desktop-screens`, since it draws headless and sees the same frames on every system.
- **Desktop exercises** drive the app's controls by automation ID, a control's `x:Name` or a generated row's AutomationId, through `scripts/lib/desktop-drive.sh`.

### The plan

`bash scripts/verify.sh plan` decides which areas a change can affect, and each job in ci runs only for its own; ci's `checks` runs on every run that plans. [plan-areas.txt](scripts/plan-areas.txt) maps paths to areas: the first line that matches a path decides it, and a path no line names plans everything. What a run compares with:

- **A branch outside ci, planned locally:** the merge-base with `origin/main`, or with the `origin/release/*` branch it came from, the one whose merge-base fewer of its commits follow, so a branch into a release counts only its own change; `origin/main` wins a tie. Its `every_runner` output is false, so the backend's jobs run on Linux alone; every ci event sets it true.
- **A task branch's pull request into `main`, or a dispatch on a task branch:** the merge-base with `origin/main` for the pull request, and the same one as a local plan for the dispatch, on every runner. It packages only when what the package jobs read beyond the desktop changed, so a desktop change runs the desktop's jobs without packaging every target and installing the package; the release branch's push and the tag package it.
- **A release branch's push:** the merge-base with `origin/main` too, on every runner, so each run tests the whole release; a path no line names still plans everything, and a desktop change packages too, since the package jobs build the desktop. Tags, the weekly schedule and dispatches on `main` or a release branch plan everything, so a dependency the table misses shows within a week and before any release.
- **A tag, a fork's or Dependabot's pull request, the schedule, a dispatch on `main` or a release branch, and a dispatch with `-f tag_tier=true` or `-f signing_rehearsal=true`:** everything. A release counts its tag's run only when it skipped none but the jobs a tag's run skips by design ([require-green-gates.sh](scripts/require-green-gates.sh) names them).

An area covers what its jobs build and read: the backend plans every file its solution and gates build and every repository file its tests read, all of `src/` among them; the desktop and the extension plan what their solutions and gate scripts build. A new extension pin plans both the extension and the backend, since Core reads the manifests and the shared refusal cases. `WorkflowRulesTests` checks how the workflows run the scripts, such as each one's executable bit; the backend jobs run it with Core's tests, and ci's `rules` job runs it alone for any change beyond documents that plans no backend. A `docs` line is for a file nothing reads but `checks`. `scripts/verify-demo.sh` checks the terminal transcripts in `docs/demo.md` and `docs/keepass-and-agents.md` against the built binaries, so those pages plan the backend, which the plan's selftest holds. Never add `docs/*` to the table: a new documentation page plans everything until it is listed. `WorkflowRulesTests` holds each area's built and read files to lines that name it.

### Changing CI

A change to CI, the workflows, the actions they use or what a job runs, is a change like any other: it goes through a pull request, which states the area, tier and class it affects and why. The first field is named area, not layer, since layer is reserved for code, tests, local setup and CI. Related CI changes go in one pull request, so the run is paid once. That pull request gets one run of the workflow that exercises the change: on its final commit before merge, or, for a change only release scripts run, the next release candidate's run. A CI change fails in ways no local check shows, so its pull request names what it can break and is proven on the runners before it lands.

| Field | What it says | Values |
|---|---|---|
| Area | What the change can affect, as [the plan](#the-plan) names it | The areas of [plan-areas.txt](scripts/plan-areas.txt): `backend`, `desktop`, `extension`, `packaging`, `scripts`, `tools`, `workflows` and `docs` |
| Tier | Which tiers' runs the change alters ([Verification](#verification)) | Pre-push, per change, weekly, tag |
| Class | Why the change is made | Product regression: a defect in what keypaste ships. Flake: a check that passes and fails on the same inputs. Platform: a runner, image, network or service outside the repository. Release gate: what decides whether a version publishes |

A layer is something else: code, tests, local setup or CI, the four groups of [How a change is verified](#how-a-change-is-verified).

The full run is a tag-tier `ci` run on the pull request's branch, started once its final commit is pushed: `gh workflow run ci.yml --ref <branch> -f tag_tier=true`. It runs every job a version tag's run does, on every runner, the tools jobs included, with each `Stress` class at its full count. Its packages are unsigned, since keypaste's identity signs only on `main` and tags, install-acts runs as on any dispatch, and it is never release evidence. `release.yml` stages, installs and publishes only for a tag, and a `ci` run never runs its jobs or scripts, so a change only `release.yml` runs merges without a full run and is proven by the next release candidate, which publishes nothing if the change is wrong ([Cutting a release](docs/RELEASE.md#cutting-a-release)).

### Spending

CI spends nothing that cannot change a verdict.

- A push to a release branch, or to a branch bound for one, carries only code that passed `verify.sh prepush`. A branch bound for `main` needs only the test classes it touches.
- A branch is pushed when a piece of work is complete, not after each commit: each push to a release branch or an open pull request into `main` starts a run, and a newer push cancels the one before it partway through.
- A pull request into a release branch merges once `verify.sh prepush` passes on its commit, and no ci run starts for it, except the one full run a CI change needs ([Changing CI](#changing-ci)). A release branch's pull request into `main` merges once its `ci ok`, which reports the release branch's latest push run, passes.
- A pull request into `main` needs no dispatch, since its own run is its check; only one that changes CI gets the tag-tier run as well ([Changing CI](#changing-ci)), which runs jobs its own run does not. A branch without one that needs a check on the runners gets one per final commit: `gh workflow run ci.yml --ref <branch>`, never after each commit. It runs only what the branch's change affects ([the plan](#the-plan)), and a newer dispatch on the branch cancels the one before it.
- Related changes share one pull request, or one branch stacked on another, so one check covers them instead of one each.
- After a merge, nothing runs again to confirm it: `main`'s push runs nothing, and no one dispatches ci on `main` for a commit a branch's check already passed; the release branch's push and the tag test it again in the whole release.
- A failed job is rerun alone, `gh run rerun <id> --job <job id>`, only when [ci-verdict.sh](scripts/ci-verdict.sh) labels it cancelled or infra, a platform failure such as a runner that never started or a download that timed out, or once when it is unconfirmed, to tell a flake from a regression; a regression is fixed and checked again, never rerun. Downloads and package installs already retry within their step ([fetch-pinned-asset.sh](scripts/fetch-pinned-asset.sh), [apt-install.sh](scripts/apt-install.sh)), so a rerun is for what a step cannot retry, such as a runner that never started.
- No run repeats what a run at the same commit already did: a release branch's pull request reports its push run's verdict instead of testing again, `main`'s push runs nothing, and no dispatch repeats a run, but for a CI change's tag-tier run. A change whose push ran ci gets its tools evidence from `-f only_tools=true`.
- A failure only one runner shows is fixed on the branch and pushed again; the push reruns only what the change affects.
- A suspected flake reruns only its failed jobs with `gh run rerun <id> --failed`, to confirm it, and is then fixed or quarantined as [Testing](#testing) says, since a passing retry does not close an intermittent defect.
- Each job's `timeout-minutes` is about twice its slowest green time.
- A paid Blacksmith runner carries a job only where measurement shows it shortens the run, at the smallest size within about 10% of the fastest. Jobs that sign, attest, package for release or read secrets stay on GitHub's runners.
- Follow a run with `gh run watch <id> --exit-status`. No polling loop outlives its run.

## Commits

Sign off every commit:

```sh
git commit -s -m "your subject line"
```

The `Signed-off-by` trailer certifies the [Developer Certificate of Origin 1.1](https://developercertificate.org/): you wrote the change or have the right to submit it under the project's licence. `dco.yml` checks the commits each pull request adds. There is no CLA.

Every pull request is squash-merged, the one merge method `main` allows, so only its final state lands as one commit, and `verify.sh prepush` or the pull request's `ci` run checks that state alone; the branch's earlier commits are neither built nor checked on their own. A unit that must revert alone is therefore its own pull request: a subject that needs "and" is two, and behaviour changes, refactors, formatting, dependency updates and CI changes go in separate pull requests.

Use a subject of at most 72 characters and the trailer. A body is optional and at most three lines; include one only when the subject cannot carry the reason for the change.

## Building a native binary

NativeAOT binaries are built on their target operating system:

| OS | Needs |
|---|---|
| Linux | `clang` and `zlib1g-dev` |
| macOS | The Xcode command line tools |
| Windows | The MSVC C++ build tools, with `vswhere.exe` discoverable |

`keypaste` links libsodium, which `scripts/build-libsodium.sh` builds first from its signed release. It needs curl, OpenSSL 3 and, outside Windows, `make`.

```sh
bash scripts/build-libsodium.sh
dotnet restore keypaste.slnx --locked-mode
dotnet publish src/Keypaste.Cli -c Release -r linux-x64 --no-restore -o out
```

Use another RID from [release-targets.json](release-targets.json) for another platform. Always publish with `--no-restore` after a full restore, as `release.yml` does: an implicit restore rewrites the locks for one target and breaks the next locked restore. `bash scripts/verify.sh aot` does all of this for the machine it runs on, then proves the binary native and runs its gates, as CI does; it needs `keepassxc-cli` or `KPXC_CLI`, which `--prepare-only` leaves out and `--test-only` runs alone on the binary already published.

`scripts/verify-aot-trim.sh <folder>/publish-cli-<rid>.log` compares the publish diagnostics with `scripts/aot-trim-baseline.txt`, the accepted vendored-code warnings, and on Windows also `scripts/aot-trim-baseline-windows.txt`, and rejects any new warning or any warning from `src/`. Capture the log after changes under `third_party/`.

## Security and licence

Report vulnerabilities privately to `security@keypaste.com`, never in a public issue, discussion or pull request. Anonymous reports are welcome. [SECURITY.md](SECURITY.md) describes scope and response times.

Contributions are licensed under [AGPL-3.0](LICENSE). Every release publishes its corresponding source.
