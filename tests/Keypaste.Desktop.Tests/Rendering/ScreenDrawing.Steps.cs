using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.RegularExpressions;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using Keypaste.Core;
using Keypaste.Core.Tests;
using Keypaste.Desktop.Controls;
using Keypaste.Desktop.Navigation;
using Keypaste.Desktop.Platform;
using Keypaste.Desktop.Presentation;
using Keypaste.Desktop.Resources;
using Keypaste.Desktop.Session;
using Keypaste.Desktop.Tests.Clipboard;
using Keypaste.Desktop.Theme.Controls;
using Keypaste.Desktop.ViewModels.Items;
using Keypaste.Desktop.ViewModels.Shell;
using Keypaste.Desktop.ViewModels.Suggestions;
using Keypaste.Desktop.Views.Shell;
using Xunit;

namespace Keypaste.Desktop.Tests.Rendering;

/// <summary>
/// What a drawn state shows that its sample doesn't say, by the state's ID: the parts its sample leaves out, what its vault holds besides, and
/// the presses and typing that bring the window to it.
/// </summary>
internal static partial class ScreenDrawing
{
    /// <param name="Sample">Completes the sample, or null where it is whole.</param>
    /// <param name="Vault">Writes to the filled vault's file before it opens, or null.</param>
    /// <param name="Show">Acts in the open window as a person would, once it shows the sample, or null.</param>
    /// <param name="Asks">Whether the requests the sidebar counts wait for the person.</param>
    /// <param name="System">The system whose title bar and shortcuts the window draws, or null for the one the tests run on.</param>
    private sealed record Steps(Func<DrawnSample, DrawnSample>? Sample = null, Action<string, DrawnSample>? Vault = null, Action<Drawing>? Show = null, bool Asks = true, DesktopSystem? System = null);

    /// <summary>The open window a state's steps act in, and the vault, clipboard and folder behind it.</summary>
    private sealed record Drawing(DrawnSample Sample, Window Window, ShellViewModel Shell, AppVaultSession Session, FakeClipboard Clipboard, ManualClock Clock, string Directory)
    {
        /// <summary>The open menus and popups, each a window of its own, drawn over the window in this order.</summary>
        internal List<TopLevel> Over { get; } = [];

        /// <summary>What to undo once the frame is saved, such as a value held shown.</summary>
        internal List<Action> Ended { get; } = [];

        internal string VaultPath => Path.Combine(Directory, (Sample.Vault ?? "Personal") + ".kdbx");

        internal EntriesViewModel Entries => Assert.IsType<EntriesViewModel>(Shell.Content);

        internal T Named<T>(string name) where T : Control =>
            Window.GetVisualDescendants().OfType<T>().First(control => control.Name == name && control.IsEffectivelyVisible);

        internal FieldRow Row(string label) => Window.GetVisualDescendants().OfType<FieldRow>().First(row => row.IsEffectivelyVisible && row.Label == label);

        /// <summary>Shows a hidden value for as long as the frame is drawn, as holding its eye does.</summary>
        internal void Hold(string field)
        {
            var value = Row(field).GetVisualDescendants().OfType<RevealedValue>().First(value => value.IsEffectivelyVisible);
            value.BeginReveal();
            Ended.Add(value.EndReveal);
            WindowInput.Drain();
        }
    }

    /// <summary>Draws with another system's title bar, window controls and shortcuts, as <see cref="DrawTitleBars"/> does.</summary>
    private static void DrawAs(DesktopSystem system, Action draw)
    {
        var was = DrawnSystem.Current;
        Avalonia.Styling.IStyle controls = system == DesktopSystem.Windows ? WindowsCaptionButtons.FullHeight() : LinuxCaptionButtons.Circles();
        DrawnSystem.Current = system;
        Application.Current!.Styles.Add(controls);

        try
        {
            draw();
        }
        finally
        {
            Application.Current!.Styles.Remove(controls);
            DrawnSystem.Current = was;
        }
    }

    private static void OpenAppMenu(Drawing drawing)
    {
        drawing.Over.Add(Menus.Open(drawing.Named<Button>("MenuButton")).Item2);
        Menus.WaitOutTheEntrance();
    }

    private static readonly DrawnRow _newsletterRow = new(".env.newsletter", "braces", null, Agent: true, Selected: true, Hover: false);

    private static readonly DrawnRow _postgresRow = new("Postgres - Default", EntryKinds.Icon(EntryKind.Database), null, Agent: false, Selected: false, Hover: false);

    // The fields of .env.newsletter where its drawing's history covers them.
    private static readonly IReadOnlyList<DrawnField> _newsletterFields =
    [
        Secret("DATABASE_URL"), Secret("RESEND_API_KEY"), new("NEWSLETTER_FROM", "news@acme.dev", Agent: false, Plain: true, Hover: false, Editing: false),
        Secret("NEWSLETTER_LIST_ID"), Secret("SENTRY_DSN"),
    ];

