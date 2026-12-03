# Contributing to keypaste

[SECURITY](SECURITY.md#security-laws) holds the security laws. No proposal overrides them. The [code map](docs/ARCHITECTURE.md) shows where each concern lives.

## Rules for a change

- Keep a change focused and include its documentation. Document a feature only one front end has.
- Put shared feature logic in `Keypaste.Core`. The CLI and the desktop use it.
- Changes on the secret path require tests: encryption, injection, the agent bridge and secret display.
- Use KDBX4 through the vendored library, and implement no cryptography. Only files under `src/Keypaste.Core/Internal/` may reference KeePassLib types outside `third_party/KeePassLib`.
- Every KDBX file keypaste writes must open in real KeePassXC. CI checks both directions.
- A new dependency needs a pinned version, regenerated lock files and its one-line reason beside it in `Directory.Packages.props`.
- A change's check is a test in the test project that owns its surface. A new script is only for build, packaging and release work outside the app, and gets a `--selftest` only when it guards the release path.
- Consult [RELEASE](docs/RELEASE.md) before changing a published installation claim.

## Setup

Clone with the submodules. KeePassLib with Twofish, `Keypaste.Infrastructure` and the extension are each pinned to a commit ([projects](docs/ARCHITECTURE.md#projects)).

```sh
git clone --recurse-submodules https://github.com/notinferred/keypaste
```

In a clone made without them, and after a pull that moves a pin, run `git submodule update --init`. A change to a submodule is made and merged in its own repository, then its new commit is pinned here.

You need:

- the .NET SDK that `global.json` pins, in `~/.dotnet`
- Git and jq
- a running Docker, for the pinned actionlint image
- GNU timeout: built into Git Bash and Linux, `gtimeout` from coreutils on macOS

## Verification

Work in short bursts that leave nothing running. Long suites run in CI.

| Command | When | Does |
|---|---|---|
| `bash scripts/verify.sh compile` | Before each push | Restores and builds both solutions and the consistency project with warnings as errors, and checks formatting |
| `bash scripts/verify.sh test <class or tests/project>...` | For the classes a change touches | Builds their projects and the programs their tests start, runs them, and stops the build servers |
| `bash scripts/verify.sh compat` | With `keepassxc-cli` on `PATH`, or `KPXC_CLI` pointing at it | The shipped `keypaste` builds the fixture, then keypaste and KeePassXC each change a vault the other must read back |
| `bash scripts/verify.sh plan` | To see which CI jobs a branch's change runs | Prints the areas the change affects against the merge-base with `origin/main` ([the plan](#the-plan)) |
| `bash scripts/verify.sh <profile>` | The runners' command; each CI job calls one profile by name | Runs that profile |

On Windows, `./scripts/verify.ps1` takes the same arguments and selects Git Bash. The one gate a change touches may run locally too.

With no argument, `verify.sh` runs every profile but `compat`, `tools`, `aot`, `extension`, `compile` and `plan`. The workflows call `plan`, `format`, `backend`, `integration`, `desktop`, `desktop-gates`, `aot`, `extension`, `scripts`, `workflows` and `tools`. `desktop` includes the consistency tests, `desktop-gates` drives the app, the CLI and an agent as processes and, on Linux and macOS runners or with `KEYPASTE_CLIPBOARD_MARKERS=1`, reads the clipboard's markers (on macOS, your own pasteboard), and `format` runs `dotnet format` once over every project. `aot` publishes the CLI with NativeAOT and runs the shipped binary's gates, in ci's `aot` job and in `release.yml`'s build job. `extension` builds, lints and tests the browser extension and loads and fills with it in real browsers, on Linux. `bash scripts/verify.sh --help` owns the profile list and its prerequisites. `scripts/package-desktop.sh <rid>` publishes and packages the desktop app for this machine's RID as ci's package jobs do, unsigned when run without a phase. Other operating systems and public installation have their own gates.

### Lock files

Restore with `dotnet restore --locked-mode`. Don't pass `-r`: the lock files record all four runtime identifiers, so pick a RID only when publishing.

A dependency or `RuntimeIdentifiers` change regenerates the lock files with `dotnet restore --force-evaluate` over `keypaste.slnx`, `keypaste.app.slnx` and the consistency project.

## Pushing a branch

Work on a branch and commit. `bash scripts/dev.sh` pushes it and follows the `ci` run the push starts, ci's fast tier. It prints each job as it finishes and stops at the first failure with that job's log. It opens no pull request.

| Option | Use |
|---|---|
| `--wait` | Wait for every job |
| `--full` | Dispatch `ci` on every runner, the desktop and packages included, for a change that behaves differently on Windows or macOS |
| `--full --tools` | Also run ci's `tools` jobs, which install the real AI tools |
| `--profile <backend\|integration\|desktop\|desktop-gates> [--os <runner>]` | Run one verify.sh profile through `dev.yml`, for a failure only one runner shows; never a release gate |
| `--acts <ci run>` | Install a ci run's packages and perform the desktop acts; never evidence |

`bash scripts/dev.sh --help` lists every option.

When the change and its documents are finished and the branch's fast tier is green, integrate without waiting further. `main`'s push runs every job once, and a failure there is the next work.

Iterate a runner-only probe on a branch with `gh workflow run <workflow> --ref <branch>`, with no local run or commit on `main` per attempt, and integrate once it passes. A new workflow needs its file on `main` once before it can be dispatched; later attempts run the branch's copy.

## CI

| Workflow | Runs on |
|---|---|
| `ci.yml` | Every push to any branch and every version tag, every pull request, dispatch and a weekly schedule, so `ci ok` reports on every commit; a tag's run packages the release's desktop candidates |
| `update-feed.yml` | Dispatch on `main` only: writes `latest.json`, the release installed copies offer ([RELEASE](docs/RELEASE.md#update-feed)) |
| `install-desktop-main.yml` | Each successful `ci` run on `main` that packaged the desktop: installs that run's Linux package and performs the install exercise and the desktop acts as a rehearsal. Windows and macOS are dispatched by hand. |

The workflow files own the exact triggers.

- **A branch push** runs ci's fast tier alone: scripts and workflows, then, as [the plan](#the-plan) decides, format and backend tests and integration on Linux. Windows, macOS, compatibility, desktop and packaging evidence for a branch takes `dev.sh --full`. ci's desktop, extension and package jobs run on every other event: a pull request, a dispatch, `main`'s push, a tag and the schedule.
- **`main`'s push** runs every job on Linux and Windows, and every other run adds macOS, with these exceptions. [The plan](#the-plan) runs none of ci's build and test jobs for a push of documents alone. A tag's run tests the backend as a branch push does, and runs every desktop and package job. ci's `tools` jobs run only on the weekly schedule and on a dispatch with `-f tools=true` or `-f only_tools=true`; the last runs nothing else and never counts toward a release.
- **Caches.** `.github/actions/setup` installs the SDK and keeps the caches, named by what they hold and never by job, so the jobs on one runner OS share them. A cache entry is written once and never updated, so only a job that fills an entry completely saves it, and the others only restore it.
  - **NuGet:** one entry per OS over every lock file's hash, with no fallback key. It is saved by the jobs whose restores take nearly every package: the format, Windows test, macOS, desktop and desktop-macos jobs. The others restore it and download anything it lacks.
  - **Native libraries:** `artifacts/native/<rid>`, keyed by the OS, the runner image, the RID and the hash of `scripts/build-libsodium.sh`, `scripts/build-argon2.sh` (which hold the pinned versions) and `scripts/lib/native-stamp.sh`. It is saved only by jobs that build every library their runner carries and run no third-party code that could change them first: the test, macOS, aot, desktop and desktop-macos jobs. The extension job, which runs npm packages and downloaded browsers, only restores it. A build is skipped only while its stamp names the pinned source, the build script and each built file's SHA-256. Otherwise the scripts build from verified source, as they do locally.
  - **Pinned downloads:** `scripts/fetch-pinned-asset.sh`'s files, kept per set and checked against their pins on every use. The sets are `keepassxc`, `browsers`, `ai-tools` and `packaging`, plus `dev.yml`'s `native-sources` and `branded-browsers`.
  - **Playwright:** the extension job keeps Playwright's browsers and apt's `.deb` files by the extension's lock file, as the extension's own CI does.
  - **Fresh:** `release.yml` caches nothing, and ci's package jobs keep only their pinned downloads. Both restore NuGet fresh and build the native libraries from source.
- **Order.** Every job needs only `plan`, or nothing, so all of them start together and a failure in one never hides another's verdict. Each builds once per runner and runs everything that build serves, as the desktop job does.
- **Packaging.** `package` and `package-signed` run the same steps. `package-signed` holds `id-token` and `attestations: write`, to sign in to Azure and attest a tag's packages, and runs only for a push to `main` or a `v*` tag and for the weekly schedule on `main`, which proves signing still works before a release: the plan job's `signed_packages`, the one condition for it. `package` holds `contents: read` alone and packages unsigned for every other run, a dispatch on `main` included, with `KEYPASTE_SIGNS=false` so `sign-windows.sh` signs nothing there; a signing rehearsal runs in it.
- **Timings.** Every `verify.sh` run ends with a table of each step's seconds and result, which a CI step also writes to its job summary with the 15 slowest tests and the slowest classes. The test reports behind them are TRX files in `artifacts/test-results/<profile>/`, kept for 7 days as an artifact of the test, macOS, desktop and desktop-macos jobs; locally, `bash scripts/slowest-tests.sh artifacts/test-results/<profile>` lists them.
- **Cancellation.** Runs on `main` and tags are never cancelled, and each commit and event there has its own concurrency group. On any other branch a newer run cancels the one before it.
- **Required checks.** `ci ok` aggregates every job and fails unless each succeeded or was skipped, so a job no runner acquired fails it. It runs on a cancelled run too and fails it, since a skipped required check would pass a commit nothing finished checking. When it fails, [ci-verdict.sh](scripts/ci-verdict.sh) labels each failed job, and the labels never change the verdict: cancelled, when a newer push or a person stopped it, with the rerun command; timed out, when its time limit ended it (a hang in a test, or a slow runner), with both commands; infra, when it ran no step, stopped with no failed step, or failed in a step that sets up, installs, downloads or uploads while the change touched nothing such a step reads ([the plan](#the-plan)'s `setup`), with the rerun command; otherwise regression, with the failed step's command to reproduce it, `bash scripts/verify.sh <profile>` for most. `main`'s ruleset requires `ci ok` alone, for a push and a pull request alike, and organization admins can bypass it.
- **Fork pull requests** wait for approval before their workflows run.
- **Desktop exercises** drive the app's controls by automation ID, a control's `x:Name` or a generated row's AutomationId, through `scripts/lib/desktop-drive.sh`.

### The plan

`bash scripts/verify.sh plan` decides which areas a change can affect, and each job in ci runs only for its own; ci's `checks` runs on every push. [plan-areas.txt](scripts/plan-areas.txt) maps paths to areas: the first line that matches a path decides it, and a path no line names plans everything. What a run compares with:

- **A branch push:** the merge-base with `origin/main`, so a push whose run a later push cancelled is still covered by the run that replaced it.
- **`main`'s push:** the commit `main` held before it, since runs on `main` are never cancelled. Documents alone plan nothing; any other change plans everything, so `main` still runs every job after a merge. A push of documents alone packages nothing, so `install-desktop-main.yml` installs nothing after it.
- **A tag, a pull request, the schedule and a dispatch:** everything, because a release counts only a run that skipped none.

An area covers what its jobs build and read: the backend plans every file its solution and gates build and every repository file its tests read, all of `src/` among them; the desktop and the extension plan what their solutions and gate scripts build. `WorkflowRulesTests` checks how the workflows run the scripts, such as each one's executable bit; the backend jobs run it with Core's tests, and ci's `rules` job runs it alone for any change beyond documents that plans no backend. A `docs` line is for a file nothing reads but `checks`. `scripts/verify-demo.sh` checks the transcripts in `docs/demo.md` and `docs/keepass-and-agents.md` against the built binaries, so those pages plan the backend, which the plan's selftest holds. Never add `docs/*` to the table: a new documentation page plans everything until it is listed. `WorkflowRulesTests` holds each area's built and read files to lines that name it.

### Spending

CI spends nothing that cannot change a verdict.

- A push carries only code that passed the compile check.
- No dispatch repeats what a run at the same commit already did. A change whose push ran ci gets its tools evidence from `-f only_tools=true`.
- A failure only one runner shows is retried on a branch with `dev.sh --profile` on that runner, then integrated with one push.
- A suspected flake reruns only its failed jobs with `gh run rerun <id> --failed`, and is then diagnosed, since a passing retry does not close an intermittent defect.
- Each job's `timeout-minutes` is about twice its slowest green time.
- A paid Blacksmith runner carries a job only where measurement shows it shortens the run, at the smallest size within about 10% of the fastest. Jobs that sign, attest, package for release or read secrets stay on GitHub's runners.
- Follow a run with `gh run watch <id> --exit-status`. No polling loop outlives its run.

## Commits

Sign off every commit, maintainer and agent commits included:

```sh
git commit -s -m "your subject line"
```

The `Signed-off-by` trailer certifies the [Developer Certificate of Origin 1.1](https://developercertificate.org/): you wrote the change or have the right to submit it under the project's licence. `dco.yml` checks the commits each pull request adds. There is no CLA.

Use a subject of at most 72 characters and the trailer, with no other body unless requested. Project commits are authored as `keypaste <contact@keypaste.com>` and merged locally.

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

Use `osx-arm64` or `win-x64` for those platforms. Always publish with `--no-restore` after a full restore, as `release.yml` does: an implicit restore rewrites the locks for one target and breaks the next locked restore. `bash scripts/verify.sh aot` does all of this for the machine it runs on, then proves the binary native and runs its gates, as CI does; it needs `keepassxc-cli` or `KPXC_CLI`.

`scripts/verify-aot-trim.sh <publish log>` compares the publish diagnostics with `scripts/aot-trim-baseline.txt`, the accepted vendored-code warnings, and rejects any new warning or any warning from `src/`. Capture the log after changes under `third_party/`.

## Security and licence

Report vulnerabilities privately to `security@keypaste.com`, never in a public issue, discussion or pull request. Anonymous reports are welcome. [SECURITY.md](SECURITY.md) describes scope and response times.

Contributions are licensed under [AGPL-3.0](LICENSE). Every release publishes its corresponding source.
