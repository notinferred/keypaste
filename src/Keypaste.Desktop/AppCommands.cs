using System.Windows.Input;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.VisualTree;
using Keypaste.Core.Home;
using Keypaste.Core.Recent;
using Keypaste.Core.Settings;
using Keypaste.Desktop.Controls;
using Keypaste.Desktop.Navigation;
using Keypaste.Desktop.Platform;
using Keypaste.Desktop.Presentation;
using Keypaste.Desktop.Resources;
using Keypaste.Desktop.Session;
using Keypaste.Desktop.ViewModels.Agents;
using Keypaste.Desktop.ViewModels.Items;
using Keypaste.Desktop.ViewModels.Projects;
using Keypaste.Desktop.ViewModels.Search;
using Keypaste.Desktop.ViewModels.Security;
using Keypaste.Desktop.ViewModels.Settings;
using Keypaste.Desktop.ViewModels.Shell;
using Keypaste.Desktop.ViewModels.Vaults;
using Keypaste.Desktop.Views.Items;
using Keypaste.Desktop.Views.Shell;

namespace Keypaste.Desktop;

/// <summary>What the commands act on: the running app's objects, or a test's.</summary>
internal sealed class AppCommandHost
{
    internal required AppVaultSession Session { get; init; }

    /// <summary>Every vault open in the app, which Lock locks together; null where only <see cref="Session"/> is.</summary>
    internal OpenVaults? Vaults { get; init; }

    internal required Func<ShellViewModel?> Shell { get; init; }

    /// <summary>The unlock screen while it is the one showing.</summary>
    internal required Func<UnlockViewModel?> Unlock { get; init; }

    internal Func<Window?> Window { get; init; } = static () => null;

    /// <summary>The control the Edit commands act on; the window's focus unless the window keeps it while a menu is open.</summary>
    internal Func<IInputElement?>? Focused { get; init; }

    internal string? Home { get; init; }

    internal Action? About { get; init; }

    internal Action? Quit { get; init; }

    /// <summary>With a vault open, locks it and then opens the picker, or offers the file named, on the unlock screen.</summary>
    internal Action<string?>? OpenAnother { get; init; }

    internal Action? OpenWindow { get; init; }

    /// <summary>Whether the generator's window has the keyboard, which leaves the app only Lock and Quit.</summary>
    internal Func<bool>? IsInGenerator { get; init; }

    /// <summary>Brings keypaste in front of the app in use, for what the person picks while another app has the keyboard.</summary>
    internal Action? ComeForward { get; init; }

    /// <summary>Brings a waiting prompt forward through its own disarming path; false when none waits.</summary>
    internal Func<bool>? ShowPrompt { get; init; }

    internal Action<Uri>? OpenWeb { get; init; }

    internal Action? Hide { get; init; }

    internal Action? HideOthers { get; init; }

    internal Action? ShowAll { get; init; }

    /// <summary>Brings keypaste forward with its search ready, as the search shortcut and the tray's Search… do.</summary>
    internal Action? Search { get; init; }

    /// <summary>The app's updates, whose Update to … the app menu shows while a release is offered, installing it at once.</summary>
    internal AppUpdates? Updates { get; init; }
}

/// <summary>
/// The app's commands, each written once, for the macOS menu bar and Dock menu, the menu button on Windows and Linux,
/// and the window's chords.
/// </summary>
/// <remarks>
/// On macOS an enabled menu item takes its chord before any control sees it, and a disabled one lets it through, so
/// the Edit commands act on the focused control themselves and are on only while it can act, and every command a
/// chord also reaches asks the same question here as there.
/// </remarks>
internal sealed class AppCommands : IShellMenus
{
    internal static string ImportHeader => Strings.ImportFromAnotherAppLabel;
    internal static string GenerateHeader => Strings.GeneratePasswordXf22f07;
    internal const string HelpAddress = "https://keypaste.com/help/";
    internal const string ProblemAddress = "https://github.com/notinferred/keypaste/issues";

    private static readonly AppMenuSeparator _line = new();

    /// <summary>Duplicate's keys, as the item's ⋯ menu shows them.</summary>
    public static KeyGesture DuplicateShown => DuplicateKeys(DrawnSystem.IsMac);

    /// <summary>Move to Trash's keys, as the item's ⋯ menu shows them.</summary>
    public static KeyGesture DeleteShown => DeleteKeys(DrawnSystem.IsMac);

    private readonly AppCommandHost _host;
    private readonly AppCommand _openVault;
    private readonly AppCommand _delete;
    private readonly AppCommand _sidebar;
    private readonly IReadOnlyList<AppMenuEntry> _itemMenu;
    private readonly IReadOnlyList<AppMenuEntry> _severalItemsMenu;
    private readonly IReadOnlyList<AppMenuEntry> _trashMenu;
    private readonly IReadOnlyList<AppMenuEntry> _revisionMenu;
    private readonly IReadOnlyList<AppMenuEntry> _vaultMenu;
    private readonly IReadOnlyList<AppMenuEntry> _projectMenu;
    private readonly IReadOnlyList<AppMenuEntry> _agentMenu;
    private readonly IReadOnlyList<AppCommand> _fieldActions;
    private readonly IReadOnlyList<AppCommand> _fieldKey;
    private readonly IReadOnlyList<AppCommand> _fieldMore;
    private readonly IReadOnlyList<AppMenuEntry> _attachmentMenu;
    private readonly IReadOnlyList<AppMenuEntry> _linkMenu;
    private readonly IReadOnlyList<AppMenuEntry> _reportMenu;
    private readonly IReadOnlyList<AppMenuEntry> _noteKeyMenu;
    private readonly IReadOnlyList<AppMenuEntry> _lostTagMenu;
    private readonly IReadOnlyList<AppMenuEntry> _weakPasswordMenu;
    private readonly IReadOnlyList<AppMenuEntry> _reminderMenu;
    private readonly IReadOnlyList<AppMenuEntry> _pairingMenu;
    private readonly IReadOnlyList<AppMenuEntry> _browserHostMenu;
    private readonly IReadOnlyList<AppMenuEntry> _folderMenu;
    private readonly IReadOnlyList<AppMenuEntry> _smartGroupMenu;

    // The row a context menu was opened on, for the rows that cannot be chosen without opening them.
    private object? _context;