    private static readonly Dictionary<string, Steps> _steps = new(StringComparer.Ordinal)
    {
        ["208-item-history"] = new(sample => sample with { Fields = _newsletterFields }, KeepRevisions, OpenHistory),
        ["402-empty-favorites"] = new(sample => sample with { List = sample.List! with { Rows = [] } }, Show: ShowEmptyFavorites),
        // The search's results take the list's place, so its rows are only what the vault holds: the open item.
        ["403-search-no-results"] = new(sample => sample with { List = sample.List! with { Rows = [_newsletterRow, _postgresRow] } }),
        ["406a-focus-list"] = new(
            // "↵ Copy" is the focused row's key hint, not its second line.
            sample => sample with { List = sample.List! with { Rows = [.. sample.List.Rows!.Select(row => row.Selected ? row with { Name = Title(row), Sub = null } : row)] } },
            Show: drawing =>
            {
                var rows = drawing.Named<ListBox>("Rows");
                Focus(rows.ContainerFromItem(rows.SelectedItem!)!);
            }),
        ["406b-focus-field"] = new(
            sample => sample with { Fields = [.. sample.Fields!.Select(field => field with { Hover = false })] },
            Show: drawing => Focus(drawing.Row(drawing.Sample.Text.First(run => run == "RESEND_API_KEY")))),
        ["411-narrow-820"] = new(sample => sample with
        {
            Vault = "Personal",
            Sidebar = PersonalPlaces(sample, "All items"),
            List = new("All items", "341", Strings.Recent, "All kinds", [_newsletterRow, _postgresRow]),
        }),
        // The window takes no file while an agent's request asks.
        ["A21-drop-targets--import-drop"] = new(Asks: false),
        ["A70-project-variables--narrow-720"] = new(NarrowStage),
        ["A70-project-variables--narrow-720-projects"] = new(NarrowStage),
        ["A70-project-variables--narrow-720-stages"] = new(sample => NarrowStage(sample) with { Menus = null }, Show: OpenStageMenu),
        ["422b-remove-stage"] = new(Vault: LinkUnnamedValues),
        ["A73-stage-rename--drops-protection"] = new(Vault: TagRenamed),
        ["A73-stage-rename--taken"] = new(StagingOpen),
        ["A74-items-in-stage--add-item"] = new(sample => sample with { Menus = null }, OfferItems, SearchItemsToAdd),
        ["A74-items-in-stage--item-menu"] = new(WithoutResend, HoldInResend, OpenResendMenu),
        ["A74-items-in-stage--taken-out"] = new(WithoutResend, HoldInResend, TakeResendOut),
        // The strip drawn first is the tag's, which the window shows by itself; the agent's is under it.
        ["A74-items-in-stage--ignored-tag"] = new(
            sample => sample with { Strip = sample.Text.Single(run => run.EndsWith(" has access until lock", StringComparison.Ordinal)) },
            (path, sample) => InProject(path, sample, (vault, project) => vault.CreateEntry(new VaultEntry { Title = _resend }, [new FieldWrite("Live key", "demo-live-key", Type: FieldType.Secret)], [$"env:{project}:Prod"]))),
        ["414-key-hints"] = new(sample => sample with { Menus = null }, Show: drawing =>
        {
            var field = drawing.Sample.Fields!.Single(field => field.Hover).Name;
            Focus(drawing.Row(field));
            OpenFieldMenu(drawing, field);
        }),
        ["1111-private-key"] = new(sample => sample with
        {
            Fields = [.. sample.Fields!.Select(field => field.Name == "Private key" ? field with { Value = FieldScreensExport.DemoKey, Type = nameof(FieldType.PrivateKey) } : field)],
            Tables = [.. sample.Tables!.Select(row => row.Split(", imported from")[0])],
            Menus = null,
        }, Show: drawing => OpenFieldMenu(drawing, "Private key")),
        ["1112-certificate"] = new(CertificateItem, AttachChain),
        ["1114b-one-time-setup"] = new(sample => sample with { Tables = null, Sheet = null }, Show: SetUpCode),
        ["1115-passkey"] = new(sample => sample with { Fields = [.. sample.Fields!.Where(field => field.Name != "Passkey")] }, KeepPasskey, drawing => WindowInput.Hover(drawing.Window, drawing.Row("Passkey"))),
        ["1116a-type-rules-field"] = new(
            sample => sample with
            {
                Fields = [.. sample.Fields!.Select(field => field.Hover ? field with { Type = nameof(FieldType.Secret) } : field)],
                Tables = [.. sample.Tables!.TakeWhile(row => !row.StartsWith("Type | ", StringComparison.Ordinal))],
            },
            Show: drawing => drawing.Entries.Detail!.Fields.Single(row => row.Name == drawing.Sample.Fields!.Single(field => field.Hover).Name).TypeAndRulesCommand.Execute(null)),
        ["A10-login-item--supplied"] = new(sample => sample with { Tables = [.. sample.Tables!.Where(row => !row.StartsWith("Supplied by", StringComparison.Ordinal))] }, MarkSupplied),
        ["A10-login-item--generated-passwords"] = new(KeepGenerated),
        ["A13-search--variable-found"] = new(FoundAlone, KeepVariables, OpenVariable),
        ["A13-search--variable-in-stages"] = new(FoundAlone, KeepSharedVariable, OpenVariable),
        ["213-save-failed-conflict"] = new(BeforeTyping, Show: SaveOverAnotherDevice),
        ["405-save-failed"] = new(BeforeTyping, Show: drawing =>
        {
            TypeSender(drawing);
            drawing.Ended.Add(RefuseSaves(drawing.VaultPath));
            SaveEdit(drawing);
        }),
        ["407-read-only"] = new(Vault: (path, _) => File.SetAttributes(path, FileAttributes.ReadOnly), Show: drawing => drawing.Ended.Add(() => File.SetAttributes(drawing.VaultPath, FileAttributes.Normal))),
        ["409a-saving"] = new(BeforeTyping, Show: ShowSaving),
        ["409b-saved"] = new(BeforeTyping, Show: drawing =>
        {
            var usual = EntryDetailViewModel.SavedShowsFor;
            EntryDetailViewModel.SavedShowsFor = TimeSpan.FromMinutes(5);
            drawing.Ended.Add(() => EntryDetailViewModel.SavedShowsFor = usual);
            TypeSender(drawing);
            SaveEdit(drawing);
        }),
        ["A21-drop-targets--env-drop"] = new(sample => sample with { Item = sample.Item! with { Title = "dev" }, Tables = null }, Asks: false),
        ["A72-import-env--choose-project"] = new(),
        ["A05-several-vaults--search-all-vaults"] = new(ByVault, Show: OpenOwnFound),
        ["A13-search--all-vaults"] = new(ByVault, Show: OpenOwnFound),
        ["A13-search--scope-menu"] = new(
            sample => sample with
            {
                SearchFocus = false,
                List = sample.List! with { Rows = [.. sample.List.Rows!.Select(row => row with { Section = sample.List.Title })] },
                Others = [_postgresRow],
            },
            Show: SearchThisFolder),
        ["A21-drop-targets--open-ask"] = new(sample => sample with { Sheet = null }, Show: drawing =>
        {
            var other = Path.Combine(drawing.Directory, "Work.kdbx");

            using (var vault = ClaimedVault.Create(other, _master))
            {
                vault.Save();
            }

            drawing.Shell.AskOpenHanded(other, () => { });
            WindowInput.Drain();
        }, Asks: false),
        ["A41-findings-across-vaults--all-vaults"] = new(SharedByLogins, Show: HoverFinding),
        ["A41-findings-across-vaults--scope-menu"] = new(SharedByLogins, Show: HoverFinding),
        ["A41-findings-across-vaults--key-in-notes"] = new(ByVault, Show: HoverFinding),
        ["A41-findings-across-vaults--project-tag"] = new(ByVault, DropProjectTag, HoverFinding),
        ["206-export-sheet"] = new(Show: drawing => drawing.Shell.ExportCommand.Press()),
        ["1101b-add-field-row"] = new(WithoutAdded, Show: drawing => AddField(drawing, "Live key")),
        ["1102-add-field-guess"] = new(WithoutAdded, Show: drawing => AddKey(drawing)),
        ["1104-add-field-recommended"] = new(WithoutAdded, Show: OpenTypeMenu),
        ["A10-login-item--delete-field"] = new(Show: drawing => drawing.Entries.Detail!.UrlField.RemoveCommand!.Press()),
        ["A10-login-item--rotate"] = new(Show: drawing => drawing.Entries.Detail!.RotateCommand.Press()),
        ["A10-login-item--paste-env-one"] = new(WithoutPasted, Show: PasteLines),
        ["A10-login-item--paste-env-lines"] = new(WithoutPasted, Show: PasteLines),
        ["A10-login-item--paste-env-added"] = new(WithoutPasted, Show: drawing =>
        {
            PasteLines(drawing);
            WindowInput.Tap(drawing.Window, drawing.Named<Button>("AddPastedLines"));
            drawing.Entries.Detail!.SaveCommand.Press();
            WindowInput.Drain();
        }),
        ["143-uninstall"] = new(Show: drawing =>
        {
            ScrollTo(drawing, OperatingSystem.IsMacOS() ? Strings.KeepInMenuBar : Strings.KeepInTray);
            Focus(drawing.Named<Button>("RemoveKeypaste"));
        }),
        ["144-uninstall-confirm"] = new(Show: drawing =>
        {
            ScrollTo(drawing, Strings.RemoveKeypaste);
            Press(drawing, "RemoveKeypaste");
            Until(() => drawing.Shell.Removal?.Stage == Desktop.ViewModels.Sheets.RemovalStage.Confirming);
        }),
        ["150-settings-surface"] = new(Show: ReduceTransparency),
        ["A30-settings-general--scrolled"] = new(Show: drawing => ScrollTo(drawing, OperatingSystem.IsMacOS() ? Strings.KeepInMenuBar : Strings.KeepInTray)),
        ["A30-settings-general--shortcut-taken"] = new(),
        ["A30-settings-general--text-size-menu"] = new(),
        ["A34-settings-vault-password--typing"] = new(Show: TypeCurrentPassword),
        ["A34-settings-vault-password--filled"] = new(Show: FillPasswords),
        ["A34-settings-vault-password--confirm"] = new(Show: AskToChangePassword),
        ["A34-settings-vault-password--changing"] = new(Show: ChangePassword),
        ["A35-diagnostics--report"] = new(Show: drawing => PressReport(drawing, Strings.View)),
        // Its row asks in place of naming the report.
        ["A35-diagnostics--delete-ask"] = new(sample => sample with { Tables = [.. sample.Tables!, "Crash on 15 Dec 2026 | InvalidOperationException"] }, Show: drawing => PressReport(drawing, Strings.Delete)),
        ["121-sign-in"] = new(Show: SendSignIn),
        ["202-shared-links"] = new(Show: CheckLinks),
        ["A33-settings-browser--rest"] = new(Show: drawing => PointAtBrowser(drawing, 0)),
        ["A33-settings-browser--unpair-ask"] = new(
            sample => sample with { Tables = [.. sample.Tables!.Select(row => row.StartsWith("Chrome", StringComparison.Ordinal) ? "Chrome | extension 1.0.3 · used just now" : row)] },
            Show: drawing => PressOnBrowser(drawing, 0, Strings.UnpairEllipsis)),
        ["A33-settings-browser--update-help"] = new(Show: drawing => PressOnBrowser(drawing, 1, Strings.UpdateEllipsis)),
        ["A33-settings-browser--replace-ask"] = new(Show: AskToReplace),
        ["501-windows-main"] = new(System: DesktopSystem.Windows),
        ["503-linux-main"] = new(System: DesktopSystem.Linux),
        ["505-menus"] = new(sample => sample with { Menus = null }, Show: OpenAppMenu, System: DesktopSystem.Windows),
        ["A50-agent-pane--looking"] = new(
            sample => sample with { List = sample.List! with { Rows = [.. sample.List!.Rows!.Where(row => !row.Name.StartsWith("Looking for", StringComparison.Ordinal))] } },
            Show: KeepLooking),
        ["A50-agent-pane--per-type"] = new(Show: OpenPerType),
        ["A50-agent-pane--rules-unreadable"] = new(Show: SpoilRules),
        ["A18-new-item-suggestions--username-suggestions"] = new(Vault: UseUsernames, Show: ListUsernames),
        ["A20-notices-after-event--access-lost"] = new(
            sample => sample with { Toast = null, Tables = [.. sample.Tables!.Select(row => row.StartsWith("Location", StringComparison.Ordinal) ? "Location | Folders › imports" : row)] },
            Show: MoveOutOfSight),
        ["A84-suggestions--list"] = new(sample => sample with { Item = null, Tables = null, List = new(null, null, null, null, [_newsletterRow, _postgresRow]) }, Show: ShowSuggestions),
        ["A85-long-fields--six-lines"] = new(LongFields),
        ["A85-long-fields--folded"] = new(LongFields, Show: drawing => drawing.Hold("Signing key")),
        ["A85-long-fields--open"] = new(LongFields, Show: drawing =>
        {
            ShowAllLines(drawing);
            drawing.Hold("Signing key");
        }),
        ["A85-long-fields--open-key-hidden"] = new(LongFields, Show: ShowAllLines),
        ["A85-long-fields--editing"] = new(LongFields),
    };

