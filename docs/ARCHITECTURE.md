# Code map

Where each part of keypaste lives, so a change starts from the right files. Paths under `Core/`, `Cli/`, `Mcp/`, `Browser/` and `Desktop/` are in `src/Keypaste.<Project>/`. [SECURITY](../SECURITY.md#security-laws) owns the security laws.

## Projects

| Project | Owns | Start at |
|---|---|---|
| `src/Keypaste.Core` | Every rule about vaults, env sets, generation, the rules agents follow, approval, audit and release | [Where each concern lives](#where-each-concern-lives) |
| `src/Keypaste.Infrastructure` | What knows nothing about vaults: strict TOML and CSV, newline-delimited frames, the shared command-line syntax over System.CommandLine, atomic file replacement, version ordering. References no project. Submodule of [keypaste-infrastructure](https://github.com/notinferred/keypaste-infrastructure). | `Toml.cs`, `Syntax.cs` |
| `src/Keypaste.Cli` | The `keypaste` command. The binary also carries the bridge and the browser relay, which `Program.cs` dispatches to before any vault access. | `Program.cs`, `CliApp.cs` |
| `src/Keypaste.Mcp` | The bridge, `keypaste mcp`: a vault-free MCP server over stdio, a library whose one public type is `BridgeEntry` | `BridgeEntry.cs` |
| `src/Keypaste.Browser` | The vault-free relay a browser starts as native messaging host `com.keypaste.browser`, speaking KeePassXC-Browser's protocol. One public type, `BrowserEntry`. | `BrowserEntry.cs`, `Relay.cs` |
| `src/Keypaste.Desktop` | The Avalonia desktop app | `Program.cs`, `App.axaml.cs` |
| `extension` | The browser extension, a GPL-3.0 fork of KeePassXC-Browser 1.10.4.1 ([UPSTREAM.md](../extension/UPSTREAM.md)). Submodule of [keypaste-extension](https://github.com/notinferred/keypaste-extension). | `src/background/keepass.js`, `build.js` |
| `third_party/KeePassLib` | The vendored KDBX engine, with BouncyCastle's Twofish compiled in. [KeePassLib's](../third_party/KeePassLib/UPSTREAM.md) and [BouncyCastle's](../third_party/KeePassLib/bouncycastle-twofish/UPSTREAM.md) UPSTREAM.md own provenance. Submodule of [keypaste-keepasslib](https://github.com/notinferred/keypaste-keepasslib). | — |

Each submodule is pinned to a commit, and a pin moves only in a commit of its own, which Dependabot proposes monthly. KeePassLib's and Infrastructure's lock files are in `locks/`.

| Solution | Builds |
|---|---|
| `keypaste.slnx` | Core, Infrastructure, CLI, MCP, the relay, their tests, the fake browser and KeePassLib |
| `keypaste.app.slnx` | Core, Infrastructure, the desktop and its tests |
| `tests/Keypaste.Consistency.Tests` | References both front ends, in neither solution ([README](../tests/Keypaste.Consistency.Tests/README.md)) |

Both solutions write into `artifacts/`.

## Rules the build holds

- **The one-core rule.** Every rule lives once, in Core. The CLI, the desktop, the bridge and the relay adapt it and add none of their own.
- **Only `Core/Internal/` touches KeePassLib.** Core references it under the `KeePass` extern alias, which only `Internal/` files declare ([law 6](../SECURITY.md#security-laws)).
- **Banned symbols.** Each `src` project's `BannedSymbols.txt`, plus the shared `src/BannedSymbols.*.txt`, bans the network outside the share, account, crash, update and site icon clients, file writes in the front ends, and a vault or the keypaste account in the bridge and the relay ([law 11](../SECURITY.md#security-laws)). An exception needs a `#pragma` that `BanExemptionsTests` lists. Those clients send over a transport from `Core/Online/InternetAccess.cs`, which refuses each request while Offline mode is on; `InternetAccessRulesTests` finds a connection opened anywhere else in `src`.
- **Project references.** `Directory.Build.targets` holds which project may reference which, and that only the CLI links libsodium.
- **Culture.** In Core, Infrastructure and the desktop, `.editorconfig` and Meziantou.Analyzer require every culture-sensitive call to say ordinal, invariant or current. `verify.sh backend` runs Core's tests under Turkish, German and Arabic, except the few that read no culture.
- **Source rule tests** (`*SourceRulesTests`, `DispatchOrderTests`) hold what the compiler cannot see, each saying why.

## Processes

| Process | Started by | Vault | Entry |
|---|---|---|---|
| Desktop app | The person, the login entry with `--background`, or a request that found keypaste closed with `--for-request` | Holds several unlocked, as their approver | `Desktop/Program.cs` |
| `keypaste mcp`, the bridge | The AI tool | Never opens one ([law 11](../SECURITY.md#security-laws)) | `Mcp/BridgeEntry.cs` |
| Browser relay | The browser, for keypaste's extension | Never opens one | `Browser/BrowserEntry.cs` |
| `keypaste run` | The person | Opens, reads and closes it, or asks the app | `Cli/Commands/RunCommand.cs`, `Core/Launch/EnvLaunch.cs` |
| `keypaste hook export` | An interactive shell's prompt, through the hook `keypaste hook init` prints | Never opens one; asks the app, or loads nothing | `Cli/Commands/HookCommand.cs`, `Core/Shell/` |
| Other verbs | The person | Saving verbs take the vault's claim | `Cli/CliApp.cs` |

### Ownership

- One vault is open in one app, which the code calls its owner and which alone answers agents; `keypaste approve`, which answered them in a terminal, was removed in 1.0.1. The app takes the vault's claim (`Core/Ownership/VaultClaim.cs`) before reading the password, then serves the vault on a per-user, per-vault pipe (`Core/Ipc/ApproverEndpoint.cs`).
- `Core/Ownership/SessionAuthority.cs` records every request in the audit log before replying, and refuses a release it cannot record ([law 3](../SECURITY.md#security-laws)).
- Each unlock is a `SessionLifetime.cs`; a lock ends it, withdrawing what agents have waiting.
- Only the process with a vault's claim writes it. `Vault.OpenReadOnly` never saves.

### Desktop app

- `Desktop/Session/OpenVaults.cs` holds the open vaults, each an `AppVaultSession.cs` with its own claim, lifetime and pipe.
- One copy runs per user and `KEYPASTE_HOME` (`Core/Ownership/AppClaim.cs`). A second start, a handed file (`HandedFile.cs`) or a `keypaste:` link (`HandedLink.cs`) goes to the running copy; the app holds a link while every vault is locked. Each installer registers the scheme; on Linux every start points `Login/XdgLinkHandler.cs`'s entry at the running program. Every start keeps Open at login current (`Core/Login/`): Linux's entry re-pointed from a copy since moved, and on macOS an earlier LaunchAgent moved to the app's own login item, `MacLoginItem` over `SMAppService.mainApp` (`MacAppService.cs`).
- `Desktop/Session/SessionHost.cs` serves each vault to agents. `Desktop/Prompts/WindowApprovalChannel.cs` asks the person, one prompt at a time across all vaults, in a window under `Views/`; every vault's channel shares one `SharedPromptScreen.cs`, which the session asks through `Session/IPromptScreen.cs` whether a prompt is up and to bring it forward.
- Waiting to unlock: `Desktop/Session/WaitingList.cs` listens on each locked vault's endpoints and shows the requests `Core/Ownership/WaitingToUnlock.cs` holds on each unlock form through `Session/IUnlockForm.cs` (`ViewModels/Vaults/UnlockViewModel.cs`, `ViewModels/Cards/WaitingRow.cs`).
- `RequestedUnlock` owns a locked vault's unlock while a request waits for it: whether the card or the window asks, what follows it and how it ends. It puts up `Views/Cards/UnlockCardWindow`, a prompt card where every card opens (`Prompts/CardPlacement.cs`) that takes no key until a second has passed with none typed, always over a form of its own, so no lock elsewhere takes it away; the shell hears of the vault it opens through `ShellViewModel.UnlockedElsewhere`. A vault `UnlockViewModel.OpensOnCard` says the card can't open is unlocked in the window, which `WindowRaising.cs` raises without the keyboard, as it does for a vault the window doesn't list. `UnlockViewModel.IsAsleep` keeps the unlock screen's field asleep until Unlock. `Platform/IWindowKeyboard.cs` gives the card the keyboard, says whether it really has it and gives it back: `MacWindowKeyboard.cs` by having Avalonia allocate, for the card's window, the non-activating panel it also compiles, which still answers as the window so a screen reader is given its parts, `SystemWindowKeyboard.cs` by asking Windows or the window manager, which may refuse. `Platform/KeyboardHold.cs` keeps that answer for a window as it changes, the card's, a request card's and the main one, and a box styled `awaits-keyboard`, or inside a view styled so, draws its caret and accent line only while it is yes. Requesters wait through `Core/Ownership/UnlockHold.cs`.
- Started for a request: `--for-request <vault>` takes that vault's unlock as a handed file and puts up the unlock card, the window hidden (`App.Launch`'s `forRequest`), and a second start with it exits as `--background`'s does (`Program.Run`). Requesters start it through `Core/Ownership/ClosedApp.cs`, which asks `AppClaim.IsHeld` whether an app runs, looking at the claim without a lock (`ClaimLook.cs`), finds the app beside them with `Core/Install/InstalledApp.cs`, limits starts by a stamp under `sessions/`, and waits for the vault's endpoint. On Windows `Core/Install/WindowsAppStart.cs` starts it out of the requester's job.
- All vaults lock together on idle, `Ctrl/Cmd+L`, the tray's Lock (`Desktop/AppTray.cs`) and quitting. Closing the window into the tray hides it and locks none, so agents are still answered. One locks alone for `keypaste lock`, an access change or a refused reload.
- Every lock runs the same steps in `AppVaultSession`: `CloseNow` detaches the copy and ends its lifetime, so nothing reads or asks from then on; `SayLocked` tells the window; `StopServing` closes the endpoint; and `FinishLock`, on a thread of its own, lets the write that has the edit gate finish on the detached copy, saves pending uses and seen types, then drops the key and the claim. `LockSaveWait`, 10 seconds, closes the copy whatever still runs, which also ends a save's wait for the process's one save gate and is all that does, and an unlock of that file or a quit waits as long for `LockFinished`. A write is bound to the unlock it was asked under, so one still waiting for the gate is refused, and what it would have changed reaches the person through `NotSavedAtLock` at that vault's next unlock. A share link's record, the app's or a terminal's, is such a write too. A change to agent rules, allowed folders or browser pairings can take more than one save, so the store that makes it says once, through its `notKept`, that it was not kept. A sync tool's conflicted copy merges under the edit gate too, and closing the vault closes the copies it merges or reloads.
- A person's copy counts as use through `AppVaultSession.CountUse` into `Vault.CountUse`, from the item pane's copies (`EntryDetailViewModel.CopyCountedAsync`, which its field rows, one-time code and the search use) and a project's variables (`EnvProjectViewModel.CopyCountedAsync`). Selection copies reach them through `ICountsCopies`, the data context of the text copied. A lock saves the uses pending as it finishes (above); a reload and an unlock replacing the vault save them first.
- Projects (`Views/Projects/EnvSetsView.axaml`, its patterns in `Theme/Patterns/Projects.axaml`): the open project's stages in the list pane and the chosen stage's variables beside them; `ViewModels/Projects/EnvProjectViewModel.cs` holds a project's stages and rows; `EnvPasteViewModel.cs` the row that adds a variable (`Presentation/EnvNameTyping.cs`, `Controls/EnvNameInput.cs`) and a paste's review through `Core/EnvImport.cs`'s `PlanText`, whose ticks, links and types are `EnvReviewChoices.cs`'s, as the file's review shares; `EnvCopyMenu.cs` the stage's Copy as .env through `Core/EnvDotEnvCopy.cs` and Export .env.keypaste in its ⋯ menu; `ProjectFolderViewModel.cs` its folder, the one this computer allowed for it, and Move into keypaste through `Core/Projects/FolderAdoption.cs`. The app starts no program: `keypaste run` and the shell hook do.
- Lock and the vault screen: `Views/Vaults/UnlockView` draws one column on the window's backdrop in `Controls/VaultScreen.cs`, styled by `Theme/Patterns/Flows.axaml` with Open a file… and the terms of use at its foot, `Views/Vaults/UnlockForm` the lock, create and open forms of `ViewModels/Vaults/UnlockViewModel.cs` (its column and create in `UnlockViewModel.Column.cs`). With no vault opened here, `ViewModels/Vaults/FirstRunViewModel.cs` lists the KeePass files found first (`Views/Vaults/FirstRunView`), or opens on the create form when there are none.
- Suggestions: `ViewModels/Shell/ShellViewModel.Suggestions.cs` finds what isn't set up, from the parts that own each fact, and places the sidebar's row; `ViewModels/Suggestions/SuggestionsViewModel.cs` keeps the lines the person didn't hide, and `HiddenSuggestions.cs` what they did. `App` starts the look once the shell is composed, so a shell a test composes lists nothing until asked.
- Quick unlock: `Session/QuickUnlockCopies.cs`, with `Session/WindowsHello.cs` and `Session/TouchId.cs` as `MachineQuickUnlock.cs` picks them.
- The search shortcut: `GlobalShortcuts/SearchShortcut.cs` keeps `app.toml`'s chord registered through `IGlobalShortcut`, which `PlatformShortcut.cs` picks: Carbon's hot keys, Windows's `RegisterHotKey` or X11's `XGrabKey`. A press runs `App.SearchAtPersonsAct`, as Search… in the tray and Dock does: a waiting prompt first, then the window with the title bar's search focused, handing back after a copy when pressed from another app. The search bar (`Views/Search/SearchBarView.axaml`, `ViewModels/Search/SearchBarViewModel.cs`) asks the shell, its `ISearchBarHost` (`ViewModels/Shell/ShellViewModel.Search.cs`), for suggestions from an `EntriesViewModel` over the scope's vaults, which matches through `Vault.SearchShown` (names, and what `FieldTypes.ShowsValue` says an item's page shows unmasked; the terminal's `Vault.Search` and agents' `AccessIndex` read no value), and copies through that list's pane commands and the shell's `ClipboardCountdown`. Return fills Items' list (`EntriesViewModel.Search.cs`: scope, filter as smart group conditions, Top and All results); Save search writes a `SmartRule.SearchFinds` group through Core. With every vault locked it shows the unlock screen, which asks quick unlock at once, and searches once a vault opens; any lock ends it.
- Lock on sleep and Lock when the screen locks: `App.WatchAway` turns `Platform/ISystemAway.cs`'s two events into the lock every vault shares. `PlatformAway.cs` picks the system's own signal: `MacSystemAway.cs` (IOKit's power notice, and the notice macOS posts as its screen locks), `WindowsSystemAway.cs` (suspend and session messages to a `WindowsMessageWindow.cs`) or `LinuxSystemAway.cs` (the login manager's sleep signal, held off by a `SleepHold.cs`, and its or the desktop locker's screen lock). Sleep waits for `App.LockWhileAwayAsync` within `BeforeSleep.cs`'s limit, off the UI thread, since the locks queue work to it; Windows, which asks for no answer, is held in its notice by `UiThread.RunUntil`.
- How long a copy and a reveal last: `DesktopPreferences` gives each copy its time through the shell's `ClipboardCountdown`, and `App` sets `Presentation/Mask.cs`'s one time for every revealed value and open edit.
- A browser's Unlock… and New login… come through `SessionBrowsers.ShowAsync` to `App.ShowAsked`, and its request to a locked keypaste through `RequestedUnlock.AskForBrowser`. A locked vault gets the unlock card, as any request does, unless `App.IsWindowInUse` or the card can't open it; then the window unlocks it and `App.HandBackToBrowser` hides keypaste once it opens. New login, started from `Core/Browser/NewLoginPage.cs`, comes up in the window raised without the keyboard, and saving or cancelling it hides keypaste the same way.
- Updates: `Desktop/ViewModels/Shell/AppUpdates.cs` checks at launch and every 24 hours while Settings › About's Check for updates automatically is on, and readies a release a check finds with `Core/Updates/Updater.cs`, which downloads and checks it and leaves the installed app as it is; `Views/Shell/UpdateNoticeView.axaml` among the notices at the window's foot, the app menu and Settings offer Update now, which reads the feed again and quits into it, and `MayInstallAtQuit` alone decides whether the person's own quit installs it unasked. A copy that can't update itself says who updates it from `Core/Install/InstallRoute.cs`, and on a Mac's disk image offers Move to Applications (`MoveToApplications.cs`), which quits into the moved copy as Update now does. It never needs a vault.
- Agents › Connect registers an AI tool through `Core/Clients/`. `Desktop/Terms/TermsGate.cs` asks for the terms of use the first time the person signs in or makes a share link on keypaste.com. `Desktop/CrashReporting.cs` sends crash reports until the person turns them off.

The [desktop guide](desktop.md) describes what the person sees.

### The bridge

- `Mcp/BridgeVaults.cs` holds a route to each `--vault`'s owner, or under `--all-vaults` each vault of the local account as `ServerOptions.cs` reads it at start, each an `ApproverConnection.cs`. A search asks every route at once; a request goes to the item's vault, and an item more than one vault could hold is refused.
- A request finding the vault locked in the app waits on its unlock screen (`ApproverConnection`, through `Core/Ownership/UnlockHold.cs`). With keypaste closed, `UnlockHold` first starts the app through `ClosedApp`, which `BridgeEntry` makes for the bridge's home. On Linux under `--allow-run`, `ChildContainment.Spare` keeps that app from the kill after each run.
- A listing or search waits only where no other vault answers (`BridgeVaults.EachAsync`). Otherwise `Mcp/LockedApp.cs` puts up a notice for each locked vault. Looking up an item's route puts up no notice.
- `Core/Ownership/LockedAppEndpoint.cs` accepts a wait or notice and its withdrawal. `AgentWaitReceipts.cs` lets the bridge confirm which waits the app recorded, even if the vault stops accepting requests ([THREATS](../THREATS.md) T-81).
- It writes an audit line only for a call no owner recorded (`McpAudit.cs`).
- `Program.StartsBridge` decides from the arguments alone.

| MCP tool | Class in `Mcp/Tools/` | Does |
|---|---|---|
| `find_access` | `FindAccessTool` | Searches what the bridge exposes |
| `list_entry_names` | `ListEntryNamesTool` | Lists exposed items' titles, groups, askable fields with their types and release forms, and project tags, never a value |
| `request_credential` | `RequestCredentialTool` | Asks for one field |
| `request_attachment` | `RequestCredentialTool` | Asks for one attachment by name |
| `request_linked_set` | `RequestLinkedSetTool` | Asks for up to four linked fields in one prompt |
| `request_save` | `SaveValueTool` | Asks the person to save a value they type, or one the agent supplies |
| `request_value` | `RequestValueTool` | Asks for a value by what it is for; a held one as `request_credential`, a missing one typed by the person and never returned |
| `request_item_change` | `RequestItemChangeTool` | Asks the person to allow a change to an item |
| `run` | `RunTool` | Starts an approved command with the set in its environment; only under `--allow-run` |

### The browser relay

- `Relay.cs` speaks the extension's protocol; `NativeMessages.cs` frames messages and `NonceLedger.cs` keeps nonces. It sends the owner only typed requests over `Core/Ipc/BrowserLink.cs` and writes no audit line.
- `RelayOptions.cs` finds the owners it may reach again at each attach, as a browser keeps one relay running: the vaults the app has open, then the chosen vault and `app.toml`'s local account.
- The NaCl box is `Sodium.cs` alone, over libsodium, which [build-libsodium.sh](../scripts/build-libsodium.sh) builds from its signed release. `KnownAnswers.cs` holds the vectors `keypaste --selftest` checks.
- On the owner's side, `Core/Ownership/SessionBrowsers.cs` handles pairing, list, release, show, a one-time code, a generated password (recipe from `Core/PagePasswordRules.cs`) and a login's save, update, draft, discard and undo; several matching logins are put to the person in `Desktop/Views/Cards/LoginChoiceWindow` through the gate's `LoginChoicePrompt`. `Core/Browser/BrowserPairings.cs` keeps pairings in `browsers.json`, sealed under each unlocked vault's key, and the sign-in frames the person trusted beside them. `Core/Browser/SharedSignIns.cs` reads Apple's bundled list of sites that share a sign-in, which `LoginLookup` matches with.
- The owner tells a browser's attachment what it decides beyond 1.0.0 (`BrowserFeatures` in `Core/Requests/BrowserRequests.cs`), and the relay forwards only those: a fill of the parts a page shows, a login's or a one-time code's fill that continues the last (`Core/Browser/ContinuedFill.cs`, kept by `OwnerPairings`), a frame of another origin (`Core/Browser/SignInFrames.cs` is the built-in list), and the extension's version on a check, whose answer asks an extension older than the app expects to check its store for an update (`Core/Browser/ExtensionVersions.cs` holds the version the app expects; `OwnerPairings` keeps what each check reported). A one-time code leaves only through a code fill (`get-totp`), never a login's.
- With every vault locked, a request that may unlock is held. The relay asks the app on `Core/Ownership/BrowserUnlockEndpoint.cs`, and `Core/Browser/BrowserUnlocks.cs` holds one request at a time in `WaitingToUnlock`. With keypaste closed, `Relay.HoldUnlockAsync` first starts the app through `RelayOptions.ClosedApp`.
- `Desktop/Session/WaitingList.cs` puts the vault's unlock up, awake, through `RequestedUnlock.AskForBrowser`. The relay waits for an owner to attach, then finishes the request.

### keypaste run

It opens the vault, reads a stage's variables, closes the vault and starts the child through `Core/Launch/EnvLaunch.cs`. It takes no claim. While the vault's claim names the app and it attaches with the vault unlocked, it opens nothing and sends a request for them to the owner, which asks the person and records it, as `--session` does. A locked or closed app is waited on through `Cli/LockedVault.cs`; in a terminal, a closed one is started first through `CliContext.ClosedApp`, and the shell hook only starts it (`LockedVault.StartApp`). An app that is there and can't be reached (`VaultConnection.ConnectAsync`) ends the run: neither opens the vault nor starts an app then.

| Flag | What it does instead |
|---|---|
| `--session` | Only asks the owner, and opens nothing even when none answers |
| `--no-session` | Always opens the vault with the master password, asking no owner |

The app's Run on macOS carries a launch pass in `KEYPASTE_LAUNCH`, which the owner takes in place of asking and no child inherits.

A shell hook's load (`Core/Ipc/ShellMessages.cs`, `ApproverProtocol.Shell.cs`) is answered by `Ownership/SessionAuthority.Shell.cs`: `Ownership/ShellBinding.cs` finds the interactive shell above the connection through `PeerLineage`'s chain, `Ownership/ShellGrants.cs` holds each shell's Allow in this terminal in memory and `Approval/ShellLoadPrompt.cs` is what the person is asked. A grant for a sealed file also identifies the unlock of the vault providing the variables. After an approval, the hook checks the seal again in that vault before releasing the stage.

A run's or the hook's folder file arrives as its folder and its exact bytes (`EnvRequest.SealedFile`, `ShellLoadRequest.SealedFile`, at most `ApproverWire.MaximumSealedFileBytes`). `Ownership/SessionAuthority.Folders.cs` finds the one unlocked vault holding the file's project ID (`SessionEnvironments.OtherVaults`, which the app fills from its other open vaults), verifies them there (`Projects/SealedEnvFile.cs`), asks `Approval/FileSealPrompt.cs` for a changed or unsealed file and seals it again only at the person's word (`Projects/FolderSeal.cs`), asks `Approval/FolderAllowPrompt.cs` the first time a folder is used and keeps the answer (`Projects/FolderAllowances.cs`), then resolves the verified file under the usual release or shell prompt (`SessionEnvResolver.ResolveSealedAsync`).

### The shell hook

`keypaste hook init <shell>` prints `Core/Shell/ShellScripts.cs`'s script for that shell, naming this `keypaste` by its absolute path. At each prompt the script runs `keypaste hook export` (`Cli/Commands/HookCommand.cs`), which finds the nearest `.env.keypaste` (`Core/Projects/EnvFileDiscovery.cs`) and sends its bytes unread, attaches to the app as `keypaste lock` does (`Cli/SessionPipe.cs`), and asks whether the shell's allow still stands or for the stage. `Core/Shell/ShellExport.cs` prints what the shell applies, and `HookState.cs` the names-only state the shell keeps between prompts. It never opens the vault.

The app checks the releasing vault's authenticated folder setting before a hook can ask about a file. It checks again before releasing a stage and whenever the terminal asks whether a grant still holds (`Ownership/SessionAuthority.Shell.cs`). A sealed file's grant also covers the releasing vault, canonical folder and verified text. Earlier shell requests naming the project directly in the attached vault honor the same setting for that folder and project. Their grants distinguish a linked folder from an unlinked request. An explicit run keeps its own checks. `FolderAllowances` signs all [folder settings](files.md) together under the existing home identity and vault counter. A switch change advances that counter. Updating only a verified copy preserves the choice and count.

### Other verbs

- `keypaste lock` and `keypaste doctor` attach to the owner as the bridge does. `lock` first asks the endpoint the app listens on for a locked vault (`Core/Ownership/LockedAppEndpoint.cs`) to end an unlock of it under way. `doctor` (`Core/Health/`) opens no vault and writes nothing.
- `keypaste` alone reports status and starts nothing (`Commands/StatusCommand.cs`).
- `keypaste update` (`Commands/UpdateCommand.cs`) asks the feed once through `Core/Updates/LatestRelease.cs` and names `Core/Install/InstallRoute.cs`'s route and command; it installs nothing, and the CLI's `BannedSymbols.txt` keeps the feed and the updater out of every other file.
- `keypaste share` seals one field and uploads the ciphertext to api.keypaste.com's `/v1/share`, with the keypaste account's token, which `Core/Online/AccountStore.cs` keeps and which no other endpoint is sent. While the app holds the vault, a terminal's `share`, `share revoke` and `share open --add` are edits the app asks about: `Editing/ShareTarget.cs` finds the item for both front ends, and the app makes and ends links through `SessionServerOptions.Shares`, which `Desktop/Session/SessionHost.cs` builds, saving through `WriteEdit` (`Ownership/SessionEditor.Shares.cs`, `Editing/TerminalEdits.Shares.cs`). The app's receive sheet and `keypaste share open` send that token when they open a link on keypaste.com, after saying so, so the link's sender sees who opened it (`Core/Online/ShareOpening.cs`). `keypaste account` signs in by an emailed link and polls `/v1/account/login/<id>/poll` for the token. Both ask for the terms of use first unless `app.toml` records them agreed to (`Cli/OnlineTerms.cs`).

## Request paths

A credential request:

1. `Mcp/Tools/RequestCredentialTool.cs` → `Mcp/BridgeVaults.cs` picks the vault.
2. `Mcp/ApproverConnection.cs` → `Core/Ipc/ApproverClient.cs` → pipe → `Core/Ipc/ApproverListener.cs`.
3. `SessionAuthority` refuses a request not from its current session.
4. `Core/Approval/ApproverHandler.cs` checks exposure and rules, asks the person if needed, then reads one field.
5. `SessionAuthority` records the line, or refuses the release.

A save takes the same path to `Core/Ownership/SessionSaver.cs` (`Core/Editing/ValueSaves.cs`); a value the agent supplies is put to the person through the gate's `SuppliedValuePrompt` in `SessionSaver.Supplied.cs`, and the field's origin is kept by `Vault.MarkSuppliedBy` (`Internal/KeePassInterop.TypedFor.cs`). A request for a value goes to `Ownership/SessionAuthority.Values.cs`: a held one becomes a credential request; a missing one is decided by `Approval/ValueRequestRules.cs` and asked by `Ownership/SessionValues.cs` through the gate's `ValuePrompt` and `StageReuseOffer`, a Use once value held in `Approval/OneUseValue.cs`'s `OneUseValues` until the agent's run (`DecideRunAsync`) takes it. A run's or the hook's set that lacks only some variables (`EnvResolved.Missing`) asks the same way before it is released; `keypaste run` with no app asks in its terminal through `Cli/TerminalValuePrompt.cs`. A variable two items in a stage hold with different values settles in `EnvResolution.Settle`, by equal values or the pick a project's record keeps (`ProjectRecords.Pick`); one nobody picked (`EnvResolved.Clashes`) is asked through the gate's `ClashPrompt` by `Ownership/SessionAuthority.Clashes.cs` and `SessionValues.Clashes.cs`, for an agent's run, `keypaste run` and the hook alike. An item change goes to `Core/Ownership/SessionItemChanger.cs` (`Core/Editing/ItemChanges.cs`).

A browser request:

1. Extension → browser → `keypaste` → `Browser/Relay.cs` opens the box and checks the nonce.
2. `Core/Ipc/BrowserLink.cs` → pipe → `SessionAuthority`, which admits only a browser attachment to its current session.
3. `Core/Ownership/SessionBrowsers.cs` decides, bound to the proven pairing.
4. The relay seals the reply.

`SessionAuthority.IssueLaunch` (`Core/Approval/LaunchPasses.cs`), `Core/Ownership/LaunchEndpoint.cs` and `SessionAuthority.RecordAppRun` served the app's own Run, which it no longer has; nothing in the app calls them.

## Where each concern lives

### Core

Paths are in `src/Keypaste.Core/`.

| Concern | Files |
|---|---|
| Open, save, items, fields, history, Trash; a whole item's edit as one revision | `Vault.cs`, `VaultEntry.cs`, `EntryField.cs`, `ItemEdit.cs`, `FieldNameRules.cs`, `EntryName.cs`, `EntryHandle.cs`, `EntryRevision.cs`, `RecycledEntry.cs`, `RecycledItem.cs` |
| A feature's upkeep of its own records at each open and save, which the feature attaches after the open (`Vault.AddOnOpen`, `AddBeforeEachWrite`, `VaultUpkeep.cs`; projects' in `Projects/ProjectUpkeep.cs`, which the app, the command line, `VaultCreation` and `VaultBackups` attach), so the vault calls no feature above it | `Vault.cs`, `VaultUpkeep.cs` |
| A field's type, how it shows and what a new one starts as, and the item's field order, kept in the item's CustomData as `keypaste.fields` | `FieldType.cs`, `Internal/KeePassInterop.FieldLayout.cs` |
| Every shape earlier releases wrote and the one step that converts it: the vault's format version (`VaultFormat.cs`), the upgrade at each unlock in the app, each reload and merge of another program's save, and each open by a command that can write (`VaultUpgrade.cs`, `Internal/KeePassInterop.Upgrades.cs`), its notice, the `.env` items of keypaste 1.0.2 it splits into one item per variable (`HomeItems.cs`), retired type tokens and `agents.toml`'s earlier form | `Upgrades/` |
| Organize, search, an agent's search, linked items | `VaultOrganization.cs`, `VaultNameRules.cs`, `VaultSearch.cs`, `SearchMatcher.cs`, `AccessIndex.cs`, `IndexedEntry.cs`, `FieldReferences.cs` |
| Attachments (5 MiB cap) | `EntryAttachment.cs`, `Internal/KeePassInterop.Attachments.cs` |
| A terminal's edit to items | `Requests/TerminalEdit.cs`, `Editing/TerminalEdits.cs`, `Ownership/SessionEditor.cs`, `VaultCheckpoint.cs`; an attachment's file, sent ahead in parts and held per connection until its edit, in `Editing/TerminalEdits.Attachments.cs`, `Ipc/ApproverProtocol.Attachments.cs`, `Ownership/AttachmentStaging.cs` and `Ownership/SessionAuthority.Attachments.cs` |
| An agent's save or item change | `Editing/`, `Requests/SaveRequestRules.cs`, `Requests/ItemChangeRules.cs`, `Ownership/SessionSaver.cs`, `Ownership/SessionItemChanger.cs` |
| Recommendations | `Recommendations/`, `Internal/KeePassInterop.Recommendations.cs` |
| Creation, unlock factors, access changes | `VaultCreation.cs`, `VaultKeyfile.cs`, `VaultAccess.cs`, `VaultLocation.cs`, `HardwareKeys/` |
| Backups, restore, export, every vault file write | `VaultBackups.cs`, `Internal/VaultFiles.cs` |
| Merging another program's save; sync conflicted copies | `VaultMerge.cs`, `Internal/KeePassInterop.Merge.cs`, `Ownership/VaultFileWatch.cs`, `ConflictedCopies.cs` |
| The KDBX boundary; what it writes and reads is listed in [kdbx.md](kdbx.md) | `Internal/KeePassInterop.cs` and `KeePassInterop.<Concern>.cs` |
| Every time the vault stamps, from the clock it is opened or created with (`Vault.Clock`, the system's outside tests): its objects' times and deletion records, its backups' names and the waits between save attempts | `Internal/KeePassInterop.Times.cs`, `Vault.cs` |
| Key derivation | `Internal/NativeArgon2.cs`, `KdbxFormat.cs`, `VaultKeyDerivation.cs` |
| Env sets and dotenv: which fields are variables (`EnvConvention.IsVariableField`: capitals on any item, any shell name on the item titled with it), where a new key goes (`EnvStore.Plan`: its own item in `env/<project>`, typed), a paste's preview (`EnvPastePlan.cs`), Copy as .env (`EnvDotEnvCopy.cs`) | `EnvConvention.cs`, `EnvStore.cs`, `EnvResolution.cs`, `EnvImport.cs`, `DotEnv.cs`, `DotEnvWriter.cs` |
| Project tags, `env:<project>[:<stage>]`, and which items are a variable's own (`Vault.ReadVariableItems`), which the app's All items leaves out | `TagRules.cs`, `ProjectTag.cs`, `ProjectCatalog.cs`, `VariableItem.cs` |
| Stages, matrix, diffs | `EnvProfileNames.cs`, `EnvMatrix.cs`, `EnvDiff.cs` |
| `kp://` references | `KpReference.cs`, `EnvReferenceFile.cs`, `EnvReferenceResolution.cs` |
| Reference fields: a whole-value `{REF:}` or `kp:///` item reference, followed to its source | `FieldReferences.cs`, `FollowedReference.cs`, `Internal/KeePassInterop.References.cs` |
| A folder's sealed `.env.keypaste`: its seal (`EnvSeal.cs`), its frame read before verification (`SealedEnvFile.cs`), its lines after (`VerifiedEnvFile.cs`), a file the person names with `--env-file` (`NamedEnvFile.cs`), the project's seal key (`ProjectSealKey.cs`) and what rotating it seals again (`SealKeyRotation.cs`), writing one (`FolderSeal.cs`), which file a folder uses (`EnvFileDiscovery.cs`), whether a folder is still the one chosen (`FolderIdentity.cs`) and this computer's Yes per folder (`FolderAllowances.cs`) | `Projects/` |
| KeePass placeholders such as `{PASSWORD}` | `KeePassPlaceholders.cs`, `PlaceholderFill.cs` |
| Auto-Type planning (nothing here types) | `AutoType/` |
| keypaste's hidden groups and the names its records are known by there | `ReservedGroups.cs` |
| One-time codes | `Totp/` |
| keypaste's online services, which share the account's token and terms: share links, making them and opening one received (`Share*.cs`, `ShareOpening.cs`), and the keypaste account links need, with `account.json`, its client, signing in and the sign-ins waiting on their link (`Account*.cs`, `PendingSignIns.cs`) | `Online/` |
| A web address's origin and site, from Mozilla's Public Suffix List (`PublicSuffixList.cs`), and why one is refused, for browser fill, an agent's search, recommendations and site password rules | `Web/` |
| Browser fill: manifests, pairings, login matching | `Browser/` |
| Setting browsers up: each browser's manifest (`BrowserHosts.cs`), the extension found in its profiles (`ExtensionPresence.cs`) and `browser-hosts.toml` (`BrowserHostChoices.cs`), which the app checks at start and every 30 seconds (`Desktop/Session/BrowserHostWatch.cs`) and `keypaste browser on --found` once | `Browser/` |
| Crash reports: scrubber, outbox, sender | `CrashReports/` |
| The terms of use for keypaste's online services and their one agreement in `app.toml`, which the app and the CLI both ask for | `Terms/` |
| Import | `Import/`, `Internal/KeePassInterop.Import.cs` |
| Starting a program with a stage's variables, a File variable served from memory (`ServedFiles.cs`: `MemoryFile.cs` on Linux, `FifoFile.cs` on macOS, `PipeFile.cs` on Windows) | `Launch/` |
| The shell hook: each shell's script and install line, quoting a value for each shell, refused names, and the names-only state a shell keeps | `Shell/ShellScripts.cs`, `Shell/ShellExport.cs`, `Shell/HookState.cs` |
| A project's folder file and this computer's allows (see above), its `.env` against the stage (`FolderEnvScan.cs`), Move into keypaste (`FolderAdoption.cs`), the originals 1.0.1 and 1.0.2 kept in the vault, which only expire (`ImportRecords.cs`), `.gitignore` (`GitIgnore.cs`), and each project's IDs, kept through renames and matched back at unlock (`ProjectRecord.cs`, `Internal/KeePassInterop.ProjectRecords.cs`) | `Projects/` |
| Password and passphrase generation | `PasswordGenerator.cs`, `PassphraseRecipe.cs`, `WordList.cs` |
| Secret input and display | `SecretBuffer.cs`, `SecretInput.cs`, `DisplayTextSanitizer.cs`, `EntryNameSanitizer.cs`, `Clipboard/` |
| What an agent may name | `EntryExposure.cs` |
| Each request's record, its limits and its checks, and a terminal's edit actions and their results, below the codec that sends them (Ipc), the approval that decides on them, the lines that record them (AuditRecords) and the sessions that answer them (Ownership) | `Requests/` |
| Approval and release | `Approval/` |
| The pipe protocol and caller identity: the wire version, kind names, words and limits every frame reads (`ApproverWire.cs`), the frames (`ApproverJsonContext.cs`) and the codec above them (`ApproverProtocol*.cs`) | `Ipc/`, `Approval/RequesterIdentity.cs` |
| Which app has a vault open, sessions, owner endpoints; starting the app installed beside a requester (`ClosedApp.cs`) | `Ownership/` |
| Agent rules (`agents/<vault>.toml`): rules by field type, for Every agent or one agent, this vault and a project (`TypeRule.cs`, `AgentRules.cs`) | `Agents/` |
| Access sentences, which will replace those rules and decide nothing yet: what one says (`AccessSentence.cs`, `AccessSentences.cs`), where its project, stage, folder or item is in the open vault (`AccessMap.cs`), which one decides (`LinkedAccess.cs`), and what today's settings leave behind (`AccessConversion.cs`) | `Agents/` |
| Where keypaste keeps a machine's state (`KEYPASTE_HOME`, each file's name and path) and the one name every process gives a vault, from which its pipes are named (`VaultIdentity.cs`), and a path as every front end writes it, the home folder as `~` (`HomeFolder.cs`) | `Home/` |
| Audit log, the tool names its lines carry (`AuditTools.cs`), and every write under `~/.keypaste` | `Audit/`, `Ownership/AuditSigning.cs`, `HomeFiles.cs` |
| Each request's audit line, built in one place for every process that records one, above the request types and below their callers (`RequestRecords.cs`, `BrowserAct.cs`) | `AuditRecords/` |
| `recent.toml`, `app.toml`, the local account | `Recent/`, `Settings/` |
| Opening at login, and Linux's `keypaste:` link handler | `Login/` |
| `keypaste` on a terminal's PATH | `Linking/` |
| Removing what keypaste added to this computer: AI tools, browser manifests, the terminal link, Open at login and Linux's `keypaste:` link handler, for the app's Help › Uninstall keypaste… and `keypaste uninstall` | `Removal/ComputerRemoval.cs` |
| Removing keypaste itself once it has quit, by the way it was installed, and then its files in `~/.keypaste` (`AppRemoval.cs`), which of the names there are keypaste's (`HomeContents.cs`), and Windows' record of the installer (`WindowsInstallerRecord.cs`) | `Removal/` |
| Connecting AI tools | `Clients/` |
| `keypaste doctor` checks | `Health/` |
| Last used and release ledger | `Activity/` |
| Running a program and capturing output, and keeping its children inside it (`ChildContainment.cs`) | `Processes/` |
| The desktop's updates: `latest.json`'s feed (`LatestRelease.cs`), the client pinned to dl.keypaste.com, the checksum, each platform's signature checks and swap (T-67); and Move to Applications (`MoveToApplications.cs`) | `Updates/` |
| Where and how keypaste is installed, which Updates, Linking, Clients, Login, Removal, Ownership and Ipc all read: how a copy was installed, which decides who updates and removes it, for the app and `keypaste update` alike (`InstallRoute.cs`), the self-updatable copy (`UpdateTarget.cs`), the command's file name (`CliProgram.cs`), a Mac copy's disk image or translocation (`MacAppLocation.cs`), the app beside a requester and starting it (`InstalledApp.cs`, `WindowsAppStart.cs`), and the mark an uninstall leaves (`UninstalledMark.cs`) | `Install/` |

### Front ends

| Concern | Files |
|---|---|
| CLI verbs, one class each | `Cli/Commands/` |
| A terminal's copy and its clear: one `IClipboard` a system, deciding by Core's `ClipboardClear` | `Cli/Clipboard/` |
| Verb tree, dispatch | `Cli/CliApp.cs` |
| Exit codes, the numbers scripts branch on | `Cli/ExitCode.cs` |
| Resolving the vault | `Cli/VaultLocator.cs` |
| Prompts, opening a vault, edits through the owner | `Cli/VaultSession.cs`, `Cli/OwnerEdit.cs`, `Cli/OwnerFile.cs` |
| Styling and `--json`, a write's object included | `Cli/Styling/`, `Cli/Output/CliJson.cs`, `Cli/Output/EditJson.cs` |
| Desktop screens and view models | `Desktop/ViewModels/`, `Desktop/Views/`; signing in is `AccountSignInViewModel` in Share… and Settings › Account |
| A field's row: its value with copy and reveal icons (`Controls/CopyableValue.cs`), a plain value's selection (`Controls/SelectableValueText.cs`), a hidden one drawn (`Controls/RevealedValue.cs`), a long value's first lines and Show all around either (`Controls/FoldedLines.cs`), a secret's lines placed without keeping its text (`Controls/WrappedLines.cs`); an item edited in place in `Views/Items/EntriesView.axaml` (`ViewModels/Items/EditedFieldRow.cs`), a project's variable in its row (`EnvVariableRow.cs`); `FieldRow`, `FieldCell`, `HoverActions` and `TagChip` in `Theme/Parts/` | `Desktop/Controls/`, `Desktop/ViewModels/` |
| What the controls ask of whatever they show, so view models implement it and controls consume it without knowing each other: a revealed value (`IRevealSource.cs`), a masked input's keys (`ISecretSink.cs`), a counted copy (`ICountsCopies.cs`); and what both read: an item's kind (`EntryKind.cs`), a variable's name as typed (`EnvNameTyping.cs`) and the usernames offered (`UsernameSuggestions.cs`); and the buffer behind every field a secret is typed into, which forms of several features share (`SecretField.cs`, a form's own in `FormSecret.cs`), with what reveals it (`SecretFieldReveal.cs`, `TypedReveal.cs`) and its character boundaries (`SecretText.cs`) | `Desktop/Presentation/` |
| The prompt windows' presenter: each request's view model and window, one at a time on one screen for every vault (`WindowApprovalChannel.cs`, `SharedPromptScreen.cs`) | `Desktop/Prompts/` |
| The menu model the views and the root share: entries and commands (`AppMenuEntry.cs`), the bar, flyout and context menus built from them (`AppMenu.cs`), and what the shell asks of a row's menu (`IShellMenus.cs`, which `AppCommands.cs` implements) | `Desktop/Controls/` |
| The system and UI-thread helpers lower layers use: the UI thread (`UiThread.cs`), reduced motion and the contrast ratio (`ReducedMotion.cs`, `ContrastRatio.cs`), the system the app draws itself for, which a drawing can set (`DrawnSystem.cs`), and every shortcut's text, which follows it (`ShortcutText.cs`), the locks on sleep and with the screen (`AwayLock.cs`, over `ISystemAway.cs`), the thread a screen was built on (`WindowThread.cs`), the interface's zoom (`InterfaceZoom.cs`) and the files in a drag (`FileDragData.cs`); and what stands behind `Session/`'s seams on the real system: the file pickers (`StorageProviderPicker.cs`, with macOS's own panel for a `.env` in `MacDotEnvPanel.cs`) and the one launcher of web addresses (`PlatformWebLauncher.cs`, `OpenerProcess.cs`) | `Desktop/Platform/` |
| The app's own settings over `app.toml` | `Desktop/Preferences/DesktopPreferences.cs` |
| Composition: starting the app, its window, its commands, tray and Dock | `Desktop/App.axaml.cs`, `Desktop/Program.cs` and the other files in `Desktop/` |
| Design tokens, styles, icons; the layers in [Desktop UI](#desktop-ui) | `Desktop/Theme/` |
| Labels (`Strings.resx`, generated by `scripts/generate-strings.py`) and the one place a label is formatted (`UseText.cs`), where each sentence round a count takes its one-form or its other form from a pair of labels, as `UseTextTests` checks at 0, 1 and 2 | `Desktop/Resources/` |
| Culture and ICU | `Desktop/Globalization/` |
| System notifications | `Desktop/Notifications/` |
| YubiKeys | `Desktop/HardwareKeys/YubiKeyHardware.cs` |
| Desktop targets (Windows, and Linux and macOS) | `Desktop/Keypaste.Desktop.csproj` |
| Extension: native messaging, NaCl, pairing | `extension/src/background/` |
| Extension: field icon and fill | `extension/src/content/` |
| Extension builds and their keys | `extension/build.js`, `extension/keys/` |

## Desktop UI

The desktop app's look is built in layers, each depending only on the ones below it, so a value is set once and every screen that shows a part shows the same part.

| Layer | What it holds | Where |
|---|---|---|
| Primitive tokens | Raw values: the palette's colours, named by hue and lightness, and the bundled font files | `Desktop/Theme/Tokens/Primitives.axaml`, `Desktop/Assets/Fonts/` |
| Semantic tokens | What a value is for: surface, ink, muted text, accent, focus ring, line, the spacing and type scales; Fluent's own keys mapped onto the palette | `Desktop/Theme/Tokens/Tokens.axaml`, as `Kp…` resources, and `Fluent.axaml` |
| Base control themes | Built-in controls (Button, TextBox, ListBox, ToggleSwitch…) with variants as style classes (`primary`, `ghost`, `danger`) and states as pseudo-classes (`:pointerover`, `:pressed`, `:focus-visible`, `:disabled`); a list's rows as item container themes (`SidebarRow`, `ItemRow`) | `Desktop/Theme/Controls/` |
| Parts | Lookless `TemplatedControl`s for what no built-in control is, such as a field row or the secret editor, each with its `ControlTheme` | `Desktop/Controls/`, their themes in `Desktop/Theme/Parts/` |
| Patterns | Parts composed the same way on several screens, only where that repeats, as classes on a part (`Border.title-bar`, `Grid.item-row`) | `Desktop/Theme/Patterns/` |
| Icons | The icon library's drawings, the marks and what each kind and field type draws (`icon-meanings.json`) | `Desktop/Theme/Icons/` |
| Views | Windows and user controls that lay out parts and bind them, and style nothing | `Desktop/Views/<Feature>/` |
| View models | State and commands, with no visual type | `Desktop/ViewModels/<Feature>/` |

`App.axaml` merges the palette, then the semantic tokens, then the control themes and styles, in that order. Only semantic tokens are referenced above the token files. A pattern can resolve a fixed size, inset, radius or font weight once with `StaticResource`. Keep theme variants and values that can change at runtime on `DynamicResource` so existing controls follow changes.

**Folders.** Theme holds one folder per layer: `Tokens/`, `Controls/`, `Parts/`, `Icons/` and `Patterns/`. Views and view models sit in one folder per feature, the same in both layers and in their tests: `Shell` (the window, title bar, sidebar, the frame Settings and Security draw their places in, strips, notices and the app's updates), `Vaults` (lock, unlock, create, restore; plural, since a `Vault` namespace would hide Core's `Vault` type), `Items` (the list, the item pane, fields, new item, field types and Trash, which lists deleted items), `Search`, `Generator`, `Settings`, `Security`, `Agents`, `Cards` (prompt and approval windows, tray), `Sheets` (import, export, share, About, terms of use and Uninstall keypaste…), `Projects` and `Suggestions`. Each namespace matches its folder, as `Keypaste.Desktop.Views.Items`, and a file in a feature folder holds one type named as the file; partial classes split by concern keep the type's name first (`ShellViewModel.Sidebar.cs`). Nothing sits directly in `Views/` or `ViewModels/`, the app's or the tests': a test of what several features share, such as every place's keyboard or menus, sits in `Shell`, and one of a built-in control's look in the tests' `Controls/`. What several features share and is neither a view nor a view model goes to the layer it serves, such as `Presentation/` or `Platform/`.

**Held by tests** (`Level=Rules`):

- `UiLayersTests`: a raw colour appears only in the palette (`Primitives.axaml`), and `Tokens.axaml` and `Fluent.axaml` write one only in a shadow; only those two read the palette's keys; a style or a `ControlTheme`, in markup or in C#, is written only in `Theme/`; the code in `ViewModels/` and `Presentation/` names nothing from Avalonia or from `Views/`, `Controls/` or `Theme/`; and `Theme/` names no view and no view model, so it reaches a view's part by its class.
- `ThemeLiteralsTests`: every colour, font, size, space, line and opacity in `Views/`, `Theme/Controls/`, `Theme/Parts/` and `Theme/Patterns/`, and in the app's C#, is a token. What holds no design value is written where it is used: nothing (`0`, `Transparent`) and a size left to the layout (`Auto`, a star share, `NaN`, `Infinity`). In C# it finds a number, weight or colour given to a design property, and a length kept in a field; a size worked out as the app runs isn't a literal.
- `DesignScaleTests`: the type sizes, spacing, radii and icon sizes the app reads, a token by the value it holds, are on the design's scales, and each token off them, or holding a negative margin, is named with its reason.
- `FolderLayoutTests`: Theme holds only its layer folders; `Views/`, `ViewModels/` and their tests hold the same feature folders, each an agreed feature, and no file outside them; each namespace in the app and its tests matches its folder; and a file in a feature folder holds one type named as the file.
- `ComponentTaxonomyTests`: each part of the component sheet names the design taxonomy's values (DX IDs) it draws, or why it has none yet.

**Where the code stands.** The palette (`Tokens/Primitives.axaml`) is apart from the semantic tokens, and only the token files read it. The built-in controls have their default `ControlTheme`s in `Theme/Controls/` (`Buttons.axaml`, `Inputs.axaml`, `Lists.axaml`, `Menus.axaml`) with variants as classes and states as pseudo-classes. In `Inputs.axaml`, `TextBox`, `MaskedInput` and `ComboBox` share the `field` variant. It draws a hairline at rest, the edit line with focus and the danger line on `:error` through Avalonia’s `DataValidationErrors`. In-place editors leave the line to their field cell or row. A dropdown uses that field or a `quiet` choice in a row. Choices that run a command use a menu button. Both show a check next to the held value, so a pending confirmation leaves the old choice marked. The button theme draws links, the title bar's `ghost` actions, `quiet` table values, the small icon targets in search and the fixed-height `answer` buttons on request cards. A refusal combines `danger` with `secondary` to keep the ordinary button fill. A destructive confirmation takes the full danger tint. The disabled ring sits inside each button so its neighbours stay in place. Menu items and the buttons for search suggestions and field choices share row styles in `Menus.axaml`. Its `popover` frame surrounds both a flyout and a popup that keeps the keyboard in an editor. Lists choose item container themes. `OptionRow` and `RadioRow` keep the native list selection and keyboard navigation. A single choice outside a list uses a `RadioButton` with the `radio-row` class. `LineRow` gives single-line lists their spacing and heading state. `PlaceRow` and `ItemRow` specialize it for grouped places and foldable sections. `LineRow` and `TrailingRuleRow` share a template with a `Separator` outside the selection fill. History and the Activity log use the trailing rule. A `BoxedTable` draws its ring over the rows. A `FieldRow` uses the same name column for a boxed fact and an item field. A fact adds the table padding and gap. An item field counts its cell inset inside that column so its value stays in place while editing. Narrow sheets use shorter labels. `HoverActions` shows a row’s actions on hover or focus. Its tight state leaves the icons and their names in place when the words would crowd the value. The field cell reserves the same space for every secret, even while revealed. The project variable picker uses the same fit check for its selected label. A floating report uses `ToastBox` for its message, optional details, countdown, action and dismissal. The window clears a withdrawn report from its live text if it still holds that announcement. The sheet-box, toast, key hint, drop cue and search field are parts (`SheetBox`, `ToastBox`, `KeyHint`, `DropCue`, `SearchField`, every search box in the app), a field cell sets its own `:error`, icons take a tone class instead of a colour and a size class instead of a number, and the shell's, Items' list's, new item's, the generator's, prompts', item sheet's and the sheets' patterns are in `Theme/Patterns/`, their sizes and spacing tokens named for the part they size. Still styles: the surfaces still drawn as a `Border` with a class (`strip`, `dot`), and states views still bind as classes on built-in controls (`busy`, `arming`).

**Keyboard focus.** The button theme binds the focus ring to the control’s corner radius. A row draws one line inside the shape its selection fills, and a field row on the pane reaches 12 past each side with its fill. Search reserves room for its Tab ring and draws the edit line on the field. A masked input or an item row draws the line under the whole field. The keyboard walk checks for a visible line and a change in the field or its editor.

**Empty panes and rows.** `EmptyState` centres a message and its actions in a pane. Use `raised` for a list that leaves more room below the message, `unselected` for the prompt to choose an item and `table` for an instruction and optional link in a row.

**Forms and notices.** `Card` frames an inline form. Approval windows and sheets keep their own frames. `Note` holds the explanation, warning or refusal, with an inset ring for warnings and agent notices. Each view supplies the words and any actions.

**Item and place icons.** `IconTile` draws the icon in a list row, header or finding. The item list, the open item and Findings use the icon of the item's kind, which findings look up by the entry UUID. In the list and the open item, the icon of the item's website takes its place where the icon library has one. `Desktop/SiteIcons.cs` asks for the sites of the rows on screen while a vault is open, and keeps the answers in memory until any vault locks, since a file of them would list the person's websites. `Core/Web/IconSite.cs` decides what may be asked for: a name registered on the internet, never a full address, a subdomain, a private name or an IP address. The answer is path data, which `Core/SiteIcons/IconPath.cs` parses under hard limits and the app draws as a shape, so no picture is decoded. It sends at most 200 requests in a minute, under the library's own limit. `App.SiteIconsFor` gives the app the library, and only `Program` sets it, so a test or a picture of the app asks nothing (`InternetAccessRulesTests`). A reused password keeps the key symbol for its group. Each login in the group shows its own icon. The app never opens or shows an icon stored in a vault. Core keeps those icons byte for byte, and `VaultStoredIconTests` holds that. `BannedSymbols.txt` bans opening a picture from code, except in `AppTray` and `WindowBackdrop`. Their pictures, and the window icons set in markup, ship in the app; `PictureMarkupTests` finds any other picture in markup. The generated service catalog is excluded from the desktop build.

**Tags.** `TagChip` draws a tag, a request key, an outlined warning or a field type's “guessed” label. `TagEditor` wraps the removable chips and the input in an item's Tags row, open in Edit. Return adds what the input holds, with its suggestions open or closed; a fresh Backspace in the empty input removes the last tag, and the app's Undo brings removed tags back while the keyboard is there. The item-tag style uses body text at 24 px high in the item and in Edit. Smaller labels keep their own type size and height. Edit supplies the draft, suggestions and commands. `EntryTagChip` in `Presentation/` keeps the original tag for removal and makes the visible and spoken names safe to show.

**Item fields.** The item pane passes its fixed fields (`BuiltInField`) and its template and custom fields (`EntryFieldRow`) to `Views/Items/ItemFieldTemplate.cs`. Both implement the row model `ItemField`. The template builds the cell for the displayed type in `EntriesView.axaml`. Username takes Text, Website takes URL, Password takes Secret and Notes takes Note. Plain values use selectable text. Secrets give `RevealedValue` a source for inline reveal. Built-in Notes and named Notes share one cell: selectable text while the note is readable, `RevealedValue` once it is hidden, when the text control holds nothing. `FieldTypes.StartsHidden` in Core decides which, from the item's `keypaste.hidden-notes` custom data, a JSON list of the hidden notes' names. That mark is for the screen, so nothing that releases a value reads it, and a mark this version can't read hides every note of the item and is written back unchanged. The generator preview uses `SelectableReveal` to highlight a range without exposing text to automation. `SecretEditor` applies edits to the selected range in the zeroing buffer. The saved item alone supplies a whole-value Copy command for visible password and Secret editors. Both kinds of one-time code use the computed code and countdown. A field keeps its own commands and editor, so a preset retains its label, a custom field can change its name and type, and a standard field keeps its copy and placeholder rules. A name error replaces the edit line across its row and appears underneath. A failed vault save stays with the item.

**Desktop logos.** `scripts/brand-outlines.py` converts the three SVGs in `assets/brand/desktop/` into `Theme/Icons/BrandOutlines.axaml`. Each canvas sets its own size. The combined logo keeps the symbol and lettering together, and the theme supplies the mark ink and accent. Platform icons use their own source, `assets/brand/iris.svg`.

**Adding a part or a variant.**

- A value: add a semantic token to `Tokens.axaml`, which reads its colour from `Primitives.axaml`; never write the value in a theme, a view or C#, which reads it with `Token.Of`. Reuse a token only where it means the same, and name a new one for what it is for, not for its number.
- A variant of a built-in control: a style class on its theme in `Theme/`, its states as pseudo-classes.
- A part no control is: a `TemplatedControl` in `Controls/` with its `ControlTheme` in `Theme/Parts/`, its states as pseudo-classes the control sets.
- A list beside a detail pane uses a `ListDetail`. `ShellView` sizes its list and the labelled sidebar together as the window narrows. `ListDetail` decides when the detail takes the list's place.
- A list's rows: an item container theme in `Theme/Controls/Lists.axaml`, set by the list's class, its content's parts as classes in `Theme/Patterns/`.
- A menu built from a list: its rows implement `Presentation/IMenuChoice.cs`, and the menu takes one of the item themes in `Theme/Controls/Menus.axaml` (`CommandItem`, `IconCommandItem`, `ChoiceCommandItem`, `SortChoiceItem`).
- A sheet over a place: a `ctl:WindowSheet` holding a `ctl:SheetBox.sheet`, so it shows over the whole window, in the panel the shell marks `WindowSheet.HostsSheets`, whatever part of the window the view fills; a binding inside it reaches the view by name (`#Name`).
- A sheet in its own window uses `SheetWindow` and `SheetBox.windowed`. The window handles activation and dragging. The sheet fits the working area at the chosen zoom and scrolls the body to keep its actions in view. `LegalTextWindow` reads the terms, the privacy notice and the licences, which `Desktop/Terms/LegalText.cs` takes from the repository's own files built into the app. A sample that omits them and draws a sheet over the main window cannot represent the separate window.
- A sheet hosted directly in the shell can use a `ctl:SheetBackdrop` with the `backdrop` class. Its view is built on first open so closed sheets cost no view setup at unlock. The view stays attached and its binding follows the current sheet, including when it closes.
- In a view: use the part and bind it; set no colour, font, size or spacing.
- Then draw it on the component sheet (`tests/…/Rendering/ComponentSheet.cs`) under the ID its drawing has, with its DX IDs, built as its screens build it, in the frame and with the patterns they give it, so a part that drifts from its drawing fails there.

**The visual gate.** The design's drawings are compared with the app state by state and part by part, each under a stable ID. `Rendering/StateExport.cs` writes each drawn state the app can show to `<id>.png`, and each shared part from `ComponentSheet.cs`. Given the list of drawn states (`KEYPASTE_STATES`), one seeder (`ScreenDrawing.DesignSample.cs`) fills a served vault from each state's own `sample` in that list (sidebar, list rows, item, fields, Details, agents' releases) and shows what the sample marks (the item chosen, a field hovered or edited, a search typed); it lists every state whose page it can't show yet as missing, with the reason, and never substitutes another frame. For a custom value explicitly shown as plain text, the seeder writes Text when the sample supplies no type. An open note sample must identify a single masked Note by its type and the sheet’s title. The seeder presses Open on that field to draw the sample’s lines. For a single window inside a larger page, the seeder uses the listed `window` size. The gate compares that frame with its `app` box, measuring system controls and text positions from the window’s top left. An icon rail can use the hidden names of an otherwise identical sample on the same page only when the matching sidebars agree. A menu the sample draws open is opened from the window's button whose rows its lines name, and, since a menu is a window of its own, drawn over the frame where it stands, its words written with the frame's. A sheet the sample draws, Share's, a received link's, a KeePass file's import or an export's import done, is opened by walking the app's own flow to the step whose buttons the drawing names (`ScreenDrawing.SheetSample.cs`), and a toast by doing what leaves it: moving the item it names to Trash, deleting the field it names, or copying it. A page of request cards over the desk is drawn by the card window each card's kind of request opens, read from its head's words, standing where the drawing places it on a frame of the drawing's size. The list gives such a state the boxes the app draws (`app`): the cards, and keypaste's icon with its count of requests waiting. The gate takes everything outside them, the desk, the rest of the menu bar and other apps' windows, from the drawing, and also scores the boxes the built cards take (`<id>.boxes`), so a card drawn larger than its box is a difference; where the card stands on the screen is not compared. `scripts/visual-diff.py` scores each ID against its drawing with a contrast diff and puts each region that differs in one class, taking from the drawing what the system draws for `--platform` (the list's masks). A region is text when both hold the same glyphs in the same place, differing only in weight, since Skia draws text heavier than a browser: each few pixels along it line up within 2 px leaving almost no pixel full ink in one and background in the other. A region is an offset when the same shape moved 2 px at most, sub-pixel rounding included. Any other region is real: an element on one side only, another colour, another size or a move of more than 2 px. Since pixels can't tell every changed character from a heavier stroke, or a short label one size off from a heavier one, each frame's text as the app holds it is written beside it (`<id>.text`, from `Rendering/ShownText.cs`, one run a line with its font size, a hidden value as its dots and never its characters) and its words are compared with the runs the list gives the state, and each run the list places is compared with the frame's run of the same words in the same place (within 16 px across and 12 down) for the size the drawing computes for it (`runs`, within a quarter pixel), so a label one size off fails though the same word stands elsewhere at the right size; a run the frame has moved beyond that window, split or joined is skipped by the size check and left to the words and the pixels; a masked value is measured at its own size. A state's words and sizes are checked only when its `.text` file exists; a frame drawn without one is scored by its pixels alone. A state or a part passes when it has no real region and no changed word or size, since text and offsets are rendering noise. That every value comes from the design's tokens and parts is checked by `UiLayersTests` and `ThemeLiteralsTests`, not by the diff. `Rendering/StateChecks.cs` draws, in every run, the states whose drawings use only public sample names (`Rendering/drawn-states.json`, a copy of the list's entries for them) and the groups drawn by hand (`Rendering/DrawnStates.cs`, the vault screens) at twice the pixels, at 1100 and 860 px, at 200% zoom and right to left, and walks each from the keyboard: what is cut off, unlabelled, unnamed or draws no focus fails the run for a state the copy names finished, by its ID, and is a warning for the rest. A drawing a later decision replaced is listed as superseded and isn't gated.

## Tests and gates

| What | Where |
|---|---|
| Tests per project | `tests/Keypaste.<Project>.Tests` |
| Each test class's level | One `Level` trait, `Unit`, `Integration`, `Process`, `UI` or `Rules`, and `Needs` where a script runs it apart ([CONTRIBUTING](../CONTRIBUTING.md#testing)), which `TestLabelRulesTests` holds |
| Local verification | `scripts/verify.sh` or `verify.ps1` ([CONTRIBUTING](../CONTRIBUTING.md#verification)) |
| KeePassXC compatibility | `Keypaste.Core.Tests.KeePassXC`, `scripts/verify-keepassxc-*.sh` |
| Across process boundaries | `Keypaste.Processes.Tests`, and the `Process` classes of the other projects |
| The headless desktop | The `UI` classes of `Keypaste.Desktop.Tests` |
| Shipped processes end to end | `verify-mcp-stdio.sh`, `verify-approval-e2e.sh`, `verify-policy-e2e.sh`, `verify-log-chain.sh`, `verify-run-injection.sh`, `verify-run-signals.sh`, `verify-shell-hook.sh` and `.ps1`, which `verify.sh aot` runs on the NativeAOT binary |
| Real AI tools | `verify-real-tools.sh`, ci's `tools` jobs only |
| Published transcripts | `verify-demo.sh` |
| Extension and browser fill | `verify-extension-load.sh`, `verify-browser-fill.sh` |
| Gate helpers | `scripts/lib/common.sh`, `scripts/lib/kpxc.sh` |
| Test vectors shared with keypaste.com, and the approver bridge's exact frame bytes (`approver-frames.json`) | `tests/vectors/` |

Unshipped helpers the tests and gates drive:

| Helper | Stands in for |
|---|---|
| `AppDriver` | The desktop: one act, a served vault, a clicked prompt, the crash route on loopback, a record of its own network use |
| `FakeMcpClient` | Claude Code, so the connect gate never writes a real client's configuration |
| `FakeBrowser` | keypaste's extension talking to a host |
| `EnvReporter` | The child the run and capture tests start, reporting its environment |
| `TxfContender`, `PoolStarver`, `VaultSaver`, `ClipboardObserver` | Processes particular probes drive |

## Packaging, workflows and services

- `release-targets.json` defines the release targets; the `build-*.sh`, `publish-*.sh`, `sign-windows.sh`, `release-completion.sh` and `require-*.sh` scripts implement [RELEASE](RELEASE.md).
- `packaging/claude-desktop/` is the Claude Desktop extension, a launcher for the installed `keypaste mcp`. Nothing publishes it yet.
- `.github/workflows/` holds `ci.yml` (backend, desktop, extension and packaging), `release.yml`, `update-feed.yml`, `install*.yml`, `upgrade-desktop.yml`, `dco.yml` and `dependency-notices.yml`. [CONTRIBUTING](../CONTRIBUTING.md#ci) says what each covers.
- keypaste.com and the services at `api.keypaste.com` and `share.keypaste.com` live in private repositories. The product builds and releases without them; the shared vectors are the product's, in `tests/vectors/`.
