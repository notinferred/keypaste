using System.Text;
using System.Text.RegularExpressions;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.VisualTree;
using CommunityToolkit.Mvvm.Input;
using Keypaste.Core;
using Keypaste.Core.Approval;
using Keypaste.Core.Internal;
using Keypaste.Core.Requests;
using Keypaste.Core.Terms;
using Keypaste.Core.Tests;
using Keypaste.Core.Tests.HardwareKeys;
using Keypaste.Desktop.Navigation;
using Keypaste.Desktop.Notifications;
using Keypaste.Desktop.Session;
using Keypaste.Desktop.Terms;
using Keypaste.Desktop.Tests.Rendering;
using Keypaste.Desktop.Tests.Views.Agents;
using Keypaste.Desktop.ViewModels.Cards;
using Keypaste.Desktop.ViewModels.Items;
using Keypaste.Desktop.ViewModels.Projects;
using Keypaste.Desktop.ViewModels.Sheets;
using Keypaste.Desktop.ViewModels.Shell;
using Keypaste.Desktop.ViewModels.Vaults;
using Keypaste.Desktop.Views.Cards;
using Keypaste.Desktop.Views.Sheets;
using Keypaste.Desktop.Views.Vaults;
using Xunit;

namespace Keypaste.Desktop.Tests.Session;

/// <summary>
/// What the app shows and a screen reader says holds item, stage, project, allowance, what an agent
/// can see, KeePass database, AI tool, always allow, rule, category and one-time code, never the words those replaced.
/// A program's own environment, the variables it runs with, keeps that word. Nothing says what a key does, such as "Esc closes":
/// the keys work and menus show their shortcuts, but a sentence about a key only takes room.
/// </summary>
/// <remarks>
/// Commands, flags, file names, environment variables, <c>kp://</c> references and backticked names
/// keep their spelling, since a person types them, so they are taken out before looking. The vault's
/// own names hold none of the words, so whatever is found is keypaste's.
/// </remarks>
[Trait("Level", "UI")]
public sealed partial class PlainWordsTests
{
    // Screens never say "trust" (DL-8); an answer names how long it lasts instead.
    // "In session" is an agent's live state, a word of DICTIONARY's own (GL-081); "session" stays retired everywhere else.
    // "KDBX 4", with its version, is the choice a person picks in KeePassXC; the format alone stays "KeePass database".
    [GeneratedRegex(@"\b(grants?|granted|entry|entries|exposure|exposed|expose|(?<!in )sessions?|(?!(?-i:KDBX) [0-9])kdbx|stdio|profiles?|clients?|(?-i:recycle bins?)|keyfiles?|the root|ceilings?|selectors?|unlock id|relay|always answers?|agent settings|agent access|per kind|each kind's default|(?<!its )environments?(?! variables?)|(?-i:T?OTP\b)|2fa\b|kept answers?|trust\w*)", RegexOptions.IgnoreCase)]
    private static partial Regex Retired();

    // A key as a sentence's subject, "Return unlocks" or "Esc to close", or "press Esc"; "Enter the password" and "Return to the list" are verbs.
    [GeneratedRegex(@"(?-i:\b(?:Return|Enter|Esc|Escape|Tab)\b) +[a-z]+s\b|(?-i:\b(?:Esc|Escape|Tab)\b) +to [a-z]+|\bpress (?:Return|Enter|Esc|Escape|Tab)\b", RegexOptions.IgnoreCase)]
    private static partial Regex KeyInstruction();

    // A shell variable, such as PowerShell's $PROFILE, is machine text like a flag or a file name.
    [GeneratedRegex(@"`[^`]*`|--[a-z][a-z-]*|\bkeypaste [a-z]+(?: (?:revoke|verify))?|\b[a-z]+(?:_[a-z]+)+\b|(?:\b[\w-]+)?\.(?:toml|jsonl?|kdbx)\b|\bKEYPASTE_[A-Z_]+\b|\$[A-Z_]+\b|kp://\S*")]
    private static partial Regex Interface();