    private static DrawnField Secret(string name) => new(name, "••••••••••••", Agent: false, Plain: false, Hover: false, Editing: false);

    // The sidebar of the drawings' vault, for a narrow window whose rail draws no names. The project is the one the open item names.
    private static IReadOnlyList<DrawnPlace> PersonalPlaces(DrawnSample sample, string selected)
    {
        var project = sample.Table("Location")?.Split(" › ")[^1] ?? sample.Item!.Sub!;
        DrawnPlace Place(string name, string? count = null, string? section = null, bool agent = false) => new(name, section, count, agent, name == selected);
        return
        [
            Place("All items", "341"), Place("Favorites"), Place("Trash"), Place(project, "3", "Projects", agent: true), Place("CV", "9", "Folders"), Place("Host", "8", "Folders"),
            Place("Security", "3"), Place("Agents", "3", agent: true), Place("Settings"),
        ];
    }

    private static DrawnSample NarrowStage(DrawnSample sample) => sample with
    {
        Vault = "Personal",
        Sidebar = [.. PersonalPlaces(sample, sample.Item!.Sub!), new("billing", "Projects", null, Agent: false, Selected: false)],
        List = new(sample.Item.Sub, null, null, null, [Stage("dev", sample), Stage("staging", sample), Stage("prod", sample)]),
    };

