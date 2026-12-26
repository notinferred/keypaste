using System.Text;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.VisualTree;
using Keypaste.Core;
using Keypaste.Core.Clients;
using Keypaste.Core.Install;
using Keypaste.Core.Internal;
using Keypaste.Core.Removal;
using Keypaste.Core.Tests;
using Keypaste.Desktop.Controls;
using Keypaste.Desktop.Navigation;
using Keypaste.Desktop.Platform;
using Keypaste.Desktop.Session;
using Keypaste.Desktop.Tests.Clipboard;
using Keypaste.Desktop.Tests.Controls;
using Keypaste.Desktop.Tests.Views.Agents;
using Keypaste.Desktop.ViewModels.Items;
using Keypaste.Desktop.ViewModels.Sheets;
using Keypaste.Desktop.ViewModels.Shell;
using Keypaste.Desktop.ViewModels.Vaults;
using Keypaste.Desktop.Views.Vaults;
using Xunit;

namespace Keypaste.Desktop.Tests;

/// <summary>
/// The commands of the menus and the window's chords: each does what its item says, is off where it cannot
/// act, and on macOS the Edit commands act on the focused field themselves, because there the menu takes their chord
/// before the field sees it.
/// </summary>
[Trait("Level", "UI")]
public sealed class AppCommandsTests : IDisposable
{
    private readonly TempVault _vault = new();
    private readonly AppVaultSession _session;
    private readonly FakeClipboard _clipboard = new();

    public AppCommandsTests()
    {
        _session = new AppVaultSession(CheapKeyDerivation.Policy, new ManualClock(AppClock.Start), home: _vault.Home);
        using var master = TempVault.Secret(TempVault.Password);
        Assert.Equal(UnlockOutcome.Opened, _session.TryUnlock(_vault.Path_, master.Value));
    }

    public void Dispose()
    {
        _session.Dispose();
        _vault.Dispose();
    }

    [Fact]
    public void Each_platform_has_its_menus_and_writes_its_chords_with_its_own_key()
    {
        var mac = Commands(shell: null, mac: true);
        var other = Commands(shell: null, mac: false);

        Assert.Equal(["File", "Edit", "Item", "Project", "Agents", "View", "Window", "Help"], mac.Menus.Select(menu => menu.Header));
        Assert.Equal(["File", "Edit", "Item", "Project", "Agents", "View", "Window", "Help"], other.Menus.Select(menu => menu.Header));
        Assert.Equal(["About keypaste…", "Settings…", "Hide keypaste", "Hide others", "Show all", "Quit keypaste"], Headers(mac.AppMenu));
        Assert.Equal(["About keypaste…", "Settings…", "Quit keypaste"], Headers(other.AppMenu));

        Assert.Equal(new KeyGesture(Key.OemComma, KeyModifiers.Meta), Find(mac, "Settings…").Shown);
        Assert.Equal(new KeyGesture(Key.OemComma, KeyModifiers.Control), Find(other, "Settings…").Shown);
        Assert.Equal(new KeyGesture(Key.H, KeyModifiers.Meta | KeyModifiers.Alt), Find(mac, "Hide others").Shown);
        Assert.Equal(new KeyGesture(Key.Back, KeyModifiers.Meta), Find(mac, "Delete").Shown);
        Assert.Equal(new KeyGesture(Key.Delete), Find(other, "Delete").Shown);
        Assert.Equal(new KeyGesture(Key.D, KeyModifiers.Meta), Find(mac, "Duplicate").Shown);
        Assert.Equal(new KeyGesture(Key.D, KeyModifiers.Control), Find(other, "Duplicate").Shown);
        Assert.DoesNotContain(mac.Menus.Single(menu => menu.Header == "View").Entries.OfType<AppCommand>(), command => command.Header == "Enter full screen");
        Assert.Equal(new KeyGesture(Key.F11), Find(other, "Enter full screen").Shown);
        Assert.Contains(new KeyGesture(Key.K, KeyModifiers.Meta), Find(mac, "Find").Keys);
        Assert.Contains(new KeyGesture(Key.K, KeyModifiers.Control), Find(other, "Find").Keys);
        Assert.Equal(new KeyGesture(Key.C, KeyModifiers.Meta | KeyModifiers.Shift), Find(mac, "Copy username").Shown);
        Assert.Equal(new KeyGesture(Key.C, KeyModifiers.Control | KeyModifiers.Shift), Find(other, "Copy username").Shown);
        Assert.Equal(new KeyGesture(Key.T, KeyModifiers.Meta), Find(mac, "Copy the one-time code").Shown);
        Assert.Equal(new KeyGesture(Key.T, KeyModifiers.Control), Find(other, "Copy the one-time code").Shown);

        // Windows reports AltGr as Ctrl+Alt, so no chord there holds Alt.
        Assert.DoesNotContain(other.All.SelectMany(command => command.Keys), chord => chord.KeyModifiers.HasFlag(KeyModifiers.Alt));
        Assert.Equal(["Search…", "Lock", "Open vault…"], Headers(mac.Dock));
    }