    [Fact]
    public void EveryLabelInTheResources_HoldsNoneOfTheRetiredWords()
    {
        var found = LanguageAndRegionTests.Labels()
            .Where(label => Retired().IsMatch(Interface().Replace(label.Value, string.Empty)))
            .Select(label => label.Key + ": " + label.Value);

        Assert.Empty(found);
    }

    [Fact]
    public void NoLabelInTheResources_SaysWhatAKeyDoes()
    {
        var found = LanguageAndRegionTests.Labels()
            .Where(label => KeyInstruction().IsMatch(label.Value))
            .Select(label => label.Key + ": " + label.Value);

        Assert.Empty(found);
    }

    [Fact]
    public void TheMatcher_FindsKeySentencesAndPassesTheVerbEnter()
    {
        Assert.All(new[] { "Return unlocks · Esc closes", "Esc denies", "Tab moves to the next field", "Esc to close", "Press Return to finish." }, said => Assert.Matches(KeyInstruction(), said));
        Assert.All(new[] { "Enter the master password to unlock.", "Enter full screen", "Return to the list", "Copy ⌘C" }, said => Assert.DoesNotMatch(KeyInstruction(), said));
    }

    [Fact]
    public void TheMatcher_PassesKdbxOnlyWithItsVersion()
    {
        Assert.DoesNotMatch(Retired(), "save Personal as KDBX 4 in KeePassXC");
        Assert.All(new[] { "KDBX", "a KDBX file", "kdbx4", "KDBX4", "kdbx 4" }, said => Assert.Matches(Retired(), said));
    }