    internal AppCommands(AppCommandHost host, bool? mac = null)
    {
        ArgumentNullException.ThrowIfNull(host);

        _host = host;
        Mac = mac ?? DrawnSystem.IsMac;
        var command = Mac ? KeyModifiers.Meta : KeyModifiers.Control;
        KeyGesture[] Chord(Key key, KeyModifiers also = KeyModifiers.None) => [new(key, command | also)];

        var about = new AppCommand(Strings.AboutKeypaste, [], () => host.About is not null && (host.Shell() is null || Unmodal() is not null), () => host.About?.Invoke());

        // Shown only while a release is offered; it does what the notice's and Settings' Update now do, naming the version since a menu has no notice beside it.
        var update = new AppCommand(Strings.UpdateToValue, [], () => host.Updates?.UpdateCommand.CanExecute(null) == true, () => host.Updates?.UpdateCommand.Execute(null))
        {
            Says = () => host.Updates?.UpdateHeader ?? Strings.UpdateToValue,
            Shows = () => host.Updates?.OffersUpdateNow == true,
        };

        if (host.Updates is { } updates)
        {
            updates.Changed += update.Reword;
        }

        var settings = new AppCommand(Strings.SettingsLabel, Chord(Key.OemComma), () => Unmodal() is not null, () => Go(DestinationKind.Settings));
        var quit = new AppCommand(Strings.QuitKeypaste, Chord(Key.Q), () => host.Quit is not null, () => host.Quit?.Invoke());
        AppMenu = Mac
            ?
            [
                about, update, _line, settings, _line,
                new AppCommand(Strings.HideKeypaste, Chord(Key.H), () => host.Hide is not null, () => host.Hide?.Invoke()),
                new AppCommand(Strings.HideOthers, Chord(Key.H, KeyModifiers.Alt), () => host.HideOthers is not null, () => host.HideOthers?.Invoke()),
                new AppCommand(Strings.ShowAll, [], () => host.ShowAll is not null, () => host.ShowAll?.Invoke()),
                _line, quit,
            ]
            : [about, update, _line, settings, _line, quit];

        _openVault = new AppCommand(Strings.OpenVault, Chord(Key.O), CanOpenVault, () => OpenVault(null));
        var lockNow = new AppCommand(
            Strings.LockLabel,
            Chord(Key.L),
            () => host.Vaults is { } vaults ? vaults.CanLock : host.Session.CanLock,
            () =>
            {
                void Lock() => _ = host.Vaults is { } vaults ? vaults.LockAllAsync(VaultLockReason.Manual) : host.Session.LockAsync(VaultLockReason.Manual);

                // A received share that will not open again, and changes not saved, are asked about first.
                if (host.Shell() is { } shell)
                {
                    if (shell.LockAtPersonsAct(Lock))
                    {
                        host.OpenWindow?.Invoke();
                    }
                }
                else
                {
                    Lock();
                }
            });
        var removePairing = Routed(Strings.RemovePairing, () => Settings()?.BrowserFill, browser => browser.AskRemoveCommand, _ => Target<PairingItem>()) with { Icon = "trash", IsDestructive = true };
        var changeBrowserHost = Routed(Strings.TurnOnForThisBrowser, () => Settings()?.BrowserHosts, hosts => hosts.ChangeCommand, _ => Target<BrowserHostRow>()) with { Icon = "globe", Says = () => Target<BrowserHostRow>()?.ActionName ?? Strings.TurnOnForThisBrowser };
        var newProject = Routed(Strings.NewProjectLabel, Unmodal, shell => shell.NewProjectCommand);
        var importFromAnotherApp = new AppCommand(ImportHeader, [], CanImport, () => Unmodal()?.ImportCommand.Press());
        var importEnv = new AppCommand(Strings.ImportEnvLabel, [], () => Unmodal()?.ImportEnvCommand.CanExecute(null) == true, () => Unmodal()?.ImportEnvCommand.Press());
        var file = new AppMenuGroup(Strings.FileMenu,
        [
            new AppCommand(Strings.NewItemLabel, Chord(Key.N), () => Unmodal() is { ShowsVaultActions: true, CanAdd: true }, OpenNewMenu),
            Folder(Strings.NewItemByKind, [.. TemplateChoice.All.Select(kind => new AppCommand(kind.MenuLabel, [], () => Unmodal() is { CanAdd: true }, () => Unmodal()?.NewItemOfKindCommand.Press(kind.Template)))]),
            newProject,
            Routed(Strings.NewFolderLabel, Unmodal, shell => shell.NewFolderCommand),
            // ⌥⌘G on macOS, as Generate's tooltip and the tray name it; elsewhere none, since Windows reports AltGr as Ctrl+Alt.
            new AppCommand(GenerateHeader, Mac ? Chord(Key.G, KeyModifiers.Alt) : [], () => Unmodal() is { CanAdd: true }, () => Unmodal()?.OpenGeneratorCommand.Press()),
            new AppCommand(Strings.GeneratorHistoryMenuLabel, [], () => Unmodal() is not null, () => Unmodal()?.OpenGeneratorHistoryCommand.Press()),
            _line,
            _openVault,
            new AppSubmenu(Strings.OpenRecent, RecentEntries),
            Routed(Strings.AddVaultLabel, () => Unmodal() is { Vaults: not null } shell ? shell : null, shell => shell.OpenVaultCommand),
            Routed(Strings.CreateAVault, OpeningScreen, unlock => unlock.StartCreateCommand),
            Routed(Strings.RestoreABackupLabel, OpeningScreen, unlock => unlock.StartRestoreCommand),
            Routed(Strings.Reload, () => Unmodal() is { HasVaultChanged: true, OffersReload: true } shell ? shell : null, shell => shell.ReloadCommand),
            _line,
            new AppCommand(Strings.CloseWindow, Chord(Key.W), () => host.Window() is { IsVisible: true }, () => host.Window()?.Close()),
            lockNow,
            _line,
            importFromAnotherApp,
            importEnv,
            Routed(Strings.OpenShareLink, Unmodal, shell => shell.OpenShareLinkCommand),
            new AppCommand(Strings.ExportLabel, [], () => Unmodal() is { } shell && shell.ExportCommand.CanExecute(null), () => Unmodal()?.ExportCommand.Execute(null)),
            _line,
            Folder(
                Strings.ThisComputer,
                Routed(Strings.UseThisVaultForAgentsAndTheXb47c9a, Settings, settings => settings.UseThisVaultCommand),
                Routed(Strings.LinkTheKeypasteCommand, Settings, settings => settings.LinkCliCommand),
                Routed(Strings.ReplaceTheOtherKeypaste, () => Settings() is { OffersCliReplace: true } settings ? settings : null, settings => settings.BeginReplaceCliCommand),
                removePairing,
                changeBrowserHost,
                Routed(Strings.ForgetRecentVaults, () => Settings() is { IsConfirmingForgetAll: false } settings ? settings : null, settings => settings.AskForgetAllCommand)),
            Folder(
                Strings.KeypasteAccount,
                Routed(Strings.SignOut, () => Settings()?.Account, account => account.SignOutCommand),
                Routed(Strings.SignOutOfEveryComputerEllipsis, () => Settings()?.Account, account => account.AskSignOutEverywhereCommand)),
        ]);

        _delete = new AppCommand(Strings.Delete, [DeleteKeys(Mac)], CanDelete, Delete) { OncePerPress = true };
        var edit = new AppMenuGroup(Strings.EditMenu,
        [
            new AppCommand(Strings.Undo, Chord(Key.Z), () => CanUndo(text: true), Undo) { ChordCanRun = () => CanUndo(text: false) },
            new AppCommand(Strings.Redo, Chord(Key.Z, KeyModifiers.Shift), () => Text() is { CanRedo: true }, () => Text()?.Redo()) { ChordCanRun = static () => false },
            _line,
            new AppCommand(Strings.Cut, Chord(Key.X), () => Text() is { CanCut: true }, () => Text()?.Cut()) { ChordCanRun = static () => false },
            new AppCommand(Strings.Copy, Chord(Key.C), () => CanCopy(text: true), Copy) { ChordCanRun = () => CanCopy(text: false) },
            new AppCommand(Strings.Paste, Chord(Key.V), CanPaste, Paste) { ChordCanRun = () => FocusedKey() is not null },
            new AppCommand(Strings.SelectAll, Chord(Key.A), CanSelectAll, SelectAll) { ChordCanRun = static () => false },
            _delete,
            _line,
            new AppCommand(
                Strings.FindMenu,
                Mac ? [new(Key.F, command), new(Key.F, command | KeyModifiers.Alt), new(Key.K, command)] : [new(Key.F, command), new(Key.K, command)],
                () => Unmodal() is not null,
                () => Unmodal()?.FocusSearch()),
            Routed(Strings.ClearSearch, () => Items() is { IsSearching: true } items ? items : null, items => items.ClearSearchCommand),
            _line,
            Routed(Strings.ClearTheClipboardNow, () => Unmodal()?.Clipboard is { IsCounting: true } clipboard ? clipboard : null, clipboard => clipboard.ClearNowCommand),
        ]);

        AppMenuEntry[] places =
        [
            .. Destinations.Places.Select(place => new AppCommand(
                place.Title,
                [new(DigitKey(place.Shortcut), command), new(NumPadKey(place.Shortcut), command)],
                () => Unmodal() is not null,
                () => Unmodal()?.GoTo(place.Shortcut))),
        ];

        // ⌃⌘S is macOS's own chord for this; Windows and Linux have none, and no chord there can hold Alt.
        _sidebar = new AppCommand(Strings.HideSidebar, Mac ? [new(Key.S, KeyModifiers.Meta | KeyModifiers.Control)] : Chord(Key.B), () => Unmodal() is not null, () => Unmodal()?.ToggleSidebar())
        {
            Says = () => host.Shell() is { SidebarHidden: true } ? Strings.ShowSidebar : Strings.HideSidebar,
        };


        var resetTable = new AppCommand(Strings.ResetListOrder, [], () => Unmodal()?.TableInView is { IsOwnWay: false }, () => Unmodal()?.TableInView?.Reset());

        // The keyboard's plus is shifted on some layouts, and a chord matches exactly its modifiers.
        AppMenuEntry[] zoom =
        [
            new AppCommand(Strings.ZoomIn, [new(Key.OemPlus, command), new(Key.OemPlus, command | KeyModifiers.Shift), new(Key.Add, command)], () => WindowShows() && InterfaceZoom.CanEnlarge, InterfaceZoom.Enlarge),
            new AppCommand(Strings.ZoomOut, [new(Key.OemMinus, command), new(Key.Subtract, command)], () => WindowShows() && InterfaceZoom.CanReduce, InterfaceZoom.Reduce),
            new AppCommand(Strings.ActualSize, [new(Key.D0, command), new(Key.NumPad0, command)], () => WindowShows() && InterfaceZoom.CanReduce, InterfaceZoom.ActualSize),
        ];

        var screens = Folder(
            Strings.SettingsScreens,
            [.. Destinations.All.Where(screen => screen.Parent is DestinationKind.Settings).Select(screen => new AppCommand(screen.Title, [], () => Unmodal() is not null, () => Go(screen.Kind)))]);

        var back = Routed(Strings.Back, Unmodal, shell => shell.BackCommand);

        // macOS adds its own Enter Full Screen, with ⌃⌘F, to a menu called View, so only the other platforms get one.
        AppCommand fullScreen = new(Strings.EnterFullScreen, [new(Key.F11)], () => host.Window() is { IsVisible: true }, ToggleFullScreen)
        {
            Says = () => host.Window()?.WindowState == WindowState.FullScreen ? Strings.ExitFullScreen : Strings.EnterFullScreen,
        };
        var view = new AppMenuGroup(Strings.ViewMenu, Mac
            ? [.. places, screens, back, _line, _sidebar, resetTable, _line, .. zoom]
            : [.. places, screens, back, _line, _sidebar, fullScreen, resetTable, _line, .. zoom]);

        // Zoom, ⌘M and Bring All to Front are macOS's; Windows and Linux maximize a window, and have no chord for minimizing it.
        var window = new AppMenuGroup(Strings.WindowMenu, Mac
            ?
            [
                new AppCommand(Strings.Minimize, Chord(Key.M), () => host.Window() is { IsVisible: true }, () => SetState(WindowState.Minimized)),
                new AppCommand(Strings.Zoom, [], () => host.Window() is { IsVisible: true }, Zoom),
                _line,
                new AppCommand(Strings.BringAllToFront, [], () => host.OpenWindow is not null, BringAllToFront),
            ]
            :
            [
                new AppCommand(Strings.Minimize, [], () => host.Window() is { IsVisible: true }, () => SetState(WindowState.Minimized)),
                new AppCommand(Strings.Maximize, [], () => host.Window() is { IsVisible: true }, Zoom)
                {
                    Says = () => host.Window()?.WindowState == WindowState.Maximized ? Strings.RestoreWindowSize : Strings.Maximize,
                },
            ]);

        var help = new AppMenuGroup(Strings.HelpMenu,
        [
            new AppCommand(Strings.KeypasteHelp, [], () => host.OpenWeb is not null, () => host.OpenWeb?.Invoke(new Uri(HelpAddress))),
            new AppCommand(Strings.ReportAProblem, [], () => host.OpenWeb is not null, () => host.OpenWeb?.Invoke(new Uri(ProblemAddress))),
            _line,
            new AppCommand(Strings.UninstallKeypasteEllipsis, [], CanAskRemoval, AskRemoval),
        ]);

        // Neither chord means anything to a text field, and neither holds Alt, which Windows reads as AltGr.
        var copyUsername = Routed(Strings.CopyUsername, OnlyItem, detail => detail.CopyUsernameCommand) with { Icon = "user", Keys = Chord(Key.C, KeyModifiers.Shift), ChordCanRun = () => !SearchHandsBack() && OnlyItem() is { } detail && detail.CopyUsernameCommand.CanExecute(null) };
        var copyPassword = Routed(Strings.CopyPassword, OnlyItem, detail => detail.CopyPasswordCommand) with { Icon = "password" };
        var copyUrl = Routed(Strings.CopyUrl, OnlyItem, detail => detail.CopyUrlCommand) with { Icon = "globe" };
        var copyReference = Routed(Strings.CopyReference, OnlyItem, detail => detail.CopyReferenceCommand) with { Icon = "link" };
        var openUrl = Routed(Strings.OpenUrl, OnlyItem, detail => detail.OpenUrlCommand);
        var rotate = Routed(Strings.Rotate, OnlyItem, detail => detail.GeneratePasswordCommand) with { Icon = "dice" };
        var addTotp = Routed(Strings.AddOneTimeCode, () => OnlyItemOutOfEdit() is { CanAddTotp: true } detail ? detail : null, detail => detail.BeginSetTotpCommand);
        var replaceTotp = Routed(Strings.ReplaceTheOneTimeCode, () => OnlyItemOutOfEdit() is { CanAddTotp: false } detail ? detail : null, detail => detail.BeginSetTotpCommand);
        var removeTotp = Routed(Strings.RemoveTheOneTimeCode, OnlyItemOutOfEdit, detail => detail.BeginRemoveTotpCommand);
        var changeKind = Folder(Strings.ChangeKind, [.. TemplateChoice.Kept.Select(kind => Routed(kind.Label, OnlyItemOutOfEdit, detail => detail.ChangeKindCommand, _ => kind))]);
        var history = Routed(Strings.ShowHistory, OnlyItemOutOfEdit, detail => detail.History.ToggleCommand) with { Says = () => PaneOutOfEdit()?.History.ToggleLabel ?? Strings.ShowHistory };
        var addField = Routed(Strings.AddFieldLabel, OnlyItemOutOfEdit, detail => detail.BeginAddFieldCommand);
        var addAttachment = Routed(Strings.AddAttachmentLabel, OnlyItemOutOfEdit, detail => detail.Attachments.AddCommand);
        var editFields = Routed(Strings.EditFieldsLabel, OnlyItem, detail => detail.EditCommand);
        var duplicateRow = Routed(Strings.Duplicate, ItemsInView, items => items.DuplicateCommand) with { Icon = "copy", Keys = [DuplicateKeys(Mac)] };
        // The menu bar's takes the chord, so it is off while a field or an edit holds the keyboard; the right-click row shows the chord and always runs.
        var duplicate = duplicateRow with { CanRun = () => !InField() && Pane() is not { IsEditing: true } && duplicateRow.CanRun(), OncePerPress = true };
        var share = Routed(Strings.Share, Unmodal, shell => shell.ShareCommand, _ => OnlyItem()?.Name);
        var restore = Routed(Strings.Restore, Trash, trash => trash.RestoreCommand) with { Icon = "restore" };
        var purge = Routed(Strings.DeleteForever, Trash, trash => trash.PurgeCommand) with { Icon = "trash", IsDestructive = true };
        var copyTotp = Routed(Strings.CopyTheTOTPCode, () => OnlyItemOutOfEdit()?.Totp, totp => totp.CopyCommand) with { Icon = "one-time-code", Keys = Chord(Key.T), ChordCanRun = () => !SearchHandsBack() && OnlyItemOutOfEdit()?.Totp is { } totp && totp.CopyCommand.CanExecute(null) };
        var copyRevision = Routed(Strings.CopyThisRevisionsPassword, () => PaneOutOfEdit()?.History.Selected, revision => revision.CopyPasswordCommand) with { Icon = "copy" };
        var restoreRevision = Routed(Strings.RestoreThisRevision, PaneOutOfEdit, detail => detail.History.RestoreCommand) with { Icon = "restore" };
        var emptyTrash = Routed(Strings.EmptyTrash, Trash, trash => trash.EmptyCommand) with { Icon = "trash", IsDestructive = true };
        var copyField = Routed(Strings.CopyValueMenu, Field, field => field.CopyValueCommand) with { Icon = "copy" };
        var generateField = Routed(Strings.GenerateValueLabel, Field, field => field.GenerateCommand) with { Icon = "dice" };
        var pasteKey = Routed(Strings.PasteAPrivateKey, () => Items() is not null && Target<EntryFieldRow>() is { PasteKeyCommand: not null } key ? key : null, key => key.PasteKeyCommand!) with { Icon = "file-text" };
        var importKey = Routed(Strings.ImportAFile, () => Items() is not null && Target<EntryFieldRow>() is { ImportKeyCommand: not null } key ? key : null, key => key.ImportKeyCommand!) with { Icon = "upload" };
        var typePopover = Routed(Strings.TypeMenuItem, () => Items() is not null && Target<ItemField>() is { TypePopoverCommand: not null } field ? field : null, field => field.TypePopoverCommand!) with { Icon = "sliders" };
        var removeField = Routed(Strings.DeleteField, RemovableField, field => field.RemoveCommand!) with { Icon = "trash", IsDestructive = true };
        var saveAttachment = Routed(Strings.SaveAttachmentLabel, Attachment, attachment => attachment.SaveCommand) with { Icon = "download" };
        var replaceAttachment = Routed(Strings.ReplaceAttachmentLabel, Attachment, attachment => attachment.ReplaceCommand) with { Icon = "refresh-cw" };
        var removeAttachment = Routed(Strings.RemoveAttachment, Attachment, attachment => attachment.RemoveCommand) with { Icon = "trash", IsDestructive = true };
        var addKey = Routed(Strings.NewKeyLabel, Project, project => project.Table.AddKeyCommand) with { Icon = "plus" };
        var copyCell = new AppCommand(Strings.CopyValueMenu, [], () => Cell() is { HasValue: true, NeedsAChoice: false, Gives: true }, () => Project()?.Table.CopyCommand.Execute(Cell())) { Icon = "copy" };
        var copyEnvironment = new AppCommand(Strings.CopyAsDotEnv, [], () => EnvironmentInView() is not null, () => _ = Project()?.Copy.CopyAsync(EnvironmentInView()!)) { Icon = "copy" };
        var removeKey = new AppCommand(Strings.RemoveKey, [], () => Cell() is { Row.IsRemoved: false } && Project()?.Table.RemoveKeyCommand.CanExecute(null) == true, () => Project()?.Table.RemoveKeyCommand.Execute(Cell()?.Row)) { Icon = "trash", IsDestructive = true };
        var pasteDotEnv = Routed(Strings.PasteDotEnvLabel, Project, project => project.Table.PasteCommand) with { Icon = "clipboard-check" };
        var renameProject = OfProject(Strings.RenameProjectLabel, project => project.BeginRenameCommand) with { Icon = "pencil" };
        var deleteProject = OfProject(Strings.DeleteProjectLabel, project => project.BeginDeleteCommand) with { Icon = "trash", IsDestructive = true };
        var importIntoProject = Routed(Strings.ImportEnvLabel, Project, project => project.ImportFileCommand) with { Icon = "file-input" };
        var repair = OnAgent(Strings.RepairLabel, (agents, agent) => agents.Repair(agent)) with { Icon = "refresh-cw" };
        var disconnect = OnAgent(Strings.DisconnectLabel, (agents, agent) => agents.Disconnect(agent)) with { Icon = "log-out", IsDestructive = true };
        var showPrompt = Routed(Strings.ShowThePrompt, () => Agents()?.WaitingForYou?.Rows is [var oldest, ..] ? oldest : null, row => row.OpenCommand);
        var openActivity = new AppCommand(Strings.Activity, [], () => Agents() is not null, () => Agents()?.ShowLog());
        var checkLog = Routed(Strings.CheckLogIntegrity, Log, log => log.VerifyCommand);
        var refreshLog = Routed(Strings.Refresh, Log, log => log.RefreshCommand);
        var copyHash = Routed(Strings.CopyLatestHash, Log, log => log.CopyHashCommand);
        var showWholeLog = Routed(Strings.ShowAll, () => Log() is { OffersShowAll: true } log ? log : null, log => log.ShowWholeLogCommand);
        var moveNoteKey = Routed(Strings.MoveToFields, () => Recommendations() is not null && Target<RecommendationRow>() is { NeedsReview: true } row ? row : null, row => row.MoveCommand) with { Icon = "folder-input" };
        var moveNoteKeyToStage = Routed(Strings.MoveToStage, () => Recommendations() is not null && Target<RecommendationRow>() is { NeedsReview: true } row ? row : null, row => row.AskMoveToStageCommand) with { Icon = "box" };
        var restoreLostTag = Routed(Strings.RestoreTag, () => Recommendations() is not null && Target<LostTagRow>() is { NeedsReview: true } row ? row : null, row => row.RestoreCommand) with { Icon = "tag" };
        var openFindingItem = Routed(
            Strings.OpenItem,
            () => Recommendations() is null ? null : Target<IRecommendationRow>()?.OpenCommand,
            open => open) with
        {
            Icon = "external-link",
        };
        var openReminderPage = Routed(Strings.OpenUrl, () => Recommendations() is not null ? Target<ReminderRow>() : null, row => row.OpenPageCommand) with { Icon = "globe", Says = () => Target<ReminderRow>()?.PageLabel ?? Strings.OpenUrl };
        var dismissFinding = Routed(Strings.Dismiss, () => Finding() is { NeedsReview: true } finding ? finding : null, finding => finding.DismissCommand) with { Icon = "x" };
        var reviewFindingAgain = Routed(Strings.ReviewAgain, () => Finding() is { IsDismissed: true } finding ? finding : null, finding => finding.ReviewAgainCommand) with { Icon = "restore" };
        var selectAllFindings = Routed(Strings.SelectAll, () => Recommendations() is { OffersBulkMove: true } recommendations ? recommendations : null, recommendations => recommendations.SelectAllCommand);
        var moveSelectedFindings = Routed(Strings.MoveSelected, () => Recommendations() is { HasSelectedKeys: true } recommendations ? recommendations : null, recommendations => recommendations.MoveSelectedCommand);
        var checkLinks = Routed(Strings.CheckStatus, Links, links => links.RefreshCommand) with { Icon = "refresh-cw" };
        var revokeLink = Routed(Strings.RevokeLink, Links, links => links.RevokeRowCommand, _ => Target<SharingRow>()) with { Icon = "x", IsDestructive = true, Says = () => Target<SharingRow>()?.RevokeLabel ?? Strings.RevokeLink };
        var deleteReport = Routed(Strings.DeleteReport, () => Unmodal()?.Content is DiagnosticsViewModel ? Target<CrashReportRow>() : null, report => report.AskDeleteCommand) with { Icon = "trash", IsDestructive = true };

        var moveToFolder = new AppSubmenu(Strings.MoveToFolder, MoveToFolderEntries) { Icon = "folder-input" };
        // An item's right-click menu, on its list row or its pane: its copies, then exactly the ⋯ menu's rows (311).
        var historyRow = Routed(Strings.History, PaneOutOfEdit, detail => detail.History.ToggleCommand) with { Icon = "history" };
        var rotateRow = Routed(Strings.Rotate, OnlyItem, detail => detail.GeneratePasswordCommand) with { Icon = "dice", Shows = () => Pane() is not { HasPassword: false } };
        var addTag = Routed(Strings.AddTag, () => PaneOutOfEdit() is { OffersAddTag: true } detail ? detail : null, detail => detail.EditCommand, _ => NewItemField.Tags) with { Icon = "tag", Shows = () => Pane() is not { OffersAddTag: false } };
        var moveToTrash = Routed(Strings.MoveToTrash, ItemsInView, items => items.DeleteCommand) with { Icon = "trash", IsDestructive = true, Keys = [DeleteKeys(Mac)], Says = () => Pane()?.DeleteLabel ?? Strings.MoveToTrash };
        var importAsVariables = Routed(Strings.ImportAsVariablesEllipsis, PaneOutOfEdit, detail => detail.ImportVariablesCommand) with { Icon = "braces" };
        _itemMenu = [copyUsername, copyPassword, copyTotp, copyUrl, _line, historyRow, rotateRow, addTag, duplicateRow, moveToFolder, importAsVariables, copyReference, _line, moveToTrash];
        // With several items highlighted, only what acts on them all.
        _severalItemsMenu = [duplicateRow, moveToFolder, _line, moveToTrash];
        _trashMenu = [restore, _line, purge, emptyTrash];
        _revisionMenu = [copyRevision, restoreRevision];
        _vaultMenu =
        [
            new AppCommand(Strings.NewFolderLabel, [], () => Unmodal() is not null && Target<VaultRow>() is { IsLocked: false, Vault.CanChange: true }, () => Unmodal()?.NewFolder(Target<VaultRow>()?.Vault)) { Icon = "folder-plus" },
            new AppCommand(Strings.NewSmartGroupLabel, [], () => Unmodal() is not null && Target<VaultRow>() is { IsLocked: false, Vault.CanChange: true }, () => Unmodal()?.BeginSmartGroup(Target<VaultRow>()!.Vault, null)) { Icon = "search" },
            _line,
            new AppCommand(Strings.LockThisVault, [], () => Unmodal() is not null && Target<VaultRow>() is { IsLocked: false }, LockVault) { Icon = "lock" },
            _line,
            new AppCommand(Strings.CloseVault, [], () => Unmodal() is { Vaults: not null } && Target<VaultRow>() is not null, CloseVault) { Icon = "x" },
        ];
        _folderMenu =
        [
            new AppCommand(Strings.RenameFolderLabel, [], () => Unmodal() is not null && Target<FolderRow>() is { Vault.CanChange: true }, () => Unmodal()?.RenameFolder(Target<FolderRow>()!)) { Icon = "folder-pen" },
            _line,
            new AppCommand(Strings.DeleteFolderLabel, [], () => Unmodal() is not null && Target<FolderRow>() is { Vault.CanChange: true }, () => Unmodal()?.DeleteFolder(Target<FolderRow>()!)) { Icon = "trash", IsDestructive = true },
        ];
        _smartGroupMenu =
        [
            new AppCommand(Strings.EditSmartGroupLabel, [], () => Unmodal() is not null && Target<SmartGroupRow>() is { Vault.CanChange: true }, () => Unmodal()?.BeginSmartGroup(Target<SmartGroupRow>()!.Vault, Target<SmartGroupRow>()!.Group)) { Icon = "pencil" },
            _line,
            new AppCommand(Strings.DeleteSmartGroup, [], () => Unmodal() is not null && Target<SmartGroupRow>() is { Vault.CanChange: true }, () => ForgetIn(shell => shell.DeleteSmartGroupAsync(Target<SmartGroupRow>()!.Vault, Target<SmartGroupRow>()!.Group))) { Icon = "trash", IsDestructive = true },
        ];
        _projectMenu = [renameProject, deleteProject];
        _agentMenu = [repair, _line, disconnect];
        // Copy, Reveal and Edit do what their keys do on the row, so the keys shown are the ones that work there. Copy name shows none: ⇧⌘C copies the username.
        _fieldActions =
        [
            OnRow(Strings.Copy, RowKeys.CanCopy, RowKeys.Copy) with { Icon = "copy", Keys = [new(Key.Enter)] },
            OnRow(Strings.Reveal, RowKeys.CanReveal, RowKeys.Reveal) with { Icon = "eye", Keys = Chord(Key.R) },
            OnRow(Strings.Edit, row => RowKeys.GetEdit(row)?.CanExecute(null) == true, EditFrom) with { Icon = "pencil", Keys = Chord(Key.E) },
            Routed(Strings.CopyName, () => Items() is not null ? Target<ItemField>() : null, field => field.CopyNameCommand) with { Icon = "copy" },
        ];
        _fieldKey = [pasteKey with { Keys = Chord(Key.V) }, importKey];
        _fieldMore = [generateField, typePopover, removeField];
        _attachmentMenu = [saveAttachment, replaceAttachment, _line, removeAttachment];
        _linkMenu = [checkLinks, _line, revokeLink];
        _reportMenu = [deleteReport];
        _noteKeyMenu = [openFindingItem, moveNoteKey, moveNoteKeyToStage, _line, dismissFinding, reviewFindingAgain];
        _lostTagMenu = [openFindingItem, restoreLostTag, _line, dismissFinding, reviewFindingAgain];
        _weakPasswordMenu = [openFindingItem, _line, dismissFinding, reviewFindingAgain];
        _reminderMenu = [openReminderPage, openFindingItem, _line, dismissFinding, reviewFindingAgain];
        _pairingMenu = [removePairing];
        _browserHostMenu = [changeBrowserHost];
        NewProject = newProject;

        // Edit has Delete, so the item menu leaves it out. What acts on one row sits in its own submenu.
        var item = new AppMenuGroup(Strings.ItemMenu,
        [
            FromSearch(copyUsername, SearchCopy.Username), FromSearch(copyPassword, SearchCopy.Password), FromSearch(copyTotp, SearchCopy.OneTimeCode), copyUrl, copyReference, openUrl, _line,
            editFields, changeKind, duplicate, share, rotate, addTotp, replaceTotp, removeTotp, history, _line,
            addField, addAttachment,
            FolderOfOnlyItem(Strings.Field, copyField, generateField, pasteKey, importKey, typePopover, _line, removeField),
            FolderOfOnlyItem(Strings.Attachment, saveAttachment, replaceAttachment, _line, removeAttachment),
            FolderOfOnlyItem(Strings.Revision, copyRevision, restoreRevision),
            _line,
            Folder(Strings.Trash, restore, purge, _line, emptyTrash),
            Folder(Strings.ShareLinks, checkLinks, revokeLink),
            Folder(Strings.Security, moveNoteKey, moveNoteKeyToStage, restoreLostTag, openFindingItem, openReminderPage, _line, dismissFinding, reviewFindingAgain, _line, selectAllFindings, moveSelectedFindings),
        ]);

        var projects = new AppMenuGroup(Strings.Project,
        [
            addKey, pasteDotEnv, importIntoProject, _line,
            copyCell, copyEnvironment, removeKey, _line,
            renameProject, deleteProject,
        ]);

        var connectAnAITool = Routed(Strings.ConnectAnAIToolEllipsis, () => Agents(), agents => agents.StartConnectCommand);
        var agents = new AppMenuGroup(Strings.Agents,
        [
            repair, disconnect, _line,
            connectAnAITool, _line,
            showPrompt, _line,
            openActivity, checkLog, copyHash, refreshLog, showWholeLog, _line,
            deleteReport,
        ]);

        Menus = [file, edit, item, projects, agents, view, window, help];
        Dock =
        [
            new AppCommand(AppTray.SearchHeader, [], () => host.Search is not null, () => host.Search?.Invoke()),
            lockNow,
            new AppCommand(_openVault.Header, [], CanOpenVault, OpenVaultFromDock),
        ];

        foreach (var held in All.Where(entry => entry != lockNow && entry != quit))
        {
            held.Waits = host.IsInGenerator;
        }
    }