    [Fact]
    public void The_commands_that_were_only_on_buttons_are_in_the_menus()
    {
        var commands = Commands(shell: null, mac: false);

        foreach (var (menu, header) in new[]
        {
            ("File", "Create a vault…"),
            ("File", "Restore a backup…"),
            ("File", "Reload"),
            ("Edit", "Clear search"),
            ("View", "Back"),
            ("Agents", "Copy latest hash"),
            ("Agents", "Refresh"),
            ("Agents", "Show all"),
        })
        {
            var entry = commands.Menus.Single(group => group.Header == menu).Entries.OfType<AppCommand>().Single(command => command.Header == header);
            Assert.False(entry.CanRun(), $"{header} is on with nothing for it to act on");
        }

        var file = commands.Menus.Single(group => group.Header == "File").Entries.OfType<AppSubmenu>().Single(submenu => submenu.Header == "This computer").Entries();
        Assert.Contains("Forget recent vaults", file.OfType<AppCommand>().Select(command => command.Header));
        Assert.Contains("Replace the other keypaste", file.OfType<AppCommand>().Select(command => command.Header));
        Assert.Contains("Remove pairing", file.OfType<AppCommand>().Select(command => command.Header));
        Assert.DoesNotContain("Uninstall keypaste…", file.OfType<AppCommand>().Select(command => command.Header));
        Assert.Contains("Uninstall keypaste…", commands.Menus.Single(group => group.Header == "Help").Entries.OfType<AppCommand>().Select(command => command.Header));

        var item = commands.Menus.Single(group => group.Header == "Item").Entries.OfType<AppSubmenu>().Single(submenu => submenu.Header == "Security").Entries();
        Assert.Equal(
            ["Move to fields", "Move to stage…", "Restore tag", "Open item", "Open website", "Dismiss", "Review again", "Select all", "Move selected"],
            item.OfType<AppCommand>().Select(command => command.Header));
    }

    [Fact]
    public void Each_platforms_window_and_view_menus_hold_what_that_platform_has()
    {
        var mac = Commands(shell: null, mac: true);
        var other = Commands(shell: null, mac: false);

        Assert.Equal(["Minimize", "Zoom", "Bring all to front"], Headers(mac.Menus.Single(menu => menu.Header == "Window").Entries));
        Assert.Equal(["Minimize", "Maximize"], Headers(other.Menus.Single(menu => menu.Header == "Window").Entries));
        Assert.Null(Find(other, "Minimize").Shown);
        Assert.Equal(new KeyGesture(Key.M, KeyModifiers.Meta), Find(mac, "Minimize").Shown);
    }

    [Fact]
    public Task Full_screen_and_maximize_say_what_they_would_do() => HeadlessSession.On(() =>
    {
        var window = new Window();
        window.Show();
        var commands = Commands(shell: null, mac: false, window: window);
        var fullScreen = Find(commands, "Enter full screen");
        var maximize = Find(commands, "Maximize");

        Assert.Equal("Enter full screen", fullScreen.HeaderNow);
        Assert.Equal("Maximize", maximize.HeaderNow);

        window.WindowState = WindowState.FullScreen;
        Assert.Equal("Exit full screen", fullScreen.HeaderNow);

        window.WindowState = WindowState.Maximized;
        Assert.Equal("Restore window size", maximize.HeaderNow);

        window.Close();
    });

