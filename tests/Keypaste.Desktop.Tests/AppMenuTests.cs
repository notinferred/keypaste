using System.Text;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Keypaste.Core.Internal;
using Keypaste.Core.Tests;
using Keypaste.Desktop.Controls;
using Keypaste.Desktop.Session;
using Keypaste.Desktop.ViewModels.Shell;
using Xunit;

namespace Keypaste.Desktop.Tests;

/// <summary>
/// The commands drawn as menus: the macOS menu bar, its app menu and the Dock's, and the menu button's flyout on
/// Windows and Linux, each item running its command, off while the command cannot run, and showing its chord.
/// </summary>
[Trait("Level", "UI")]
public sealed class AppMenuTests : IDisposable
{
    private readonly TempVault _vault = new();
    private readonly AppVaultSession _session;

    public AppMenuTests()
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
    public Task A_folder_in_the_flyout_is_not_drawn_again_each_time_it_opens_while_open_recent_is() => HeadlessSession.On(() =>
    {
        var commands = Commands(null!, mac: false);
        var flyout = AppMenu.Flyout(commands.AppMenu, commands.Menus);
        MenuItem Under(string menu, string header) =>
            flyout.Items.OfType<MenuItem>().Single(item => item.Header as string == menu).Items.OfType<MenuItem>().Single(item => item.Header as string == header);
        var field = Under("Item", "Field");
        var recent = Under("File", "Open recent");
        var fieldItem = field.Items[0];
        var recentItem = recent.Items[^1];

        field.RaiseEvent(new RoutedEventArgs(MenuItem.SubmenuOpenedEvent));
        recent.RaiseEvent(new RoutedEventArgs(MenuItem.SubmenuOpenedEvent));

        Assert.Same(fieldItem, field.Items[0]);
        Assert.NotSame(recentItem, recent.Items[^1]);
    });

    [Fact]
    public Task The_mac_menu_bar_draws_each_menu_and_its_items_run_their_commands() => HeadlessSession.On(() =>
    {
        var foreign = Path.Combine(_vault.Home, "foreign.kdbx");
        KeePassInterop.WriteForeignUnchecked(foreign, Encoding.UTF8.GetBytes("foreign-source"), null, "Argon2id", "ChaCha20");
        using var shell = new ShellViewModel(_session, _vault.Home, null, clock: new ManualClock(AppClock.Start), picker: new FakeVaultFilePicker { ExistingPath = foreign });
        var commands = Commands(shell, mac: true);

        var bar = AppMenu.Bar(commands.Menus);
        var menus = bar.Items.OfType<NativeMenuItem>().ToDictionary(item => item.Header!, item => item.Menu!, StringComparer.Ordinal);
        Assert.Equal(["File", "Edit", "Item", "Project", "Agents", "View", "Window", "Help"], menus.Keys);

        var newItem = Item(menus["File"], "New item…");
        Assert.Equal(new KeyGesture(Key.N, KeyModifiers.Meta), newItem.Gesture);
        Assert.NotNull(menus["File"].Items.OfType<NativeMenuItem>().Single(item => item.Header == "Open recent").Menu);
        Assert.NotEmpty(menus["File"].Items.OfType<NativeMenuItemSeparator>());

        var searched = 0;
        shell.SearchFocusRequested += (_, _) => searched++;
        Item(menus["Edit"], "Find").Command!.Press();
        Assert.Equal(1, searched);

        var import = Item(menus["File"], AppCommands.ImportHeader);
        Assert.True(import.Command!.CanExecute(null));
        import.Command.Press();
        Assert.True(shell.HasImport);
        Assert.False(import.Command.CanExecute(null), "Import is on while an import is open");
        Assert.False(newItem.Command!.CanExecute(null), "New item is on while an import is open");

        var app = AppMenu.Native(commands.AppMenu);
        Assert.Equal(["About keypaste…", "Settings…", "Hide keypaste", "Hide others", "Show all", "Quit keypaste"],
            app.Items.OfType<NativeMenuItem>().Where(item => item is not NativeMenuItemSeparator && item.IsVisible).Select(item => item.Header));
        Assert.Equal(new KeyGesture(Key.Q, KeyModifiers.Meta), Item(app, "Quit keypaste").Gesture);
    });