    /// <summary>The search shortcut's and Search…'s: Items with an empty search holding the keyboard, unless a dialog holds the window.</summary>
    /// <param name="handsBack">Whether a copy from it then hides keypaste, as after the search shortcut from another app.</param>
    internal void StartSearch(bool handsBack = false) => Unmodal()?.StartSearch(handsBack);

    /// <inheritdoc/>
    public void SidebarChanged() => _sidebar.Reword();

    /// <summary>Whether these are macOS's commands and chords, with ⌘, or every other platform's, with Ctrl.</summary>
    public bool Mac { get; }

    /// <summary>The app's own menu: keypaste's in the macOS menu bar, the first submenu of the menu button elsewhere.</summary>
    internal IReadOnlyList<AppMenuEntry> AppMenu { get; }

    /// <summary>File, Edit, Item, Project, Agents, View, Window and Help.</summary>
    internal IReadOnlyList<AppMenuGroup> Menus { get; }

    /// <summary>New project…, which Environments offers.</summary>
    internal AppCommand NewProject { get; }

    /// <summary>The macOS Dock icon's menu.</summary>
    internal IReadOnlyList<AppMenuEntry> Dock { get; }

    /// <summary>Every command with a chord, in menu order.</summary>
    internal IEnumerable<AppCommand> All =>
        AppMenu.Concat(Menus.SelectMany(menu => menu.Entries)).OfType<AppCommand>();