    // The drawing renames dev, whose name the app keeps, so staging is renamed to a name another stage has.
    private static DrawnSample StagingOpen(DrawnSample sample)
    {
        var staging = sample with { Item = sample.Item! with { Title = "staging" } };
        return staging with { List = sample.List! with { Rows = [Stage("dev", staging), Stage("staging", staging), .. sample.List.Rows!.SkipWhile(row => row.Name != "prod")] } };
    }

    private static DrawnRow Stage(string name, DrawnSample sample) => new(name, "braces", null, Agent: false, Selected: sample.Item!.Title == name, Hover: false);

    private static void Focus(Control control)
    {
        control.Focus(NavigationMethod.Tab);
        WindowInput.Drain();
    }

    // Four earlier versions, each without the change the drawing's row names, last changed when its row says.
    private static void KeepRevisions(string path, DrawnSample sample) => ForeignEdit.InFile(path, _master, database =>
    {
        var entry = database.RootGroup.GetEntries(true).Single(entry => entry.Strings.ReadSafe(KeePassLib.PwDefs.TitleField) == sample.Item!.Title);
        var local = TimeZoneInfo.ConvertTime(_sampleNow, TimeZoneInfo.Local).Date;
        (string Changed, DateTime At)[] older =
        [
            ("RESEND_API_KEY", new DateTime(2026, 11, 3, 10, 0, 0)), ("SENTRY_DSN", new DateTime(2026, 11, 21, 10, 0, 0)),
            ("DATABASE_URL", new DateTime(2026, 12, 8, 10, 0, 0)), ("NEWSLETTER_FROM", local.AddDays(-1) + new TimeSpan(16, 20, 0)),
        ];
        var version = entry.CloneDeep();
        version.History.Clear();

        foreach (var (changed, at) in older.Reverse())
        {
            version = version.CloneDeep();
            version.LastModificationTime = TimeZoneInfo.ConvertTimeToUtc(DateTime.SpecifyKind(at, DateTimeKind.Unspecified), TimeZoneInfo.Local);

            if (changed == "SENTRY_DSN")
            {
                version.Strings.Remove(changed);
            }
            else
            {
                version.Strings.Set(changed, new KeePassLib.Security.ProtectedString(version.Strings.GetSafe(changed).IsProtected, "earlier-" + changed.ToLowerInvariant()));
            }

            entry.History.Insert(0, version);
        }

        // The oldest is the version the item was made as.
        entry.CreationTime = version.LastModificationTime;
    });

    private static void OpenHistory(Drawing drawing)
    {
        var (menu, _) = Menus.Open(drawing.Named<Button>("EntryMenu"));
        Menus.Choose(menu, Menus.Item(menu, "HistoryToggle"));
        WindowInput.Drain();
    }

    // Favorites is listed while an item is starred and stays while it is open, so its one item is unstarred there.
    private static void ShowEmptyFavorites(Drawing drawing)
    {
        drawing.Shell.SelectedSidebarRow = drawing.Shell.SidebarRows.OfType<PlaceRow>().Single(place => place.Title == Strings.Favorites);
        WindowInput.Drain();
        drawing.Entries.Selected = Assert.Single(drawing.Entries.Rows);
        WindowInput.Drain();
        WindowInput.Tap(drawing.Window, drawing.Named<Button>("FavoriteItem"));
        // The list still holds the item unstarred there: it is read again, as after a change from elsewhere, and lets go of it once another kind is chosen.
        drawing.Entries.Reload();
        drawing.Entries.ChooseKindCommand.Execute(ItemPlace.Logins);
        drawing.Entries.ChooseKindCommand.Execute(ItemPlace.All);
        WindowInput.Drain();
        Assert.Empty(drawing.Entries.Rows);
    }

