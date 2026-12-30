# Developing keypaste

If you're sending your first change, start with [Contributing](../CONTRIBUTING.md). The [code map](ARCHITECTURE.md) shows which project to open.

## Setup

Install Git, [jq](https://jqlang.org/) and the exact .NET SDK in [global.json](../global.json). Clone with submodules to get the matching KeePassLib, shared infrastructure and browser extension. If you forked keypaste, use your fork's URL below.

```sh
git clone --recurse-submodules https://github.com/notinferred/keypaste
cd keypaste
dotnet restore keypaste.slnx --locked-mode
dotnet build keypaste.slnx -c Release --no-restore
```

This builds the command and bridges. To try the desktop app, run `dotnet run --project src/Keypaste.Desktop -c Release`. Use a disposable vault with made-up entries.

For an existing checkout, run `git submodule update --init --recursive` after a pin changes. Make changes to a submodule in its own project, then update the pin here.

## Where a change belongs

Put behavior shared by the app and command in `Keypaste.Core`. Check paths and text on Windows, macOS and Linux. A name must match the same rule regardless of the computer's language. Keep KeePassLib types inside `Core/Internal`. Use the existing libraries for encryption and the KeePass file format. We check that real KeePassXC can read the result and that keypaste can open it again after a save there.

Check the [security model](security-model.md) when changing who can see a value, where it goes or what gets logged. Test every change that touches secrets, including display, storage, browser fill and agent requests. Include what happens when the user refuses or an operation fails.

Pin a new package in [Directory.Packages.props](../Directory.Packages.props) with a one-line reason. Regenerate affected lock files with `dotnet restore --force-evaluate` on `keypaste.slnx`, `keypaste.app.slnx` and the [consistency tests](../tests/Keypaste.Consistency.Tests/Keypaste.Consistency.Tests.csproj). Restore without a runtime identifier so the locks cover all targets. Review the changes and update [third-party notices](../THIRD_PARTY_NOTICES.md) with [the generator](../scripts/third-party-notices.sh) if the shipped packages changed.

If you update a Docker image, update its digest everywhere the same tag appears. Dependabot changes the Dockerfile alone.

## Testing

Put the test beside others for the behavior it checks. Use a script when the check needs something a test can't do, such as installing a package. Shell scripts need to work with Bash 3.2 on macOS.

Give each test class one `Level` so the right jobs run it.

| Level | What the class exercises |
|---|---|
| `Unit` | In-memory behavior |
| `Integration` | Real files, vaults, pipes or sockets |
| `Process` | A separate process |
| `UI` | The app without visible windows |
| `Rules` | Source, script or workflow text |

Use `Needs` only for special handling. [TestLabelRulesTests](../tests/Keypaste.Core.Tests/TestLabelRulesTests.cs) checks the labels. Give tests their own files and controllable clocks. Wait for an observable result with a deadline. A fixed delay can pass before the work starts.

If a test fails and then passes unchanged, investigate it. Fix it that day or quarantine it with a `flaky` issue, someone responsible and a deadline. Never quarantine a security failure or a failure involving secrets, injection, sync or the bridge.

## Verification

From the repository root, use `bash scripts/verify.sh` followed by one of these arguments. On Windows, `./scripts/verify.ps1` takes the same arguments through Git Bash.

| Argument | When to use it |
|---|---|
| `test Keypaste.Core.Tests.ApprovalGateTests` | Build and run one class. Include its namespace. |
| `build` | Compile everything and check the notices and rules, as a merge requires. |
| `compat` | Check both directions with `keepassxc-cli` installed. |

Add `--list` to preview a test run. On Windows and macOS, tests build Argon2 with `curl` and the C compiler from Visual Studio or Xcode. Browser and browser host tests also build libsodium with `curl`, OpenSSL 3 and `make` with a C compiler or Visual Studio. [Extension tests](../scripts/verify.sh) need Linux, Node.js and npm. Playwright installs browser system packages.

Run the affected classes before you push. Sign off each commit as described in [Contributing](../CONTRIBUTING.md#send-a-change). The [sign-off check](../.github/workflows/build.yml) compares the trailer with the commit author.

## CI

A merge waits for one check, `build ok` ([build.yml](../.github/workflows/build.yml)): everything compiles, and the format, rules and scripts hold. After the merge, [test.yml](../.github/workflows/test.yml) runs every test on every system. It keeps what failed, and the changes since that job last passed, in one issue labelled `what-to-fix`. When merges come faster than a run, one run covers several.

### Checklist for CI changes

- Explain which jobs change and why. Give each job only the permissions it needs. Keep secrets out of fork builds and signing keys in signing and release jobs.
- Pin third-party actions to a commit. Give each release check a `--selftest` that exercises its refusals with fixtures.
- Run `gh workflow run test.yml --ref <branch>` on the final branch commit. GitHub can dispatch a new workflow only once it is on `main` or has run. Test release-only changes with a release candidate.

### Spending

Push a complete change together. Read the failing job's first error before rerunning it. Retry only affected jobs for infrastructure trouble or to confirm an intermittent failure. A passing retry still needs [investigation](#testing).

## Releases

The [release workflow](../.github/workflows/release.yml) takes only a commit with nothing to fix. It signs, checks and installs the packages it builds before it publishes them. Published files stay put. A fix ships under a new version. See [release and recovery instructions](RELEASE.md) before changing an installation claim or withdrawing a download.