    /// <summary>The command a chord runs now, matched on its key and exactly its modifiers, or null for none.</summary>
    internal AppCommand? ForChord(Key key, KeyModifiers modifiers) =>
        All.FirstOrDefault(command => command.RunsOnChord(key, modifiers));

    private IInputElement? Focus() =>
        _host.Focused is { } focused ? focused() : _host.Window()?.FocusManager?.GetFocusedElement();

    private bool WindowShows() => _host.Window() is { IsVisible: true };

    private TextBox? Text() => Focus() as TextBox;

    private bool InField() => Focus() is TextBox or SecretEditor;

    private bool CanSelectAll() => Focus() is TextBox { Text.Length: > 0 } or SecretEditor { Sink.Length: > 0 } || KeptValue() is not null;

    private void SelectAll()
    {
        if (Focus() is SecretEditor secret)
        {
            secret.SelectAll();
        }
        else if (KeptValue() is { } kept)
        {
            kept.SelectAll();
        }
        else
        {
            Text()?.SelectAll();
        }
    }

    // While the search the shortcut opened hands back, its chosen item answers ⇧⌘C and ⌘T rather than the open item.
    private bool SearchHandsBack() => Unmodal()?.SearchBar.HandsBack == true;

    // The search while its suggestions are open, whose highlighted item is the one a copy means rather than the one open in the pane.
    private SearchBarViewModel? OpenSearch() => Unmodal()?.SearchBar is { IsDropdownOpen: true } search ? search : null;