    // What a look at this computer finds, which the drawings name and a test never looks for.
    private static void ShowSuggestions(Drawing drawing)
    {
        drawing.Shell.Suggestions.List(
        [
            Found(SetUpKind.QuickUnlock, "fingerprint", Strings.UnlockWithTouchId, Strings.OpenThisVaultWithYourFingerprintAfterItLocks, Strings.TurnOn),
            Found(SetUpKind.Browser, "globe", Strings.FillLoginsInYourBrowser, Strings.InstallOrConnectTheKeypasteExtension, Strings.Connect),
            Found(SetUpKind.AITool, "shield", UseText.LetAsk("Claude Code"), Strings.ItAsksYouEachTimeUnlessYouAllowMore, Strings.Connect),
            Found(SetUpKind.Import, "download", Strings.BringInYourPasswords, Strings.FromOtherAppsOrAFile, Strings.Import),
            Found(SetUpKind.NoteKeys, "file-text", UseText.KeysLeftIn(4), Strings.MoveThemIntoHiddenFields, Strings.Review),
        ]);
        WindowInput.Drain();
        drawing.Shell.Current = Destinations.Of(DestinationKind.Suggestions);
        WindowInput.Drain();

        static Suggestion Found(SetUpKind kind, string icon, string title, string detail, string verb) => new(kind, icon, title, detail, verb, () => Task.CompletedTask);
    }

    // The sample joins a value's lines with spaces and stops where the drawing folds it, so the lines are split again and the folded ones added.
    private static DrawnSample LongFields(DrawnSample sample)
    {
        var folded = sample.Fields!.Any(field => field.Value?.EndsWith(" " + Strings.ShowAll, StringComparison.Ordinal) == true);
        return sample with
        {
            Tables = [.. sample.Tables ?? [], "Location | " + sample.Item!.Sub!.Split(" · ")[^1]],
            Fields = [.. sample.Fields!.Select(field => field.Name switch
            {
                "Signing key" when field.Hidden => field with { Type = nameof(FieldType.Secret) },
                "Signing key" => field with { Value = KeyLines(Whole(field.Value!)), Type = nameof(FieldType.Secret) },
                "Notes" => field with { Value = NoteLines(Whole(field.Value!)) + (folded ? "\n4. Call the provider.\nThe number is on the bill." : string.Empty) },
                _ => field,
            })],
        };

        static string Whole(string value) => Regex.Replace(value, $" ({Regex.Escape(Strings.ShowAll)}|{Regex.Escape(Strings.ShowLess)})$", string.Empty);
        static string NoteLines(string value) => Regex.Replace(value, @"(?<=[.:]) (?=Admin page|If the internet|\d\. [A-Z]|Customer number)", "\n");
    }

    private static string KeyLines(string value)
    {
        var lines = Regex.Matches(value, @"-----[A-Z ]+-----|\S+").Select(match => match.Value).ToList();

        if (lines[^1][0] != '-')
        {
            lines.AddRange(lines[1..4]);
            lines.Add(lines[0].Replace("BEGIN", "END", StringComparison.Ordinal));
        }

        return string.Join('\n', lines);
    }

    private static void ShowAllLines(Drawing drawing)
    {
        WindowInput.Tap(drawing.Window, drawing.Window.GetVisualDescendants().OfType<ShowAllButton>().First(button => button.IsEffectivelyVisible));
        WindowInput.Leave(drawing.Window);
    }

    // The drawing's last field is the one being added, which the vault doesn't hold yet.
    private static DrawnSample WithoutAdded(DrawnSample sample) => sample with { Fields = [.. sample.Fields!.SkipLast(1)], Menus = null };

    private static EditedFieldRow AddField(Drawing drawing, string? name = null)
    {
        if (!drawing.Entries.Detail!.IsEditing)
        {
            drawing.Entries.Detail.EditCommand.Press();
            WindowInput.Drain();
        }

        WindowInput.Tap(drawing.Window, drawing.Named<Button>("AddEditedField"));

        if (name is not null)
        {
            WindowInput.Type(drawing.Window, name);
        }

        return drawing.Entries.Detail.AddedFields[^1];
    }

    private static readonly string _addedKey = "re_9fK2" + "vTq81LmPx4Ws";

    // A key pasted into an added field that has no name yet, which guesses its type.
    private static void AddKey(Drawing drawing)
    {
        var added = AddField(drawing);
        Paste(drawing, added, _addedKey);
    }

    // Pastes into the row's value as the keys do.
    private static void Paste(Drawing drawing, EditedFieldRow row, string text)
    {
        drawing.Clipboard.Plant(text);
        Focus(drawing.Window.GetVisualDescendants().OfType<Control>().First(input => input.Name is "EditedFieldValue" or "EditedFieldText" && input.IsEffectivelyVisible && input.DataContext == row));
        drawing.Window.KeyPressQwerty(PhysicalKey.V, RawInputModifiers.Control);
        drawing.Window.KeyReleaseQwerty(PhysicalKey.V, RawInputModifiers.Control);
        Until(() => row.Value.HasValue || row.Text.Length > 0 || row.Paste.IsOffered);
        WindowInput.Drain();
    }

    private static void OpenTypeMenu(Drawing drawing)
    {
        AddKey(drawing);
        var chip = drawing.Window.GetVisualDescendants().OfType<Button>().Last(button => button.Name == "EditedFieldType" && button.IsEffectivelyVisible);
        WindowInput.Tap(drawing.Window, chip);
        LetThePopoverSettle();
        drawing.Over.Add(TopLevel.GetTopLevel((Control)((Popover)chip.Flyout!).Content!)!);
    }

    // The fields named as a .env file names its lines are the pasted ones.
    private static bool IsPastedLine(DrawnField field) => field.Name.StartsWith("GITHUB_", StringComparison.Ordinal);

    private static DrawnSample WithoutPasted(DrawnSample sample) => sample with { Fields = [.. sample.Fields!.Where(field => !IsPastedLine(field))], Pasted = [.. sample.Fields!.Where(IsPastedLine)] };

    private static void PasteLines(Drawing drawing)
    {
        var added = AddField(drawing);
        Paste(drawing, added, string.Join('\n', drawing.Sample.Pasted.Select(field => $"{field.Name}={ValueOf(field)}")));
    }