    /// <summary>A command's tooltip, such as the reference Copy reference copies, shows in the mac menu bar too, and follows what it acts on.</summary>
    [Fact]
    public Task A_commands_tooltip_shows_in_the_mac_menu_bar_and_follows_its_row() => HeadlessSession.On(() =>
    {
        var tip = "kp://acme-api/dev/DATABASE_URL";
        var command = new AppCommand("Copy reference", [], () => true, () => { }) { Tip = () => tip };
        var item = Item(AppMenu.Native([command]), "Copy reference");
        Assert.Equal("kp://acme-api/dev/DATABASE_URL", item.ToolTip);

        tip = "kp://acme-api/prod/DATABASE_URL";
        command.Reword();
        Assert.Equal("kp://acme-api/prod/DATABASE_URL", item.ToolTip);
    });

    [Fact]
    public Task The_menu_button_opens_the_same_menus_with_their_chords_shown() => HeadlessSession.On(() =>
    {
        using var shell = new ShellViewModel(_session, _vault.Home, null, clock: new ManualClock(AppClock.Start), picker: new FakeVaultFilePicker());
        var commands = Commands(shell, mac: false);

        var flyout = AppMenu.Flyout(commands.AppMenu, commands.Menus);
        var groups = flyout.Items.OfType<MenuItem>().ToDictionary(item => (string)item.Header!, StringComparer.Ordinal);
        Assert.Equal(["keypaste", "File", "Edit", "Item", "Project", "Agents", "View", "Window", "Help"], groups.Keys);

        var settings = Child(groups["keypaste"], "Settings…");
        Assert.Equal(new KeyGesture(Key.OemComma, KeyModifiers.Control), settings.InputGesture);
        Assert.Null(settings.HotKey);

        settings.Command!.Press();
        Assert.Equal(Navigation.DestinationKind.Settings, shell.Current.Kind);

        Assert.Equal(new KeyGesture(Key.F11), Child(groups["View"], "Enter full screen").InputGesture);
        Assert.Contains(groups["File"].Items, item => item is Separator);
    });

    [Fact]
    public Task The_account_menu_holds_the_two_sign_outs_alone() => HeadlessSession.On(() =>
    {
        var commands = Commands(null!, mac: false);

        var flyout = AppMenu.Flyout(commands.AppMenu, commands.Menus);
        var account = Child(flyout.Items.OfType<MenuItem>().Single(item => (string?)item.Header == "File"), "keypaste account");

        Assert.Equal(["Sign out", "Sign out of every computer…"], account.Items.OfType<MenuItem>().Select(item => (string?)item.Header));
    });

    [Fact]
    public Task The_Dock_menu_searches_locks_and_opens_a_vault() => HeadlessSession.On(() =>
    {
        var opened = 0;
        var searched = 0;
        var commands = new AppCommands(
            new AppCommandHost
            {
                Session = _session,
                Shell = () => null,
                Unlock = () => null,
                OpenWindow = () => opened++,
                Search = () => searched++,
            },
            mac: true);

        var dock = AppMenu.Native(commands.Dock);
        var search = Item(dock, "Search…");
        Assert.True(search.Command!.CanExecute(null));
        search.Command.Press();
        Assert.Equal(1, searched);

        Assert.DoesNotContain(dock.Items.OfType<NativeMenuItem>(), item => item.Header == "Run again");
        var lockNow = Item(dock, "Lock");

        Assert.True(lockNow.Command!.CanExecute(null));
        lockNow.Command.Press();
        Eventually.Holds(() => !_session.IsUnlocked, TimeSpan.FromSeconds(10), "the Dock's Lock did not lock");
        Assert.False(lockNow.Command.CanExecute(null));
        Assert.NotNull(Item(dock, "Open vault…"));
    });

    private AppCommands Commands(ShellViewModel shell, bool mac) =>
        new(new AppCommandHost { Session = _session, Shell = () => shell, Unlock = () => null, Home = _vault.Home }, mac);

    private static NativeMenuItem Item(NativeMenu menu, string header) =>
        menu.Items.OfType<NativeMenuItem>().Single(item => item.Header == header);

    private static MenuItem Child(MenuItem group, string header) =>
        group.Items.OfType<MenuItem>().Single(item => (string?)item.Header == header);
}