    // A copy from the menu bar or its key; a row's own context menu still copies from that row.
    private AppCommand FromSearch(AppCommand copy, SearchCopy what) => copy with
    {
        CanRun = () => OpenSearch() is { } search ? search.CanCopyChosen : copy.CanRun(),
        ChordCanRun = () => OpenSearch() is { } search ? search.CanCopyChosen : (copy.ChordCanRun ?? copy.CanRun)(),
        Run = () =>
        {
            if (OpenSearch() is { } search)
            {
                _ = search.CopyChosenAsync(what);
            }
            else
            {
                copy.Run();
            }
        },
    };

    // The search with nothing selected has nothing of its own to copy, so Copy there copies the item highlighted in its open suggestions, or else the chosen item's password, as outside a field.
    private bool SearchHoldsNoSelection() => Focus() is TextBox { Name: ShellView.SearchName } search && search.SelectionStart == search.SelectionEnd;

    private TextBox? TextToCopy() => SearchHoldsNoSelection() ? null : Text();

    // Starts a save on the unmodal shell that the menu does not wait for, the shell saying if it fails.
    private void ForgetIn(Func<ShellViewModel, Task> save)
    {
        if (Unmodal() is { } shell)
        {
            shell.Forget(save(shell));
        }
    }

    // A dialog over the window is modal: nothing may move focus or the page out from under it.
    private ShellViewModel? Unmodal() =>
        _host.Shell() is { IsCovered: false } shell ? shell : null;