    // The item starts in its project's prod, which its drawing takes it out of.
    // The usernames the drawn list offers, each on a login.
    private static void UseUsernames(string path, DrawnSample sample) => ForeignEdit.InFile(path, _master, database =>
    {
        var used = sample.Menus![0].Skip(1).ToList();
        var logins = database.RootGroup.GetEntries(true).Where(entry => entry.Strings.ReadSafe(KeePassLib.PwDefs.UserNameField) == "sam").ToList();

        foreach (var (login, index) in logins.Select((login, index) => (login, index)))
        {
            login.Strings.Set(KeePassLib.PwDefs.UserNameField, new KeePassLib.Security.ProtectedString(false, used[index < used.Count ? index : 0]));
        }
    });

    private static void ListUsernames(Drawing drawing)
    {
        var box = drawing.Window.GetVisualDescendants().OfType<UsernameBox>().Single(box => box.IsEffectivelyVisible);
        drawing.Window.KeyPressQwerty(PhysicalKey.ArrowDown, RawInputModifiers.None);
        drawing.Window.KeyReleaseQwerty(PhysicalKey.ArrowDown, RawInputModifiers.None);
        WindowInput.Drain();
        var list = box.GetVisualDescendants().OfType<Avalonia.Controls.Primitives.Popup>().Single();
        Assert.True(list.IsOpen, "the usernames did not open");
        drawing.Over.Add(TopLevel.GetTopLevel(list.Child!)!);
    }

    // An agent that sees only the folder the item is in, which moving the item to the drawn folder takes out of its sight.
    private static void MoveOutOfSight(Drawing drawing)
    {
        var serving = Assert.IsType<AuthorityStatus.Serving>(drawing.Shell.Authority!.Status);
        var client = Task.Run(async () =>
        {
            var connected = await Keypaste.Core.Ipc.ApproverClient.TryConnectAsync(serving.Endpoint, TimeSpan.FromSeconds(10), CancellationToken.None).ConfigureAwait(false);
            Assert.NotNull(connected);
            Assert.True((await connected.AttachAsync(new Core.Ipc.AttachRequest(drawing.VaultPath) { Client = new Core.Ipc.AttachClient("claude-code", "1", "Claude Code"), Exposure = ["imports/**"] }, CancellationToken.None).ConfigureAwait(false))!.Attached);
            return connected;
        }).GetAwaiter().GetResult();
        drawing.Ended.Add(() => client.DisposeAsync().AsTask().GetAwaiter().GetResult());
        drawing.Clock.Advance(TimeSpan.FromSeconds(1));
        drawing.Shell.EntryActivity?.Refresh();
        WindowInput.Drain();
        Wait(drawing.Entries.MoveChosenAsync("Host"));
        WindowInput.Drain();
    }

    // A certificate the drawn issuer signed, 20 days from its end, with a key of its own; both are made as the picture is, so none is kept.
    private static DrawnSample CertificateItem(DrawnSample sample)
    {
        using var issuerKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var from = _sampleNow.AddDays(-70);
        CertificateRequest authority = new($"CN=\"{sample.Table("Issuer")}\"", issuerKey, HashAlgorithmName.SHA256);
        authority.CertificateExtensions.Add(new X509BasicConstraintsExtension(certificateAuthority: true, hasPathLengthConstraint: false, 0, critical: true));
        using var issuer = authority.CreateSelfSigned(from, _sampleNow.AddYears(5));
        CertificateRequest request = new(sample.Table("Subject")!, key, HashAlgorithmName.SHA256);
        SubjectAlternativeNameBuilder names = new();

        foreach (var name in sample.Table("Names")!.Split(", "))
        {
            names.AddDnsName(name);
        }

        request.CertificateExtensions.Add(names.Build());
        using var certificate = request.Create(issuer, from, new DateTimeOffset(2027, 1, 2, 12, 0, 0, TimeSpan.Zero), [1, 2, 3, 4]);
        return sample with
        {
            Tables = null,
            // The row's "20 days" is how the list says the certificate's end is near.
            List = sample.List! with { Rows = [.. sample.List.Rows!.Select(row => row.Selected ? row with { Name = Title(row), Sub = null } : row)] },
            Fields =
            [
                Secret("Certificate") with { Value = certificate.ExportCertificatePem(), Type = nameof(FieldType.Certificate) },
                Secret("Private key") with { Value = key.ExportPkcs8PrivateKeyPem(), Type = nameof(FieldType.PrivateKey) },
            ],
        };
    }

    // The entry the drawing shows open, changed in the file itself, so its times stay as drawn.
    private static void InOpenEntry(string path, DrawnSample sample, Action<KeePassLib.PwEntry> change) =>
        ForeignEdit.InFile(path, _master, database => change(database.RootGroup.GetEntries(true).Single(entry => entry.Strings.ReadSafe(KeePassLib.PwDefs.TitleField) == sample.Item!.Title)));

    private static void AttachChain(string path, DrawnSample sample) => InOpenEntry(path, sample, entry =>
        entry.Binaries.Set("chain.pem", new KeePassLib.Security.ProtectedBinary(false, System.Text.Encoding.ASCII.GetBytes(new string('0', 3686)))));

    // A passkey as KeePassXC keeps one, which keypaste shows and never makes.
    private static void KeepPasskey(string path, DrawnSample sample) => InOpenEntry(path, sample, entry =>
    {
        entry.Strings.Set("KPEX_PASSKEY_USERNAME", new KeePassLib.Security.ProtectedString(false, Username(sample.Fields)!));
        entry.Strings.Set("KPEX_PASSKEY_RELYING_PARTY", new KeePassLib.Security.ProtectedString(false, sample.Item!.Title));
        entry.Strings.Set("KPEX_PASSKEY_PRIVATE_KEY_PEM", new KeePassLib.Security.ProtectedString(true, "demo-passkey"));
    });

    // The drawing's setup key, typed; the code it gives at the design's clock is the app's to work out, so it isn't the drawn one.
    private static void SetUpCode(Drawing drawing)
    {
        var typed = drawing.Sample.Text.First(run => Regex.IsMatch(run, "^([A-Z2-7]{4} ){3,}[A-Z2-7]{4}$"));
        drawing.Entries.Detail!.BeginSetTotpCommand.Press();
        WindowInput.Drain();
        WindowInput.Type(drawing.Window, typed);
    }