    [Fact]
    public Task EveryScreen_HoldsNoneOfTheRetiredWords() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-plain-", vault =>
        {
            using var key = new MemoryStream("ssh-ed25519 AAAA"u8.ToArray());
            Assert.True(vault.AddAttachment(new EntryName(string.Empty, "github"), "deploy-key.pub", key, out _));
        });
        var said = new List<(string Where, string Text)>();

        var items = shell.Show<EntriesViewModel>(DestinationKind.Entries);
        items.Selected = items.Rows.Single(row => row.Title == "github");
        RenderedShell.Drain();
        said.AddRange(Shown(shell.Window, "Items"));

        foreach (var button in new[] { "EntryMenu", "NewButton" })
        {
            var (menu, drawn) = shell.OpenMenu(button);
            said.AddRange(Shown(drawn, "Items"));
            menu.Hide();
        }

        var detail = items.Detail!;
        var field = detail.Fields[0];
        var attachment = detail.Attachments.Rows[0];

        foreach (var (state, open, close) in new (string, IRelayCommand, IRelayCommand)[]
        {
            ("an item's rotate confirmation", detail.RotateCommand, detail.CancelRotateCommand),
            ("an item's remove-field confirmation", field.RemoveCommand!, detail.CancelRemoveFieldCommand),
            ("an item's remove-attachment confirmation", attachment.RemoveCommand, detail.Attachments.CancelRemoveCommand),
        })
        {
            Assert.True(open.CanExecute(null), state);
            open.Press();
            RenderedShell.Drain();
            said.AddRange(Shown(shell.Window, state));
            close.Press();
            RenderedShell.Drain();
        }

        // A field edited in place shows its words too.
        detail.EditCommand.Press();
        RenderedShell.Drain();
        said.AddRange(Shown(shell.Window, "an item's field edited in place"));
        detail.CancelCommand.Press();
        RenderedShell.Drain();

        detail.History.ToggleCommand.Press();
        RenderedShell.Drain();
        detail.History.Selected = detail.History.Rows[0];
        RenderedShell.Drain();
        said.AddRange(Shown(shell.Window, "an item's history"));

        foreach (var kind in new[] { DestinationKind.Trash, DestinationKind.Settings, DestinationKind.Log, DestinationKind.Sharing, DestinationKind.Diagnostics })
        {
            shell.Shell.Current = Destinations.Of(kind);
            RenderedShell.Drain();
            said.AddRange(Shown(shell.Window, kind.ToString()));
        }

        shell.Shell.OpenProjectCommand.Press("billing");
        RenderedShell.Drain();
        said.AddRange(Shown(shell.Window, "a project"));

        var project = Assert.IsType<EnvSetsViewModel>(shell.Shell.Content).OpenProject!;
        project.Environments[0].AddEntry.Press();
        RenderedShell.Drain();
        said.AddRange(Shown(shell.Window, "a project's add-item form"));

        project.CancelAddEntryCommand.Press();
        project.ShowKeysCommand.Press();
        project.BeginAddProfileCommand.Press();
        RenderedShell.Drain();
        said.AddRange(Shown(shell.Window, "a project's stage form"));

        foreach (var (name, window) in Prompts())
        {
            (window.DataContext as PromptViewModel)?.Arm();
            window.Show();
            RenderedShell.Drain();
            said.AddRange(Shown(window, name));
            window.Close();
        }

        Assert.Empty(Offending(said));
    });

    /// <summary>Agents in every state it can be in, then with every Settings open and each kind of Connect pane, before and after its action.</summary>
    [Fact]
    public Task Agents_HoldsNoneOfTheRetiredWords() => HeadlessSession.On(async () =>
    {
        var said = new List<(string Where, string Text)>();
        var state = 0;
        await AgentsFirstLevelTests.EveryStateAsync(window => said.AddRange(Shown(window, $"Agents, state {++state}")));

        await using var agents = await AgentsFirstLevelTests.Agents.StartAsync();
        await agents.RequestAsync("password");
        var model = agents.Model;

        foreach (var row in model.Rows.Where(row => row.HasSettings).ToList())
        {
            model.Choose(row);
            agents.Settle();
            said.AddRange(Shown(agents.Window, $"Agents, {row.Key}'s settings"));
        }

        foreach (var (open, key) in new (IRelayCommand Open, string Key)[] { (model.ConnectCommand, "cursor"), (model.DisconnectCommand, "gemini-cli") })
        {
            var target = model.Rows.Single(row => row.Key == key);
            Assert.True(open.CanExecute(target), key);
            open.Press(target);
            await model.Opening.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            agents.Settle();
            said.AddRange(Shown(agents.Window, $"Agents, {key}'s pane"));
        }

        await model.Connection!.ConfirmCommand.PressAsync();
        await model.Looking.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        agents.Settle();
        said.AddRange(Shown(agents.Window, "Agents, after Connect"));

        Assert.Empty(Offending(said));
    });

    /// <summary>
    /// The screens a person meets before the shell: the terms of use as the first online service asks for them
    /// and the terms they link, the vault screen with and without KeePassXC's databases, the lock screen with a YubiKey chosen, with
    /// Windows Hello and Touch ID offered, and after an access change, the create form, each step of the KeePass database import dialog,
    /// and each of the export import dialog's.
    /// </summary>
    [Fact]
    public Task TheUnlockScreensAndTheImportDialog_HoldNoneOfTheRetiredWords() => HeadlessSession.On(async () =>
    {
        var said = new List<(string Where, string Text)>();
        var picker = new FakeVaultFilePicker();

        var notice = new TermsAgreementWindow { DataContext = new TermsAgreementViewModel(TermsOfUse.Carried, Resources.Strings.AgreeingSendsYourSignInLink, () => { }) };
        notice.Show();
        RenderedShell.Drain();
        said.AddRange(Shown(notice, "the terms of use asked for"));
        notice.Close();

        var terms = new LegalTextWindow { DataContext = LegalText.Terms };
        terms.Show();
        RenderedShell.Drain();
        said.AddRange(Shown(terms, "the terms of use"));
        terms.Close();

        using (var empty = new TempHome())
        {
            var database = Path.Combine(empty.Path, "work.kdbx");
            using (var created = ClaimedVault.Create(database, TempVault.Password))
            {
                created.Save();
            }

            var ini = Path.Combine(empty.Path, "keepassxc.ini");
            File.WriteAllText(ini, $"[General]\nLastDatabases={database.Replace(@"\", @"\\", StringComparison.Ordinal)}\n");

            using var session = new AppVaultSession(CheapKeyDerivation.Policy, new ManualClock(AppClock.Start), home: empty.Path);
            using (var welcome = new UnlockViewModel(session, empty.Path, picker, () => { }))
            {
                said.AddRange(Seen(new UnlockView { DataContext = welcome }, "the welcome"));
            }

            using var listed = new UnlockViewModel(session, empty.Path, picker, () => { }, keePassXcConfigs: () => [ini]);
            said.AddRange(Seen(new UnlockView { DataContext = listed }, "the welcome listing KeePassXC's databases"));
        }

        using var fixture = new TempVault();
        fixture.RememberSelf();
        using var vaultSession = new AppVaultSession(
            CheapKeyDerivation.Policy,
            new ManualClock(AppClock.Start), home: fixture.Home, hardwareKeys: new SoftwareYubiKey(new byte[20]), quickUnlock: new FakeQuickUnlockKeys());
        vaultSession.TurnedOnEarlier(fixture.Path_);

        using (var locked = new UnlockViewModel(vaultSession, fixture.Home, picker, () => { }, lockedBy: VaultLockReason.Idle))
        {
            locked.UseHardwareKeyCommand.Press();
            said.AddRange(Seen(new UnlockView { DataContext = locked }, "the lock screen, a YubiKey chosen"));

            picker.NewPath = Path.Combine(fixture.Home, "created.kdbx");
            await locked.StartCreateAsync();
            said.AddRange(Seen(new UnlockView { DataContext = locked }, "the create form"));
        }

        using (var changed = new UnlockViewModel(
            vaultSession, fixture.Home, picker, () => { }, message: App.LockMessage(VaultLockReason.AccessChanged), lockedBy: VaultLockReason.AccessChanged))
        {
            said.AddRange(Seen(new UnlockView { DataContext = changed }, "the lock screen after an access change"));
        }

        using (var master = TempVault.Secret(TempVault.Password))
        {
            Assert.Equal(UnlockOutcome.Opened, vaultSession.TryUnlock(fixture.Path_, master.Value));
        }

        Assert.True(vaultSession.CanResume(vaultSession.VaultPath));
        vaultSession.Lock(VaultLockReason.Manual);

        using (var resumable = new UnlockViewModel(vaultSession, fixture.Home, picker, () => { }, lockedBy: VaultLockReason.Manual))
        {
            Assert.True(resumable.OffersQuickUnlock);
            said.AddRange(Seen(new UnlockView { DataContext = resumable }, "the lock screen offering Windows Hello"));
        }

        using (var touchIdSession = new AppVaultSession(CheapKeyDerivation.Policy, new ManualClock(AppClock.Start), home: fixture.Home, quickUnlock: new FakeQuickUnlockKeys(MachineQuickUnlock.TouchIdName)))
        {
            using (var master = TempVault.Secret(TempVault.Password))
            {
                Assert.Equal(UnlockOutcome.Opened, touchIdSession.TryUnlock(fixture.Path_, master.Value));
            }

            Assert.True(touchIdSession.CanResume(touchIdSession.VaultPath));
            touchIdSession.Lock(VaultLockReason.Manual);

            using var resumable = new UnlockViewModel(touchIdSession, fixture.Home, picker, () => { }, lockedBy: VaultLockReason.Manual);
            Assert.True(resumable.OffersQuickUnlock);
            said.AddRange(Seen(new UnlockView { DataContext = resumable }, "the lock screen offering Touch ID"));
        }

        using (var master = TempVault.Secret(TempVault.Password))
        {
            Assert.Equal(UnlockOutcome.Opened, vaultSession.TryUnlock(fixture.Path_, master.Value));
        }

        var unreadable = fixture.ImposterPath;
        using (var refused = new KdbxImportViewModel(vaultSession, unreadable, (_, _, _) => { }, _ => { }, chooseAnother: () => Task.CompletedTask))
        {
            said.AddRange(Seen(new KdbxImportView { DataContext = refused }, "the import dialog, a file it can't read"));
        }

        var source = Path.Combine(fixture.Home, "foreign.kdbx");
        KeePassInterop.WriteForeignUnchecked(source, Encoding.UTF8.GetBytes("import-source"), null, "Argon2id", "ChaCha20");
        using var import = new KdbxImportViewModel(
            vaultSession, source, (_, _, _) => { }, _ => { }, pickKeyfile: () => Task.FromResult<string?>(null), chooseAnother: () => Task.CompletedTask);
        var dialog = Show(new KdbxImportView { DataContext = import });
        said.AddRange(Shown(dialog, "the import dialog, locked"));

        foreach (var c in "not-the-password")
        {
            import.TypePassword(c);
        }

        await import.UnlockAsync();
        RenderedShell.Drain();
        said.AddRange(Shown(dialog, "the import dialog, a wrong password"));

        foreach (var c in "import-source")
        {
            import.TypePassword(c);
        }

        await import.UnlockAsync();
        RenderedShell.Drain();
        Assert.True(import.IsDecrypted, import.Message);
        said.AddRange(Shown(dialog, "the import dialog, its groups"));

        import.KeepEditingInPlace = true;
        RenderedShell.Drain();
        said.AddRange(Shown(dialog, "the import dialog, kept in place"));
        dialog.Close();

        var export = Path.Combine(fixture.Home, "bitwarden_export.json");
        File.WriteAllText(export, """
            {
              "encrypted": false,
              "folders": [ { "id": "folder-work", "name": "Work" } ],
              "items": [
                {
                  "id": "item-github", "folderId": "folder-work", "type": 1, "name": "GitHub",
                  "fields": [ { "name": "Password", "value": "plain-field", "type": 0, "linkedId": null } ], "login": { "password": "plain-pw" }
                },
                { "id": "item-old", "type": 1, "name": "Old", "deletedDate": "2025-01-01T00:00:00.000Z", "login": { "password": "plain-pw-old" } }
              ]
            }
            """);
        vaultSession.Unlocked!.AddEntry(new VaultEntry { GroupPath = "imports/Work", Title = "GitHub", Password = "plain-pw-held" });

        using (var exported = new ExportImportViewModel(vaultSession, export, _ => { }))
        {
            var exportDialog = Show(new ExportImportView { DataContext = exported });
            await exported.ReadAsync();
            RenderedShell.Drain();
            said.AddRange(Shown(exportDialog, "the export dialog, its review"));

            exported.SkipHeld = true;
            RenderedShell.Drain();
            said.AddRange(Shown(exportDialog, "the export dialog, skipping the names the vault has"));

            exported.SkipHeld = false;
            exported.ConfirmCommand.Press();
            RenderedShell.Drain();
            Assert.True(exported.IsImported, exported.Message);
            said.AddRange(Shown(exportDialog, "the export dialog, its report"));
            exportDialog.Close();
        }

        vaultSession.Unlocked!.AddGroupUnchecked(string.Empty, ExportImportViewModel.Folder);

        using (var refused = new ExportImportViewModel(vaultSession, export, _ => { }))
        {
            await refused.ReadAsync();
            Assert.False(refused.CanConfirm);
            said.AddRange(Seen(new ExportImportView { DataContext = refused }, "the export dialog, a folder it can't import into"));
        }

        File.WriteAllText(export, """{ "encrypted": true, "passwordProtected": true }""");

        using (var encrypted = new ExportImportViewModel(vaultSession, export, _ => { }, chooseAnother: () => Task.CompletedTask))
        {
            await encrypted.ReadAsync();
            Assert.True(encrypted.IsUnreadable);
            said.AddRange(Seen(new ExportImportView { DataContext = encrypted }, "the export dialog, an encrypted export"));
        }

        Assert.Empty(Offending(said));
    });

    private static Window Show(Control content)
    {
        var window = new Window { Width = 900, Height = 1000, Content = content };
        window.Show();
        RenderedShell.Drain();
        return window;
    }

    /// <summary>What a screen shows and says, read once from a window of its own.</summary>
    private static List<(string Where, string Text)> Seen(Control content, string where)
    {
        var window = Show(content);
        List<(string Where, string Text)> said = [.. Shown(window, where)];
        window.Close();
        return said;
    }

    internal static IEnumerable<(string Name, Window Window)> Prompts()
    {
        var preview = new EnvPreview("billing", ["STRIPE_KEY"]);
        var env = EnvReleasePrompt.For(preview, ["npm", "test"], "/home/maya/billing");

        yield return ("the env prompt", new EnvApprovalWindow(new EnvApprovalViewModel(env)));
        yield return ("the shell prompt", new ShellApprovalWindow(new ShellApprovalViewModel(ShellLoadPrompt.For(preview, "/home/maya/billing", "zsh (pid 4242)", "Terminal"))));
        yield return ("the shell prompt in an editor", new ShellApprovalWindow(new ShellApprovalViewModel(ShellLoadPrompt.For(preview, "/home/maya/billing", "zsh (pid 4242)", "Cursor"))));
        yield return ("the folder's first use", new FolderAllowWindow(new FolderAllowViewModel(FolderAllowPrompt.For("/home/maya/billing", "billing", "k7f3amnb", "dev", null, "/home/maya"))));
        yield return ("a copied folder file", new FolderAllowWindow(new FolderAllowViewModel(FolderAllowPrompt.For("/home/maya/Downloads/billing", "billing", "k7f3amnb", "dev", "/home/maya/billing", "/home/maya"))));
        yield return ("a changed folder file", new FileSealWindow(new FileSealViewModel(FileSealPrompt.For(
            "/home/maya/billing", "billing", "[billing id=p4qz9kab]\nSTRIPE_KEY=kp://billing/STRIPE_KEY\nLOG_LEVEL=debug", "# keypaste-seal: 1 k7f3amnb AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA",
            "[billing id=p4qz9kab]\nSTRIPE_KEY=kp://billing/STRIPE_KEY", DateTimeOffset.UnixEpoch, "/home/maya"))));
        yield return ("an unsealed folder file", new FileSealWindow(new FileSealViewModel(FileSealPrompt.For(
            "/home/maya/billing", "billing", "[billing id=p4qz9kab]\nSTRIPE_KEY=kp://billing/STRIPE_KEY", null, null, null, "/home/maya"))));

        var run = new RunPrompt
        {
            Client = "claude-code",
            Label = "work laptop",
            Reason = "Run the tests against the dev account.",
            ReasonWasTruncated = false,
            ReasonWasAltered = false,
            Program = "/usr/local/bin/npm",
            Command = "npm test",
            Directory = "/home/maya/billing",
            Project = "billing",
            Profile = "dev",
            Variables = [new("STRIPE_KEY", "env/billing/.env", "STRIPE_KEY")],
        };

        yield return ("the run prompt", new RunApprovalWindow(new RunApprovalViewModel(run)));
        yield return ("the linked set prompt", new SetApprovalWindow(new SetApprovalViewModel(SetPrompt.For(
            "claude-code",
            "work laptop",
            [(new EntryName("env/billing", ".env"), "STRIPE_KEY"), (new EntryName("env/billing", "webhook"), "password")],
            "Rotate the webhook secret."))));

        var timed = ApprovalPrompt.For("claude-code", new EntryName("env/billing", ".env"), "STRIPE_KEY", "Run the tests against the dev account.", "work laptop");

        yield return ("the credential prompt", new ApprovalWindow(new ApprovalViewModel(timed)));
        yield return ("the credential prompt, from an unnamed agent", new ApprovalWindow(new ApprovalViewModel(
            ApprovalPrompt.For("claude-code", new EntryName("env/billing", ".env.prod"), "STRIPE_KEY", "Check the live account.", null))));

        yield return ("a terminal's edit", new TerminalEditWindow(new TerminalEditViewModel(new TerminalEditPrompt
        {
            Command = "keypaste project set",
            Item = "env/billing/.env",
            Changes = ["Adds STRIPE_KEY to billing/dev on env/billing/.env with the value the terminal sent."],
        })));
        yield return ("an agent's change to an item", new ItemChangeWindow(new ItemChangeViewModel(ItemChangePrompt.For(
            "claude-code",
            "work laptop",
            new EntryName("env/billing", "webhook"),
            new ItemChange(ItemChangeKind.MoveToTrash, null),
            "The webhook was removed from the dashboard."))));
        yield return ("a browser's pairing", new PairingWindow(new PairingViewModel(new PairingPrompt
        {
            Identity = Core.Browser.BrowserIdentity.ChromeWebStore,
            Code = "472 913",
            SuggestedName = "Chrome on work laptop",
            TakenNames = ["Chrome on work laptop"],
        })));
        yield return ("a sign-in frame's trust", new FrameTrustWindow(new FrameTrustViewModel(new FrameTrustPrompt
        {
            Identity = Core.Browser.BrowserIdentity.ChromeWebStore,
            Pairing = "Chrome on work laptop",
            Top = "www.icloud.com",
            Frame = "idmsa.apple.com",
        })));
    }

    [Fact]
    public void TheSystemNotifications_HoldNoneOfTheRetiredWords() =>
        Assert.Empty(Offending(SystemNotice.All.SelectMany(notice => new[] { (notice.Kind, notice.Title), (notice.Kind, notice.Body), (notice.Kind, notice.Action) })));

    /// <summary>What the shell says of a merge of another program's save, saved with each kind of item named or refused for each reason, holds none of the words.</summary>
    [Fact]
    public void TheMergeNotices_HoldNoneOfTheRetiredWords()
    {
        var item = new EntryName("env/billing", "STRIPE_KEY");
        var report = new VaultMergeReport(
            true,
            [new MergeConflict(item, true), new MergeConflict(item, false)],
            [new MergeKeptItem(item, true, true), new MergeKeptItem(item, true, false), new MergeKeptItem(item, false, true), new MergeKeptItem(item, false, false)],
            [new MergeRenamedGroup("env/billing", "billing-old")]);
        var carried = new[] { item, new EntryName(ReservedGroups.Agents, "claude-code") };
        var said = new List<(string Where, string Text)>
        {
            ("a saved merge", MergeNotice.Saved(new MergeResult(VaultMergeSaveOutcome.Saved, string.Empty, report, carried, true, DateTimeOffset.UnixEpoch), "billing.kdbx")),
            ("a merged conflicted copy", MergeNotice.DifferencesOfConflictedCopy(report with
            {
                Removed = [new MergeRemovedItem(item, true), new MergeRemovedItem(item, false)],
                Places = [.. Enum.GetValues<MergePlaceOutcome>().Select(outcome => new MergePlace(item, outcome))],
                SmartGroups = [.. Enum.GetValues<MergeSmartGroupOutcome>().Select(outcome => new MergeSmartGroup("Work logins", outcome))],
                ReplacedSmartGroups = ["Work logins"],
            })),
        };

        foreach (var outcome in Enum.GetValues<VaultMergeSaveOutcome>())
        {
            said.Add(($"a merge refused as {outcome}", MergeNotice.Refused(new MergeResult(outcome, "the disk is full.", null, [], false, DateTimeOffset.UnixEpoch))));
        }

        Assert.Empty(Offending(said));
    }

    private static IEnumerable<(string Where, string Text)> Shown(Control root, string where)
    {
        foreach (var control in root.GetVisualDescendants().OfType<Control>().Prepend(root).Where(control => control.IsEffectivelyVisible))
        {
            if (control is TextBlock block)
            {
                yield return (where, Prose(block));

                foreach (var run in block.Inlines?.OfType<Run>() ?? [])
                {
                    yield return (where, run.Text ?? string.Empty);
                }
            }

            if (control is ContentControl { Content: string content })
            {
                yield return (where, content);
            }

            if (control is TextBox box)
            {
                yield return (where, box.PlaceholderText ?? string.Empty);
            }

            if (ToolTip.GetTip(control) is string tip)
            {
                yield return (where, tip);
            }

            if (AutomationProperties.GetName(control) is { Length: > 0 } name)
            {
                yield return (where, name);
            }
        }
    }

    /// <summary>A plan is the commands a tool runs and an install link encodes them, so neither is prose.</summary>
    private static string Prose(TextBlock block) => block.Name switch
    {
        "ConnectPlan" or "InstallLink" => string.Empty,
        _ => block.Text ?? string.Empty,
    };

    private static List<string> Offending(IEnumerable<(string Where, string Text)> said) =>
        [.. said.SelectMany(item => Retired()
            .Matches(Interface().Replace(item.Text, " "))
            .Concat(KeyInstruction().Matches(item.Text))
            .Select(match => $"{item.Where}: '{match.Value}' in {item.Text}"))
            .Distinct(StringComparer.Ordinal)];
}