    private EntriesViewModel? Items() => Unmodal()?.Content as EntriesViewModel;

    // New item's form takes the pane's place, with the row it hides still selected.
    private EntriesViewModel? ItemsInView() => Items() is { IsAdding: false } items ? items : null;

    private EntryDetailViewModel? Pane() => ItemsInView()?.Detail;

    // With several items highlighted the pane shows only one of them, so no command about one item runs on it as though it were the one meant.
    private EntryDetailViewModel? OnlyItem() => ItemsInView() is { HasSeveralChosen: false } items ? items.Detail : null;

    private EntryDetailViewModel? OnlyItemOutOfEdit() => OnlyItem() is { IsEditing: false } detail ? detail : null;

    // A field's, attachment's or revision's own right-click menu still acts on the one clicked.
    private AppSubmenu FolderOfOnlyItem(string header, params AppMenuEntry[] entries) =>
        Folder(header, [.. entries.Select(entry => entry is AppCommand command ? command with { CanRun = () => OnlyItem() is not null && command.CanRun() } : entry)]);

    private IReadOnlyList<AppMenuEntry> ItemMenu() => Items() is { HasSeveralChosen: true } ? _severalItemsMenu : _itemMenu;

    // Editing an item's fields hides its custom fields, attachments and history.
    private EntryDetailViewModel? PaneOutOfEdit() => Pane() is { IsEditing: false } detail ? detail : null;

    private void Go(DestinationKind kind)
    {
        if (Unmodal() is { } shell)
        {
            shell.Current = Destinations.Of(kind);
        }
    }

    // ⌘N opens New's menu, so a window that is closed or minimized comes forward first.
    private void OpenNewMenu()
    {
        if (_host.Window() is not { IsVisible: true, WindowState: not WindowState.Minimized })
        {
            _host.OpenWindow?.Invoke();
        }

        Unmodal()?.OpenNewMenu();
    }

    private bool CanAskRemoval() => OpeningScreen() is { } unlock ? unlock.CanAskRemoval : Unmodal() is not null;

    // With every vault locked it opens over the unlock screen, otherwise over the window.
    private void AskRemoval()
    {
        if (OpeningScreen() is { } unlock)
        {
            unlock.AskRemoval();
        }
        else
        {
            Unmodal()?.AskRemoval();
        }
    }

    private bool CanImport() => Unmodal() is { } shell && shell.ImportCommand.CanExecute(null);

    private bool CanOpenVault() =>
        _host.Shell() is null
            ? _host.Unlock() is { } unlock && unlock.BrowseCommand.CanExecute(null)
            : Unmodal() is not null && _host.OpenAnother is not null;

    private void OpenVault(string? path)
    {
        if (_host.Shell() is not null)
        {
            _host.OpenAnother?.Invoke(path);
            return;
        }

        if (_host.Unlock() is { } unlock)
        {
            if (path is null)
            {
                unlock.BrowseCommand.Press();
            }
            else
            {
                _ = unlock.Offer(path);
            }
        }
    }

    private void OpenVaultFromDock()
    {
        _host.ComeForward?.Invoke();
        _host.OpenWindow?.Invoke();
        OpenVault(null);
    }

    private IReadOnlyList<AppMenuEntry> RecentEntries()
    {
        var vaults = RecentVaults.Load(KeypasteHome.RecentPath(_host.Home));
        var clear = new AppCommand(Strings.ClearMenu, [], () => vaults.Count > 0, ClearRecent);

        return
        [
            .. vaults.Select(vault => new AppCommand(Model.DisplayTextSanitizer.Sanitize(Path.GetFileName(vault.Path)).Text, [], CanOpenVault, () => OpenVault(vault.Path))),
            _line,
            clear,
        ];
    }

    private void ClearRecent()
    {
        if (_host.Unlock() is { } unlock)
        {
            unlock.ForgetAll();
        }
        else
        {
            RememberedVaults.ClearRecent(_host.Home);
        }
    }

    private bool CanUndo(bool text) => Focus() switch
    {
        TextBox { CanUndo: true } => text,
        Visual focused when focused.FindAncestorOfType<TagEditor>() is { } tags => tags.CanRestore,
        TextBox => false,
        _ => !InField() && Items() is { CanUndo: true },
    };

    private void Undo()
    {
        if (Text() is { CanUndo: true } field)
        {
            field.Undo();
        }
        else if ((Focus() as Visual)?.FindAncestorOfType<TagEditor>() is { } tags)
        {
            tags.Restore();
        }
        else
        {
            Items()?.UndoCommand.Press();
        }
    }