    private static void MarkSupplied(string path, DrawnSample sample)
    {
        using var vault = ClaimedVault.Open(path, _master, new ManualClock(_sampleNow - Ago(sample.Table("Changed"))));
        vault.MarkSuppliedBy(new EntryName(OpenFolder(sample), sample.Item!.Title), sample.Fields![^1].Name, new Core.Approval.TypedMark(string.Empty, "Claude Code", new DateOnly(2026, 12, 14)));
        vault.Save();
    }

    // "Generated 2 days ago" is a value the generator's history keeps for the item.
    private static DrawnSample KeepGenerated(DrawnSample sample)
    {
        const string generated = "Generated ";
        return sample with
        {
            Tables = [.. sample.Tables!.Where(row => !row.StartsWith(generated, StringComparison.Ordinal))],
            Kept = [.. sample.Tables!.Where(row => row.StartsWith(generated, StringComparison.Ordinal))
                .Select(row => new DrawnKept(sample.Item!.Title, TimeZoneInfo.ConvertTime(_sampleNow - Ago(row[generated.Length..].Split(" | ")[0]), TimeZoneInfo.Local).ToString("d MMM yyyy, HH:mm", System.Globalization.CultureInfo.InvariantCulture), Hover: false))],
        };
    }

    // The variables a search found are its project's own items, which the vault keeps apart from the listed ones.
    private static DrawnSample FoundAlone(DrawnSample sample) => sample with { Item = null, List = sample.List! with { Rows = [] }, Tables = null, Found = sample };

    private static void KeepVariables(string path, DrawnSample sample) =>
        KeepVariables(path, sample.Found!, [.. sample.Found!.List!.Rows!.Select(row => row.Sub!.Split(" › ")).Select(place => (place[0], place[1]))], shared: false);

    private static void KeepSharedVariable(string path, DrawnSample sample) =>
        KeepVariables(path, sample.Found!, [(sample.Sidebar!.First(place => place.Section == "Projects").Place, "dev"), (sample.Sidebar!.First(place => place.Section == "Projects").Place, "staging"), ("billing", "prod")], shared: true);

    private static void KeepVariables(string path, DrawnSample found, IReadOnlyList<(string Project, string Stage)> places, bool shared)
    {
        var name = found.Item!.Title;

        using (var vault = ClaimedVault.Open(path, _master))
        {
            var first = new EnvStore(vault).Set(places[0].Project, places[0].Stage, name, "demo-0");
            Assert.Null(first.Refusal);

            foreach (var ((project, stage), index) in places.Select((place, index) => (place, index)).Skip(1))
            {
                if (shared)
                {
                    Assert.True(ProjectTag.TryFor(project, stage, out var tag, out var invalid), invalid);
                    Assert.True(vault.AddTag(vault.ReadEntries().Where(entry => entry.Title == name).Select(EntryName.Of).Single(), tag));
                }
                else
                {
                    Assert.Null(new EnvStore(vault).Set(project, stage, name, $"demo-{index}").Refusal);
                }
            }

            vault.Save();
        }

        ForeignEdit.InFile(path, _master, database =>
        {
            foreach (var (entry, index) in database.RootGroup.GetEntries(true).Where(entry => entry.Strings.Exists(name)).Select((entry, index) => (entry, index)))
            {
                entry.CreationTime = DateTime.TryParse(found.Table("Created"), System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AdjustToUniversal | System.Globalization.DateTimeStyles.AssumeUniversal, out var day) ? day.AddHours(10) : _sampleCreated;
                entry.LastModificationTime = _sampleNow.UtcDateTime - Ago(found.Table("Changed")) - TimeSpan.FromMinutes(index);
                entry.LastAccessTime = entry.LastModificationTime;
            }
        });
    }

    private static void OpenVariable(Drawing drawing)
    {
        var stages = drawing.Sample.Found!.List!.Rows!.Single(row => row.Selected).Sub;
        drawing.Entries.Selected = drawing.Entries.Rows.Single(row => row.BelowLine == stages);
        WindowInput.Drain();
    }

    // A key's row menu, which the app opens on a right-click.
    private static void OpenFieldMenu(Drawing drawing, string field)
    {
        var row = drawing.Row(field);
        var centre = row.TranslatePoint(new Point(row.Bounds.Width / 2, row.Bounds.Height / 2), drawing.Window)!.Value;
        drawing.Window.MouseDown(centre, MouseButton.Right);
        drawing.Window.MouseUp(centre, MouseButton.Right);
        WindowInput.Drain();
        var menu = drawing.Window.GetVisualDescendants().OfType<Control>().Select(Avalonia.Controls.Primitives.FlyoutBase.GetAttachedFlyout).OfType<MenuFlyout>().Single(menu => menu.IsOpen);
        Menus.WaitOutTheEntrance();
        drawing.Over.Add(TopLevel.GetTopLevel(Menus.Presenter(menu))!);
    }

    private const string _sender = "NEWSLETTER_FROM";

    // The sender's address as it was before its last letter was taken off, which the drawing shows typed.
    private static DrawnSample BeforeTyping(DrawnSample sample) => sample with
    {
        Strip = "Claude Code has access until lock",
        Fields = [.. sample.Fields!.Select(field => field.Name == _sender ? field with { Value = field.Value + "v", Plain = true, Editing = false } : field)],
    };

    private static void TypeSender(Drawing drawing)
    {
        drawing.Entries.Detail!.EditCommand.Press();
        WindowInput.Drain();
        Focus(EditInput(drawing.Window, _sender)!);
        drawing.Window.KeyPressQwerty(PhysicalKey.End, RawInputModifiers.None);
        drawing.Window.KeyReleaseQwerty(PhysicalKey.End, RawInputModifiers.None);
        WindowInput.Backspace(drawing.Window, 1);
        WindowInput.Drain();
    }

    private static void SaveEdit(Drawing drawing)
    {
        var saving = drawing.Entries.Detail!.SaveCommand.PressAsync();
        Wait(saving);
        WindowInput.Drain();
    }