    [Fact]
    public void Every_screens_commands_are_in_the_menus_and_off_with_nothing_to_act_on()
    {
        using var shell = NewShell();
        var commands = Commands(shell);

        foreach (var header in new[]
        {
            "Rotate", "Show history", "Copy reference", "Add field…", "New project…", "Copy as .env", "Empty Trash",
            "Revoke link", "Activity", "Copy the one-time code", "Check log integrity", "Check status", "Clear the clipboard now", "Remove field", "Save attachment…", "Remove key",
            "Add one-time code…", "Replace the one-time code…", "Remove the one-time code",
        })
        {
            Assert.NotNull(Find(commands, header));
        }

        foreach (var header in new[] { "Rotate", "Add field…", "Empty Trash", "Revoke link", "Copy the one-time code", "Check log integrity", "Check status", "Clear the clipboard now", "Copy as .env", "Add one-time code…", "Replace the one-time code…", "Remove the one-time code" })
        {
            Assert.False(Find(commands, header).CanRun(), $"{header} is on with nothing to act on");
        }

        Assert.DoesNotContain(
            commands.AppMenu.Concat(commands.Menus.SelectMany(menu => menu.Entries)).SelectMany(Flat),
            command => command.Header.Contains("Allow", StringComparison.Ordinal) || command.Header.Contains("Deny", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void The_zoom_chords_take_the_keyboards_plus_shifted_or_not_and_the_keypad_and_clash_with_nothing(bool isMac)
    {
        var commands = Commands(shell: null, mac: isMac);
        var command = isMac ? KeyModifiers.Meta : KeyModifiers.Control;

        Assert.Equal(new KeyGesture(Key.OemPlus, command), Find(commands, "Zoom in").Shown);
        Assert.Contains(new KeyGesture(Key.OemPlus, command | KeyModifiers.Shift), Find(commands, "Zoom in").Keys);
        Assert.Contains(new KeyGesture(Key.Add, command), Find(commands, "Zoom in").Keys);
        Assert.Equal(new KeyGesture(Key.OemMinus, command), Find(commands, "Zoom out").Shown);
        Assert.Contains(new KeyGesture(Key.Subtract, command), Find(commands, "Zoom out").Keys);
        Assert.Equal(new KeyGesture(Key.D0, command), Find(commands, "Actual size").Shown);
        Assert.Contains(new KeyGesture(Key.NumPad0, command), Find(commands, "Actual size").Keys);

        var chords = commands.All.SelectMany(entry => entry.Keys).ToList();
        Assert.Equal(chords.Count, chords.Distinct().Count());
    }

    [Fact]
    public Task The_zoom_items_are_off_at_their_limits_and_without_a_window() => HeadlessSession.On(() =>
    {
        Assert.False(Find(Commands(shell: null, mac: true), "Zoom in").CanRun());

        var window = new Window();
        window.Show();
        var commands = new AppCommands(new AppCommandHost { Session = _session, Shell = static () => null, Unlock = static () => null, Window = () => window }, mac: false);
        var zoomIn = Find(commands, "Zoom in");
        var zoomOut = Find(commands, "Zoom out");
        var actual = Find(commands, "Actual size");

        Assert.True(zoomIn.CanRun());
        Assert.False(zoomOut.CanRun());
        Assert.False(actual.CanRun());
        Assert.Null(commands.ForChord(Key.OemMinus, KeyModifiers.Control));

        commands.ForChord(Key.OemPlus, KeyModifiers.Control)!.Run();
        Assert.Equal(125, InterfaceZoom.Percent);
        commands.ForChord(Key.OemPlus, KeyModifiers.Control | KeyModifiers.Shift)!.Run();
        Assert.Equal(150, InterfaceZoom.Percent);
        Assert.True(zoomOut.CanRun());
        Assert.True(actual.CanRun());

        InterfaceZoom.Set(200);
        Assert.False(zoomIn.CanRun());
        Assert.True(commands.ForChord(Key.OemPlus, KeyModifiers.Control) is null);
        commands.ForChord(Key.D0, KeyModifiers.Control)!.Run();
        Assert.Equal(100, InterfaceZoom.Percent);
        window.Close();
    });

    [Fact]
    public void Windows_Zoom_and_Views_zoom_commands_keep_their_own_words()
    {
        var commands = Commands(shell: null, mac: true);

        Assert.Equal("Zoom", Headers(commands.Menus.Single(menu => menu.Header == "Window").Entries).Single(header => header.StartsWith("Zoom", StringComparison.Ordinal)));
        Assert.Equal(["Zoom in", "Zoom out", "Actual size"], Headers(commands.Menus.Single(menu => menu.Header == "View").Entries).TakeLast(3));
    }

    [Fact]
    public Task Each_command_does_what_its_item_says() => HeadlessSession.On(() =>
    {
        using var agents = new AgentsSample();
        using var shell = NewShell();
        shell.AgentsOf = _ => (agents, agents);
        var opened = new List<string?>();
        var front = 0;
        var commands = Commands(shell, openAnother: opened.Add, openWindow: () => front++);
        var searched = 0;
        shell.SearchFocusRequested += (_, _) => searched++;

        Find(commands, "Settings…").Run();
        Assert.Equal(DestinationKind.Settings, shell.Current.Kind);

        // New item… brings the window forward, since its menu opens there.
        var menus = 0;
        shell.NewMenuRequested += (_, _) => menus++;
        Find(commands, "New item…").Run();
        Assert.Equal((1, 1), (menus, front));
        Assert.Equal(DestinationKind.Settings, shell.Current.Kind);

        shell.NewItemOfKindCommand.Press(ItemTemplate.Login);
        var adding = Assert.IsType<EntriesViewModel>(shell.Content);
        Assert.NotNull(adding.NewItem);
        Assert.False(Find(commands, "Agents").CanRun(), "a menu command waits behind the New item sheet");
        adding.CancelAddCommand.Execute(null);

        Find(commands, "Agents").Run();
        Assert.Equal(DestinationKind.AgentActivity, shell.Current.Kind);

        Find(commands, "Find").Run();
        Assert.Equal(1, searched);

        Find(commands, "Open vault…").Run();
        Assert.Equal(new string?[] { null }, opened);

        Find(commands, "Bring all to front").Run();
        Assert.Equal(2, front);

        Find(commands, "Lock").Run();
        Eventually.Holds(() => !_session.IsUnlocked, TimeSpan.FromSeconds(10), "Lock did not lock");
        Assert.False(Find(commands, "Lock").CanRun());
    });

    [Fact]
    public Task The_vault_commands_are_off_while_locked_and_behind_a_dialog() => HeadlessSession.On(() =>
    {
        var locked = Commands(shell: null);
        Assert.False(Find(locked, "Settings…").CanRun());
        Assert.False(Find(locked, "New item…").CanRun());
        Assert.False(Find(locked, "Open vault…").CanRun());

        using var shell = NewShell();
        var commands = Commands(shell);
        shell.OpenImport(ForeignVault());

        Assert.True(shell.HasImport);

        foreach (var header in new[] { "Settings…", "New item…", "Find", "All items", AppCommands.ImportHeader, "Export…", "Open vault…" })
        {
            Assert.False(Find(commands, header).CanRun(), $"{header} is on behind the import dialog");
        }

        Assert.True(Find(commands, "Lock").CanRun());
    });

    [Fact]
    public Task On_an_item_Copy_copies_its_password_Delete_asks_first_and_Undo_puts_it_back() => HeadlessSession.On(() =>
    {
        using var shell = NewShell();
        var row = new Button();
        IInputElement? focused = row;
        var commands = Commands(shell, focused: () => focused);
        var items = Assert.IsType<EntriesViewModel>(shell.Content);
        items.Selected = items.Rows.Single();

        Find(commands, "Copy").Run();

        Eventually.Holds(() => Drained(_clipboard.Content is not null), TimeSpan.FromSeconds(10), "Copy copied nothing");
        Assert.Equal(TempVault.ExamplePassword, _clipboard.Content);

        // Delete and Undo save off the window's thread, so each is waited for as a person waits for Saved.
        Find(commands, "Delete").Run();
        Eventually.Holds(() => Drained(items.Rows.Count == 0), TimeSpan.FromSeconds(10), "Delete deleted nothing");
        Assert.True(Find(commands, "Undo").CanRun());

        Find(commands, "Undo").Run();
        Eventually.Holds(() => Drained(items.Rows.Count == 1), TimeSpan.FromSeconds(10), "Undo put nothing back");

        // In a text field the field's own Copy and Delete are left to it.
        focused = new TextBox();
        items.Selected = items.Rows.Single();
        Assert.False(Find(commands, "Copy").CanRun());
        Assert.False(Find(commands, "Delete").CanRun());
    });

    /// <summary>
    /// Delete with the keyboard on a field's row asks to remove that field, never the item, and while the item is edited Delete
    /// touches nothing but the text being typed (BACKLOG, 2026-12-04).
    /// </summary>
    [Fact]
    public Task Delete_on_a_fields_row_asks_to_remove_that_field_and_never_deletes_the_item_while_editing() => HeadlessSession.On(() =>
    {
        var entry = _session.Unlocked!.ReadEntries().Single();
        var name = new EntryName(entry.GroupPath, entry.Title);
        Assert.True(_session.Unlocked.SetFields(name, [new FieldWrite("Region", "eu-west-1", Protect: false)]));
        using var shell = NewShell();
        var items = Assert.IsType<EntriesViewModel>(shell.Content);
        items.Selected = items.Rows.Single();
        var detail = items.Detail!;
        var region = detail.Fields.Single(field => field.Name == "Region");
        IInputElement? focused = new Button { DataContext = region };
        var commands = Commands(shell, focused: () => focused);

        Find(commands, "Delete").Run();

        Assert.Same(region, detail.RemovingField);
        Assert.False(items.IsConfirmingDelete, "Delete on a field's row asked to delete the whole item");
        Assert.Single(items.Rows);
        detail.CancelRemoveFieldCommand.Press();

        detail.EditCommand.Press();
        focused = new Button { DataContext = detail };
        Assert.False(Find(commands, "Delete").CanRun(), "Delete could delete the item while one of its fields was being edited");
        focused = new Button { DataContext = detail.EditedFields.Single(field => field.OpenedName == "Region") };
        Assert.False(Find(commands, "Delete").CanRun(), "Delete could act on a field row while it was being edited");
        Assert.Single(items.Rows);
    });

    /// <summary>A menu bar row that is on takes its chord before the focused field sees it, so both are off there, while the right-click rows still run.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public Task Duplicate_and_Delete_leave_their_keys_to_a_field_and_an_edit(bool mac) => HeadlessSession.On(() =>
    {
        using var shell = NewShell();
        var items = Assert.IsType<EntriesViewModel>(shell.Content);
        items.Selected = items.Rows.Single();
        IInputElement? focused = new TextBox { Text = "typing" };
        var commands = Commands(shell, mac, focused: () => focused);
        var control = mac ? KeyModifiers.Meta : KeyModifiers.Control;
        var delete = mac ? new KeyGesture(Key.Back, KeyModifiers.Meta) : new KeyGesture(Key.Delete);

        Assert.Null(commands.ForChord(Key.D, control));
        Assert.Null(commands.ForChord(delete.Key, delete.KeyModifiers));
        Assert.False(Find(commands, "Duplicate").CanRun());
        var menu = commands.ContextMenu(items.Selected!)!.OfType<AppCommand>().ToList();
        Assert.True(menu.Single(command => command.Header == "Duplicate").CanRun());
        Assert.True(menu.Single(command => command.Header == "Move to Trash").CanRun());

        focused = new Button();
        items.Detail!.EditCommand.Press();
        Assert.Null(commands.ForChord(Key.D, control));
        Assert.Null(commands.ForChord(delete.Key, delete.KeyModifiers));
        items.Detail.CancelCommand.Press();

        commands.ForChord(Key.D, control)!.Run();
        items.DuplicateCommand.ExecutionTask!.Finish();
        Assert.Equal(2, items.Rows.Count);
        Assert.True(items.CanUndo);
        items.UndoCommand.Press();
        Assert.Single(items.Rows);

        items.Selected = items.Rows.Single();
        commands.ForChord(delete.Key, delete.KeyModifiers)!.Run();
        items.DeleteCommand.ExecutionTask!.Finish();
        Assert.Empty(items.Rows);
        Assert.Contains(_session.Unlocked!.ReadRecycled(), deleted => deleted.Title == "example");
        items.UndoCommand.Press();
        Assert.Single(items.Rows);
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task Add_tag_from_the_row_or_pane_context_menu_opens_Edit_at_the_tag_box(bool fromPane) => HeadlessSession.On(() =>
    {
        using var shell = NewShell();
        var items = Assert.IsType<EntriesViewModel>(shell.Content);
        items.Selected = items.Rows.Single();
        var menu = Commands(shell).ContextMenu(fromPane ? items.Detail! : items.Selected!);
        var addTag = Assert.Single(menu!.OfType<AppCommand>(), command => command.Header == "Add tag");

        Assert.True(addTag.CanRun());
        addTag.Run();

        Assert.True(items.Detail!.IsEditing);
        Assert.Equal(NewItemField.Tags, items.Detail.EditStartsAt);
        Assert.False(addTag.CanRun());
    });

    [Fact]
    public Task A_password_text_field_copies_nothing() => HeadlessSession.On(() =>
    {
        var field = new TextBox { PasswordChar = '•', Text = "hunter2" };
        var window = new Window { Content = field };
        window.Show();
        field.Focus();
        field.SelectAll();

        var commands = Commands(shell: null, window: window);

        Assert.False(Find(commands, "Copy").CanRun());
        Assert.False(Find(commands, "Cut").CanRun());
        Assert.True(Find(commands, "Select all").CanRun());
        window.Close();
    });

    [Fact]
    public void Select_all_and_Move_selected_are_off_with_no_key_left_in_notes()
    {
        using var agents = new AgentsSample();
        using var shell = new ShellViewModel(_session, _vault.Home, null, clipboard: _clipboard, clock: new ManualClock(AppClock.Start)) { AgentsOf = _ => (agents, agents) };
        shell.Current = Destinations.Of(DestinationKind.Recommendations);
        var findings = Commands(shell).Menus.Single(group => group.Header == "Item").Entries.OfType<AppSubmenu>().Single(submenu => submenu.Header == "Security").Entries().OfType<AppCommand>();

        Assert.False(findings.Single(command => command.Header == "Select all").CanRun());
        Assert.False(findings.Single(command => command.Header == "Move selected").CanRun());
    }

    [Fact]
    public async Task Create_a_vault_is_off_once_a_form_is_open()
    {
        // A computer that has opened a vault, whose screen is the lock rather than the vault screen's create form.
        _vault.RememberSelf();
        using var locked = new AppVaultSession(CheapKeyDerivation.Policy, new ManualClock(AppClock.Start));
        var picker = new FakeVaultFilePicker { NewPath = Path.Combine(_vault.Home, "new.kdbx") };
        using var unlock = new UnlockViewModel(locked, _vault.Home, picker, () => { });
        var commands = new AppCommands(new AppCommandHost { Session = locked, Shell = () => null, Unlock = () => unlock, Home = _vault.Home });
        var create = Find(commands, "Create a vault…");

        Assert.True(create.CanRun());

        await unlock.StartCreateAsync();

        Assert.True(unlock.IsCreating);
        Assert.False(create.CanRun());
    }

    [Fact]
    public void Uninstall_keypaste_opens_over_the_window_while_a_vault_is_open()
    {
        var login = new RecordingLoginItem();
        var machine = McpClientMachine.From(name => name is "HOME" or "USERPROFILE" ? _vault.Home : null, McpClientMachine.CurrentPlatform);
        using var shell = new ShellViewModel(_session, _vault.Home, null, clipboard: _clipboard, clock: new ManualClock(AppClock.Start))
        {
            ComputerRemoval = () => new ComputerRemovalViewModel(() => new ComputerRemoval(machine, new NothingRuns()) { Login = login }, _vault.Home, new InstallRoute(InstalledBy.Unknown, null, null), TimeProvider.System, () => { }, () => { }, () => { }),
        };
        var uninstall = Find(Commands(shell), "Uninstall keypaste…");

        Assert.True(uninstall.CanRun());
        uninstall.Run();

        Assert.True(shell.Removal?.IsOpen);
        Assert.False(uninstall.CanRun());
        Assert.Equal(0, login.Disables);
    }

    /// <summary>A lock hands an uninstall that has begun to the next screen, so the check that would set the browsers up again doesn't start.</summary>
    [Fact]
    public Task An_uninstall_that_has_begun_outlives_the_window_without_setting_up_browsers_again() => HeadlessSession.On(async () =>
    {
        var tools = new ViewModels.Agents.FakeTools(_vault.Home).ClaudeCode(connected: true);
        tools.Runner.DoesNotStart = "claude";
        var resumed = 0;
        var shell = new ShellViewModel(_session, _vault.Home, null, clipboard: _clipboard, clock: new ManualClock(AppClock.Start))
        {
            ComputerRemoval = () => new ComputerRemovalViewModel(() => new ComputerRemoval(tools.Machine, tools.Runner), _vault.Home, new InstallRoute(InstalledBy.Unknown, null, null), TimeProvider.System, () => { }, () => resumed++, () => { }),
        };
        shell.AskRemoval();
        var removal = shell.Removal!;
        await Session.ClosingTheMainWindowTests.Until(() => removal.IsConfirming);
        Assert.Null(shell.HandOverRemoval());
        await removal.RemoveCommand.ExecuteAsync(null);

        Assert.Same(removal, shell.HandOverRemoval());
        shell.Dispose();

        Assert.Equal((0, true), (resumed, removal.FinishesAtQuit));
        removal.Dispose();
        Assert.Equal(1, resumed);
    });

    [Fact]
    public void Uninstall_keypaste_opens_over_the_unlock_screen_with_every_vault_locked()
    {
        using var locked = new AppVaultSession(CheapKeyDerivation.Policy, new ManualClock(AppClock.Start));
        var login = new RecordingLoginItem();
        var machine = McpClientMachine.From(name => name is "HOME" or "USERPROFILE" ? _vault.Home : null, McpClientMachine.CurrentPlatform);
        using var unlock = new UnlockViewModel(locked, _vault.Home, new FakeVaultFilePicker(), () => { })
        {
            ComputerRemoval = () => new ComputerRemovalViewModel(() => new ComputerRemoval(machine, new NothingRuns()) { Login = login }, _vault.Home, new InstallRoute(InstalledBy.Unknown, null, null), TimeProvider.System, () => { }, () => { }, () => { }),
        };
        var commands = new AppCommands(new AppCommandHost { Session = locked, Shell = () => null, Unlock = () => unlock, Home = _vault.Home });
        var remove = Find(commands, "Uninstall keypaste…");

        Assert.True(remove.CanRun());
        remove.Run();

        Assert.NotNull(unlock.Removal);
        Assert.True(unlock.Removal.IsOpen);
        Assert.False(remove.CanRun());
        Assert.Equal(0, login.Disables);
    }

    [Fact]
    public Task Paste_into_a_masked_field_pastes_once_and_exposes_nothing() => HeadlessSession.On(async () =>
    {
        const string fixture = "pasted-master-7c41";

        using var locked = new AppVaultSession(CheapKeyDerivation.Policy, new ManualClock(AppClock.Start));
        var clipboard = new FakeClipboard();
        using var unlock = new UnlockViewModel(locked, _vault.Home, new FakeVaultFilePicker(), () => { }, paste: clipboard.TryPasteIntoAsync);
        var window = new Window { Content = new UnlockView { DataContext = unlock } };
        window.Show();
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();

        Assert.True(unlock.Offer(_vault.Path_));
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        var field = window.GetVisualDescendants().OfType<MaskedInput>().Single(input => input.Name == "Password");
        field.Focus();
        clipboard.Plant(fixture);

        var commands = new AppCommands(new AppCommandHost { Session = locked, Shell = () => null, Unlock = () => unlock, Window = () => window }, mac: true);
        var paste = Find(commands, "Paste");

        Assert.True(paste.CanRun());
        paste.Run();
        await field.PasteCompleted;

        Assert.Equal(fixture.Length, unlock.MaskedLength);
        AutomationSurface.AssertNothingExposes(window, fixture);
        window.Close();
    });

    [Fact]
    public Task Open_recent_lists_the_vaults_by_name_offers_one_and_clears() => HeadlessSession.On(() =>
    {
        _vault.RememberSelf();
        using var locked = new AppVaultSession(CheapKeyDerivation.Policy, new ManualClock(AppClock.Start));
        using var unlock = new UnlockViewModel(locked, _vault.Home, new FakeVaultFilePicker(), () => { });
        unlock.SelectedPath = null;
        var commands = new AppCommands(new AppCommandHost { Session = locked, Shell = () => null, Unlock = () => unlock, Home = _vault.Home });
        var recent = commands.Menus.Single(menu => menu.Header == "File").Entries.OfType<AppSubmenu>().Single(submenu => submenu.Header == "Open recent");

        var vault = recent.Entries().OfType<AppCommand>().First();
        Assert.Equal("test.kdbx", vault.Header);

        vault.Run();
        Assert.Equal(Path.GetFullPath(_vault.Path_), unlock.SelectedPath);

        recent.Entries().OfType<AppCommand>().Single(command => command.Header == "Clear menu").Run();

        Assert.Equal(["Clear menu"], recent.Entries().OfType<AppCommand>().Select(command => command.Header));
        Assert.False(recent.Entries().OfType<AppCommand>().Single().CanRun());
        Assert.Empty(unlock.Recent);
    });

    [Fact]
    public Task A_handed_files_question_holds_the_menus_like_any_other_dialog() => HeadlessSession.On(() =>
    {
        using var agents = new AgentsSample();
        using var shell = new ShellViewModel(_session, _vault.Home, null, clipboard: _clipboard, clock: new ManualClock(AppClock.Start)) { AgentsOf = _ => (agents, agents) };
        var commands = Commands(shell);
        var other = Path.Combine(_vault.Home, "other.kdbx");

        using (var made = ClaimedVault.Create(other, "another password"))
        {
            made.Save();
        }

        var settings = Find(commands, "Settings…");
        Assert.True(settings.CanRun());

        shell.AskOpenHanded(other, () => { });
        Assert.True(shell.HasHandedPrompt);

        var before = shell.Current;
        Assert.False(settings.CanRun());
        settings.Run();
        Assert.Equal(before, shell.Current);
    });

    private AppCommands Commands(
        ShellViewModel? shell,
        bool mac = true,
        Window? window = null,
        Func<IInputElement?>? focused = null,
        Action<string?>? openAnother = null,
        Action? openWindow = null) =>
        new(
            new AppCommandHost
            {
                Session = _session,
                Shell = () => shell,
                Unlock = () => null,
                Window = () => window,
                Focused = focused,
                Home = _vault.Home,
                OpenAnother = openAnother,
                OpenWindow = openWindow,
            },
            mac);

    private ShellViewModel NewShell() =>
        new(_session, _vault.Home, null, clipboard: _clipboard, clock: new ManualClock(AppClock.Start), picker: new FakeVaultFilePicker());

    private string ForeignVault()
    {
        var path = Path.Combine(_vault.Home, "foreign.kdbx");
        KeePassInterop.WriteForeignUnchecked(path, Encoding.UTF8.GetBytes("foreign-source"), null, "Argon2id", "ChaCha20");
        return path;
    }

    private static bool Drained(bool done)
    {
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        return done;
    }

    private static AppCommand Find(AppCommands commands, string header) =>
        commands.AppMenu.Concat(commands.Menus.SelectMany(menu => menu.Entries)).SelectMany(Flat).First(command => command.Header == header);

    private static IEnumerable<AppCommand> Flat(AppMenuEntry entry) => entry switch
    {
        AppCommand command => [command],
        AppSubmenu { Header: not "Open recent" } submenu => submenu.Entries().SelectMany(Flat),
        _ => [],
    };

    private static IEnumerable<string> Headers(IEnumerable<AppMenuEntry> entries) =>
        entries.OfType<AppCommand>().Where(command => command.IsShown).Select(command => command.Header);
}