    // A TextBox copies its selection even behind a password character unless CanCopy is asked first.
    // A protected editor handles the chord itself so a native menu cannot bypass its key-release guard.
    private bool CanCopy(bool text) =>
        SelectedText() is not null
        || KeptValue() is not null
        || FocusedPlainValue() is { Text.Length: > 0 }
        || (TextToCopy() is { } field ? text && field.CanCopy : OpenSearch() is { } search ? search.CanCopyChosen : ChosenPassword()?.CanExecute(null) == true);

    // Protected rows handle their own keys.
    private AsyncRelayCommand<Action<bool>>? ChosenPassword() =>
        (!InField() || SearchHoldsNoSelection()) && EntriesView.ProtectedRow(Focus() as Visual) is null
        && OnlyItem() is { } detail ? detail.CopyPasswordCommand : null;

    // A plain value selected in the item view copies the selection, never the password.
    private SelectableTextBlock? SelectedText() => Focus() is SelectableTextBlock { SelectedText.Length: > 0 } selected ? selected : null;

    // A plain value holding the keyboard with nothing selected is what Copy copies, never the password beside it.
    private SelectableTextBlock? FocusedPlainValue() => Focus() is SelectableTextBlock value && string.IsNullOrEmpty(value.SelectedText) ? value : null;

    // A made link holding the keyboard copies through the clipboard that clears itself, its selection or all of it.
    private SelectableReveal? KeptValue() => Focus() is SelectableReveal { StaysShown: true, IsRevealed: true } kept ? kept : null;

    private void Copy()
    {
        if (SelectedText() is { } selected)
        {
            selected.Copy();
        }
        else if (KeptValue() is { } kept)
        {
            kept.Copy();
        }
        else if (FocusedPlainValue() is { } value)
        {
            CopyWhole(value);
        }
        else if (TextToCopy() is { } field)
        {
            field.Copy();
        }
        else if (OpenSearch() is { } search)
        {
            _ = search.CopyChosenAsync(SearchCopy.Password);
        }
        else
        {
            ChosenPassword()?.Press();
        }
    }

    // The row's own copy where the value has one, so it fills in as its icon's does; otherwise the text, through the clipboard that clears itself.
    private static void CopyWhole(SelectableTextBlock value)
    {
        if (value.FindAncestorOfType<CopyableValue>() is { } row)
        {
            row.Copy();
        }
        else if (CopyableValue.GetClipboard(value) is { } clipboard && value.Text is { Length: > 0 } text)
        {
            var label = value.FindAncestorOfType<FieldRow>()?.Label ?? Strings.Selection;
            _ = value.DataContext is ICountsCopies item
                ? item.CopyCountedAsync(() => clipboard.CopyAsync(text, label))
                : clipboard.CopyAsync(text, label);
        }
    }

    private bool CanPaste() => Focus() switch
    {
        TextBox field => field.CanPaste,
        SecretEditor secret => secret.CanPaste,
        _ => FocusedKey() is not null,
    };

    // A private key's row holding the keyboard takes a pasted key in place of its own, which its eye never shows.
    private EntryFieldRow? FocusedKey() => Focus() is FieldRow { DataContext: EntryFieldRow { PasteKeyCommand: { } paste } key } && paste.CanExecute(null) ? key : null;

    private void Paste()
    {
        switch (Focus())
        {
            case TextBox field:
                field.Paste();
                break;
            case SecretEditor secret:
                secret.Paste();
                break;
            default:
                FocusedKey()?.PasteKeyCommand!.Press();
                break;
        }
    }

    bool IShellMenus.HasContextMenu(object? row) => HasContextMenu(row);

    /// <summary>Whether <paramref name="row"/> is a kind of row that has a context menu.</summary>
    internal static bool HasContextMenu(object? row) =>
        row is EntryRow or EntryDetailViewModel or TrashRow or EntryRevisionRow or VaultRow or FolderRow or SmartGroupRow or ProjectRow { IsRenaming: false } or AgentListRow or EntryFieldRow or BuiltInField { ShowsValue: true } or EntryAttachmentRow
            or SharingRow or CrashReportRow
            or RecommendationRow or LostTagRow or PasswordRow or ReminderRow or PairingItem or BrowserHostRow;

    /// <summary>
    /// The context menu of a row, made the menus' target first: an item, a Trash row and a revision are chosen, while the rest, which choosing would open or cannot be chosen, are its commands' target
    /// while they run. Null for a row with no menu.
    /// </summary>
    public IReadOnlyList<AppMenuEntry>? ContextMenu(object row) =>
        Unmodal() is { } shell && ChooseRow(shell, row) is { } entries && Unmodal() is not null ? entries : null;

    // Choosing a row with a draft open only asks, and a menu over that question would act on the old row.
    private IReadOnlyList<AppMenuEntry>? ChooseRow(ShellViewModel shell, object row)
    {
        switch (row)
        {
            case EntryRow entry when Items() is { } items:
                // A row among several chosen keeps them chosen, so its menu acts on them all.
                if (!items.Chosen.Contains(entry))
                {
                    items.Selected = entry;
                }

                return ItemMenu();
            case EntryDetailViewModel detail when ReferenceEquals(Pane(), detail):
                return ItemMenu();
            case TrashRow deleted when Trash() is { } trash:
                // As in the item list, so Restore and Delete act on them all.
                if (!trash.SelectedRows.Contains(deleted))
                {
                    trash.Selected = deleted;
                }

                return _trashMenu;
            case EntryRevisionRow revision when Items()?.Detail is { } detail:
                detail.History.Selected = revision;
                return _revisionMenu;
            case VaultRow:
                return Bound(_vaultMenu, row);
            case FolderRow:
                return Bound(_folderMenu, row);
            case SmartGroupRow:
                return Bound(_smartGroupMenu, row);
            case ProjectRow { IsRenaming: false } project:
                return [CopyEnvironmentOf(shell, project), _line, .. Bound(_projectMenu, row)];
            case AgentListRow when Agents() is not null:
                return Bound(_agentMenu, row);
            case EntryFieldRow or BuiltInField { ShowsValue: true } when Items() is not null:
                return FieldMenu((ItemField)row);
            case RecommendationRow when Recommendations() is not null:
                return Bound(_noteKeyMenu, row);
            case LostTagRow when Recommendations() is not null:
                return Bound(_lostTagMenu, row);
            case PasswordRow when Recommendations() is not null:
                return Bound(_weakPasswordMenu, row);
            case ReminderRow when Recommendations() is not null:
                return Bound(_reminderMenu, row);
            case PairingItem when Settings() is not null:
                return Bound(_pairingMenu, row);
            case BrowserHostRow when Settings() is not null:
                return Bound(_browserHostMenu, row);
            case EntryAttachmentRow when Items() is not null:
                return Bound(_attachmentMenu, row);
            case SharingRow when Links() is not null:
                return Bound(_linkMenu, row);
            case CrashReportRow:
                return Bound(_reportMenu, row);
            default:
                return null;
        }
    }

    /// <summary>A field's own menu, headed by its name (414): only what can run on it now, a line between each two groups that hold something.</summary>
    private List<AppMenuEntry> FieldMenu(ItemField field)
    {
        List<AppMenuEntry> menu = [new AppMenuHeading(field.DisplayName)];

        foreach (var group in new[] { _fieldActions, _fieldKey, _fieldMore })
        {
            var running = Bound(group, field).OfType<AppCommand>().Where(command => command.CanRun()).ToList();

            if (running.Count > 0 && menu.Count > 1)
            {
                menu.Add(_line);
            }

            menu.AddRange(running);
        }

        return menu;
    }

    /// <summary>A command that acts on the field's drawn row as its keys do.</summary>
    private AppCommand OnRow(string header, Func<Control, bool> can, Action<Control> act) => new(
        header,
        [],
        () => Row() is { } row && can(row),
        () =>
        {
            if (Row() is { } row)
            {
                act(row);
            }
        });