    // A vault's save lands beside it and replaces it, so its folder refuses both where a folder can. Gives what lets saves through again.
    private static Action RefuseSaves(string vault)
    {
        if (OperatingSystem.IsWindows())
        {
            File.SetAttributes(vault, FileAttributes.ReadOnly);
            return () => File.SetAttributes(vault, FileAttributes.Normal);
        }

        var directory = Path.GetDirectoryName(vault)!;
        var usual = File.GetUnixFileMode(directory);
        File.SetUnixFileMode(directory, UnixFileMode.UserRead | UnixFileMode.UserExecute);
        return () =>
        {
            if (!OperatingSystem.IsWindows())
            {
                File.SetUnixFileMode(directory, usual);
            }
        };
    }

    // While the item is being edited, a sync tool leaves another device's copy beside the vault and leaves half a file in the vault's place, the change
    // on disk keypaste can't merge; one its password didn't open would lock the vault instead.
    private static void SaveOverAnotherDevice(Drawing drawing)
    {
        TypeSender(drawing);
        File.Copy(drawing.VaultPath, Path.Combine(drawing.Directory, $"{Path.GetFileNameWithoutExtension(drawing.VaultPath)} (conflicted copy 2026-12-13 100000).kdbx"));
        Assert.True(drawing.Session.Read(vault =>
        {
            drawing.Session.ConflictedCopies.Look(vault);
            return drawing.Session.ConflictedCopies.Found.Count == 1;
        }, false));
        var whole = File.ReadAllBytes(drawing.VaultPath);
        File.WriteAllBytes(drawing.VaultPath, whole[..(whole.Length / 2)]);
        SaveEdit(drawing);
    }

    // A save queued behind another of this vault's, held until the frame is drawn.
    private static void ShowSaving(Drawing drawing)
    {
        TypeSender(drawing);
        // Set by hand: the frame is drawn only once no save is running.
        var item = drawing.Entries.Detail!;
        SetDrawnState(item, nameof(item.IsSaving), true);
        SetDrawnState(item, nameof(item.SaveWords), Strings.Saving);
    }

    // The rows of an All vaults list, each in the vault its second line names: Work's in a vault of that name, the rest in the drawing's own.
    private static DrawnSample ByVault(DrawnSample sample)
    {
        DrawnRow Found(DrawnRow row) => row.Sub?.Split(" · ")[0] is "Personal" or "Work" ? row with { Name = Title(row), Sub = null }
            : row.Sub?.StartsWith("username ", StringComparison.Ordinal) == true ? row with { Name = Title(row), Sub = row.Sub["username ".Length..] }
            : row.Sub?.StartsWith("in ", StringComparison.Ordinal) == true ? row with { Name = Title(row), Sub = null, Section = row.Sub["in ".Length..] }
            : row;
        var rows = sample.List!.Rows!.Select((row, at) => row with { Place = at }).ToList();
        return sample with
        {
            List = sample.List with { Rows = [.. rows.Where(row => row.Sub != "Work").Select(Found)] },
            Others = [.. rows.Where(row => row.Sub == "Work").Select(Found)],
        };
    }

    // The finding over the logins that share a password names them under its heading.
    private static DrawnSample SharedByLogins(DrawnSample sample) =>
        ByVault(sample with { Item = sample.Item! with { Logins = ["fabrikam.com", "dashboard.contoso.com", "Host"] } });

    // The drawing shows the first of the finding's rows with its actions, as the pointer over it does.
    private static void HoverFinding(Drawing drawing) =>
        WindowInput.Hover(drawing.Window, drawing.Window.GetVisualDescendants().OfType<FieldRow>().First(row => row.Classes.Contains("boxed") && row.IsEffectivelyVisible));

    // Of the items a search found in every vault, the one the drawing shows open is the vault in view's own.
    private static void OpenOwnFound(Drawing drawing)
    {
        var found = Assert.IsType<EntriesViewModel>(drawing.Shell.Content);
        found.Selected = found.Rows.Single(row => row.Title == drawing.Sample.Item!.Title && row.VaultName == drawing.Sample.Vault);
        WindowInput.Drain();
    }

    private static void SearchThisFolder(Drawing drawing)
    {
        drawing.Shell.SelectedSidebarRow = drawing.Shell.SidebarRows.OfType<FolderRow>().Single(folder => folder.Name == drawing.Sample.List!.Title);
        WindowInput.Drain();
        Focus(drawing.Window.GetVisualDescendants().OfType<TextBox>().Single(box => box.Name == ShellView.SearchName));
        var bar = drawing.Shell.SearchBar;
        var chosen = bar.ScopeChoices.Single(choice => choice.Label == drawing.Sample.Scope);
        chosen.Command.Execute(chosen.Scope);
        WindowInput.Drain();
    }

    // Another app's save of an item in the project's prod leaves out its tag, as the drawing's finding says.
    private static void DropProjectTag(string path, DrawnSample sample)
    {
        var tag = sample.Item!.Title;

        using (var vault = ClaimedVault.Open(path, _master))
        {
            vault.CreateEntry(new VaultEntry { Title = ".env.release" }, [new FieldWrite("RELEASE_KEY", "demo-release", Type: FieldType.Secret)], [tag]);
            vault.Save();
        }

        ForeignEdit.InFile(path, _master, database =>
        {
            var entry = database.RootGroup.GetEntries(true).Single(entry => entry.Strings.ReadSafe(KeePassLib.PwDefs.TitleField) == ".env.release");
            entry.CreateBackup(database);
            entry.Tags.Remove(tag);
            // A save that changes the tags alone is a person's edit; an app that keeps no tags drops them with another change.
            entry.Strings.Set(KeePassLib.PwDefs.NotesField, new KeePassLib.Security.ProtectedString(false, "Changed in another app."));
            entry.LastModificationTime = new DateTime(2026, 12, 12, 18, 20, 0, DateTimeKind.Utc);
        });
    }
}