    // The menu holds the keyboard until it closes, and Edit gives it to the editor of the row that has it.
    private static void EditFrom(Control row)
    {
        row.Focus();
        RowKeys.Begin(row);
    }

    private FieldRow? Row() => Items() is not null && Target<ItemField>() is { } field
        ? _host.Window()?.GetVisualDescendants().OfType<FieldRow>().FirstOrDefault(row => ReferenceEquals(row.DataContext, field) && row.IsEffectivelyVisible)
        : null;

    private List<AppMenuEntry> Bound(IReadOnlyList<AppMenuEntry> entries, object row) =>
    [
        .. entries.Select(entry => entry is AppCommand command
            ? command with
            {
                CanRun = () => On(row, command.CanRun),
                Run = () => On(row, () => { command.Run(); return true; }),
                Says = command.Says is { } says ? () => On(row, says) : null,
                Tip = command.Tip is { } tip ? () => On(row, tip) : null,
            }
            : entry),
    ];

    private T On<T>(object row, Func<T> act)
    {
        var before = _context;
        _context = row;

        try
        {
            return act();
        }
        finally
        {
            _context = before;
        }
    }

    // A context menu's row, else the row holding the keyboard, as macOS sends a menu's command to the focused view.
    private T? Target<T>()
        where T : class =>
        _context is not null ? _context as T : (Focus() as Visual)?.GetSelfAndVisualAncestors().OfType<StyledElement>().Select(element => element.DataContext).OfType<T>().FirstOrDefault();

    /// <summary>The environment of the cell the keyboard is on, or the one in view.</summary>
    private string? EnvironmentInView() => Cell()?.Environment ?? Project()?.Table.InView;

    private TableCell? Cell() => Project() is not null ? Target<TableCell>() : null;

    private RecommendationsViewModel? Recommendations() => Unmodal()?.Content as RecommendationsViewModel;

    private IRecommendationRow? Finding() => Recommendations() is not null ? Target<IRecommendationRow>() : null;

    private UnlockViewModel? OpeningScreen() => _host.Shell() is null ? _host.Unlock() : null;

    private AgentsViewModel? Agents() => Unmodal()?.Content as AgentsViewModel;

    private EntryFieldRow? Field() => Items() is not null ? Target<EntryFieldRow>() : null;

    private ItemField? RemovableField() => Items() is not null && Target<ItemField>() is { RemoveCommand: not null } field ? field : null;

    private EntryAttachmentRow? Attachment() => Items() is not null ? Target<EntryAttachmentRow>() : null;

    // The agent whose row the menu is on, or whose page shows.
    private AppCommand OnAgent(string header, Action<AgentsViewModel, ConnectedAgent> act)
    {
        return new(header, [], () => Its() is not null, () =>
        {
            if (Its() is { } on)
            {
                act(on.Agents, on.Agent);
            }
        });

        (AgentsViewModel Agents, ConnectedAgent Agent)? Its() =>
            Agents() is { Sheet: null } agents && (Target<AgentListRow>()?.Agent ?? agents.Page?.Agent) is { } agent ? (agents, agent) : null;
    }

    // On the project of the sidebar row the menu is on, wherever the person is; else on the one in view.
    private AppCommand OfProject(string header, Func<EnvProjectViewModel, ICommand> command) => new(
        header,
        [],
        () => _context is ProjectRow row ? row.Vault.CanChange && Unmodal()?.Holds(row) == true : Project() is { } project && command(project).CanExecute(null),
        () =>
        {
            if (_context is ProjectRow row)
            {
                Unmodal()?.OnProjectOf(row, project => command(project).Press());
            }
            else if (Project() is { } project)
            {
                command(project).Press();
            }
        });

    // Copy as .env, with the environments of the row's project, as its page's own menu lists them.
    private AppSubmenu CopyEnvironmentOf(ShellViewModel shell, ProjectRow row) => new(
        Strings.CopyAsDotEnv,
        () =>
        [
            .. shell.EnvironmentsOf(row).Select(environment => new AppCommand(
                Model.EntryNameSanitizer.Sanitize(environment).Text,
                [],
                () => Unmodal()?.Holds(row) == true,
                () => Unmodal()?.OnProjectOf(row, project => _ = project.Copy.CopyAsync(environment)))),
        ])
    {
        Icon = "copy",
    };

    private SettingsViewModel? Settings() => Unmodal()?.Content as SettingsViewModel;

    private LogViewModel? Log() => Unmodal()?.Content as LogViewModel;

    private SharingViewModel? Links() => Unmodal()?.Content as SharingViewModel;

    private EnvProjectViewModel? Project() => (Unmodal()?.Content as EnvSetsViewModel)?.OpenProject;

    private static AppSubmenu Folder(string header, params AppMenuEntry[] entries) => new(header, () => entries);

    // Move to folder's choices for the chosen items, as the item's ⋯ menu lists them.
    private List<AppMenuEntry> MoveToFolderEntries() =>
    [
        .. (ItemsInView()?.MoveChoices ?? []).Where(choice => choice.IsChoice).Select(choice => new AppCommand(
            choice.Name,
            [],
            () => Unmodal() is not null && choice.Command!.CanExecute(choice.Parameter),
            () => choice.Command!.Execute(choice.Parameter)) { Icon = choice.Mark }),
    ];

    private static AppCommand Routed<T>(string header, Func<T?> target, Func<T, ICommand> command, Func<T, object?>? parameter = null)
        where T : class =>
        new(
            header,
            [],
            () => target() is { } on && command(on).CanExecute(parameter?.Invoke(on)),
            () =>
            {
                if (target() is { } on)
                {
                    command(on).Press(parameter?.Invoke(on));
                }
            });

    private TrashViewModel? Trash() => Unmodal()?.Content as TrashViewModel;

    // Locks the one vault, leaving the others open, as its sidebar heading's menu offers.
    private void LockVault()
    {
        if (Unmodal() is { } shell && Target<VaultRow>() is { } vault)
        {
            _ = shell.LockAloneAsync(vault.Vault);
        }
    }

    // Closes the vault and takes it out of the local account; its file stays where it is.
    private void CloseVault()
    {
        if (Unmodal() is { } shell && Target<VaultRow>() is { } vault)
        {
            shell.CloseVault(vault.Vault);
        }
    }

    // Delete acts on what has the keyboard: a field's row asks to remove that field, or does nothing where that field stays, and while the item is edited only text is deleted, never the item.
    private bool CanDelete() =>
        !InField() && Pane() is not { IsEditing: true }
        && (RemovableField() is { } field ? field.RemoveCommand!.CanExecute(null) : !OnFieldRow() && ItemsInView() is { } items && items.DeleteCommand.CanExecute(null));

    private bool OnFieldRow() => _context is null && (Focus() as Visual)?.FindAncestorOfType<FieldRow>(includeSelf: true) is not null;

    // Asks first only where nothing could put the item back; a field always asks.
    private void Delete()
    {
        if (RemovableField() is { } field)
        {
            field.RemoveCommand!.Press();
        }
        else
        {
            ItemsInView()?.DeleteCommand.Press();
        }
    }

    private void SetState(WindowState state)
    {
        if (_host.Window() is { } window)
        {
            window.WindowState = state;
        }
    }

    private void Zoom() =>
        SetState(_host.Window()?.WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized);

    private void ToggleFullScreen() =>
        SetState(_host.Window()?.WindowState == WindowState.FullScreen ? WindowState.Normal : WindowState.FullScreen);

    private void BringAllToFront()
    {
        _host.OpenWindow?.Invoke();
        _ = _host.ShowPrompt?.Invoke();
    }

    private static KeyGesture DuplicateKeys(bool mac) => new(Key.D, mac ? KeyModifiers.Meta : KeyModifiers.Control);

    private static KeyGesture DeleteKeys(bool mac) => mac ? new(Key.Back, KeyModifiers.Meta) : new(Key.Delete);

    private static Key DigitKey(int digit) => Key.D0 + digit;

    private static Key NumPadKey(int digit) => Key.NumPad0 + digit;
}
