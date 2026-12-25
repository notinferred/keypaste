using System.Xml.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.VisualTree;
using Keypaste.Core.HardwareKeys;
using Keypaste.Core.Tests;
using Keypaste.Core.Tests.HardwareKeys;
using Keypaste.Desktop.Controls;
using Keypaste.Desktop.Platform;
using Keypaste.Desktop.Session;
using Keypaste.Desktop.Tests.Rendering;
using Keypaste.Desktop.ViewModels.Vaults;
using Keypaste.Desktop.Views.Shell;
using Keypaste.Desktop.Views.Vaults;
using Xunit;

namespace Keypaste.Desktop.Tests.Views.Vaults;

/// <summary>The one unlock form, in the full-window column, as the lock screen and a vault locked in the shell both draw it.</summary>
[Trait("Level", "UI")]
public sealed class UnlockFormTests
{
    [Fact]
    public Task The_password_field_keeps_a_form_fields_height_with_the_keyboard_in_it_and_Unlock_under_it_is_as_tall() => HeadlessSession.On(() =>
    {
        using var fixture = new TempVault();
        fixture.RememberSelf();
        using var session = new AppVaultSession(CheapKeyDerivation.Policy, new ManualClock(AppClock.Start));
        using var model = new UnlockViewModel(session, fixture.Home, new FakeVaultFilePicker(), () => { });
        var window = Show(model);

        var password = Named<MaskedInput>(window, "Password");
        var unlock = Named<Button>(window, "Unlock");
        Assert.True(password.IsKeyboardFocusWithin);
        Assert.Equal(34, password.Bounds.Height);
        Assert.Equal(34, unlock.Bounds.Height);
        Assert.True(unlock.TranslatePoint(default, window)!.Value.Y > password.TranslatePoint(default, window)!.Value.Y);

        Named<Button>(window, "UseAKey").Focus();
        WindowInput.Drain();
        Assert.False(password.IsKeyboardFocusWithin);
        Assert.Equal(34, password.Bounds.Height);
    });

    [Fact]
    public Task The_vault_is_named_as_a_screens_heading_over_a_400_wide_field_with_Use_a_key_between_it_and_Unlock() => HeadlessSession.On(() =>
    {
        using var fixture = new TempVault();
        fixture.RememberSelf();
        using var session = new AppVaultSession(CheapKeyDerivation.Policy, new ManualClock(AppClock.Start));
        using var model = new UnlockViewModel(session, fixture.Home, new FakeVaultFilePicker(), () => { });
        var window = Show(model);

        var heading = Named<TextBlock>(window, "UnlockHeading");
        Assert.Equal(20, heading.FontSize);
        Assert.Equal(FontWeight.SemiBold, heading.FontWeight);
        Assert.Equal(1, Avalonia.Automation.AutomationProperties.GetHeadingLevel(heading));

        var password = Named<MaskedInput>(window, "Password");
        var unlock = Named<Button>(window, "Unlock");
        Assert.Equal(400, password.Bounds.Width);
        Assert.Equal(400, unlock.Bounds.Width);
        // As the drawing (A01): Use a key 10 under the field and 30 tall, then Unlock 24 under it.
        var useAKey = Named<Button>(window, "UseAKey");
        Assert.Equal(10, Top(useAKey, window) - Bottom(password, window));
        Assert.Equal(64, Top(unlock, window) - Bottom(password, window));
        Assert.True(Top(Named<TextBlock>(window, "PasswordLabel"), window) > Bottom(Named<TextBlock>(window, "UnlockFile"), window));
    });

    /// <summary>Use a key's menu names the make of hardware key it takes, in the row and to a screen reader (A01, key menu).</summary>
    [Fact]
    public Task Use_a_keys_menu_says_the_hardware_key_is_a_YubiKey() => HeadlessSession.On(() =>
    {
        using var fixture = new TempVault();
        fixture.RememberSelf();
        using var session = new AppVaultSession(CheapKeyDerivation.Policy, new ManualClock(AppClock.Start), hardwareKeys: new SoftwareYubiKey(new byte[20]));
        using var model = new UnlockViewModel(session, fixture.Home, new FakeVaultFilePicker(), () => { });
        var window = Show(model);

        var (menu, _) = Menus.Open(Named<Button>(window, "UseAKey"));
        var row = Menus.Rows(menu).Single(item => item.Name == "UseHardwareKey");

        Assert.Equal(["Hardware key", "YubiKey"], row.GetVisualDescendants().OfType<TextBlock>().Where(text => text.IsEffectivelyVisible && !string.IsNullOrEmpty(text.Text)).Select(text => text.Text));
        Assert.Equal("Hardware key, YubiKey", Avalonia.Automation.Peers.ControlAutomationPeer.CreatePeerForElement(row).GetName());
        Assert.Equal(260, row.FindAncestorOfType<MenuFlyoutPresenter>()!.Bounds.Width);
        menu.Hide();
        window.Close();
    });

    /// <summary>
    /// A wait is not a refusal: while a YubiKey waits for its touch, Create a vault and Restore a backup at the foot take no press but keep
    /// their accent at rest, as 112 draws them, rather than going dim as a refused link does.
    /// </summary>
    [Fact]
    public Task While_an_unlock_waits_the_foots_links_take_no_press_and_keep_their_look_at_rest() => HeadlessSession.On(async () =>
    {
        using var home = new TempHome();
        var secret = Convert.FromHexString("3c1d5e7f90a2b4c6d8e0f1325476980badcfe102");
        var path = Path.Combine(home.Path, "keyed.kdbx");

        using (var key = new HardwareKey(new SoftwareYubiKey(secret), 2))
        using (var created = ClaimedVault.CreateWith(path, TempVault.Password, null, key))
        {
            created.Save();
        }

        var backups = Directory.CreateDirectory(Core.VaultBackups.DirectoryFor(path)).FullName;
        File.Copy(path, Path.Combine(backups, "keyed.20261216T194700Z.kdbx"));
        Core.Recent.RecentVaults.Save(Core.Home.KeypasteHome.RecentPath(home.Path), [new Core.Recent.RecentVault(path, AppClock.Start, HardwareKeySlot: 2)]);
        using var session = new AppVaultSession(CheapKeyDerivation.Policy, new ManualClock(AppClock.Start), home: home.Path, hardwareKeys: new SoftwareYubiKey(secret) { NeverTouched = true });
        using var model = new UnlockViewModel(session, home.Path, new FakeVaultFilePicker(), () => { }, UiThread.Post);
        Assert.True(model.UsesHardwareKey);
        var window = Show(model);
        var links = new[] { Named<Button>(window, "CreateAVaultFoot"), Named<Button>(window, "RestoreBackupFoot") };
        Assert.All(links, link => Assert.True(link.IsEffectivelyVisible, link.Name));
        var atRest = links.Select(Ink).ToList();

        model.Type('a');
        var unlocking = model.UnlockAsync();
        Eventually.Holds(() => { WindowInput.Drain(); return model.IsWaitingForTouch; }, TimeSpan.FromSeconds(10), "the unlock never waited for a touch");

        Assert.All(links, link => Assert.False(link.IsEffectivelyEnabled, $"{link.Name} took a press while the unlock waited"));
        Assert.Equal(atRest, links.Select(Ink));

        model.CancelTouchCommand.Press();
        await unlocking;
    });

    /// <summary>While the upgrade runs Not now and the foot's links are off and drawn off, and are ready again once the upgrade has failed (A02, upgrading and failed).</summary>
    [Fact]
    public Task Not_now_and_the_foots_links_are_drawn_off_while_the_upgrade_runs() => HeadlessSession.On(() =>
    {
        using var fixture = new TempVault();
        fixture.RememberSelf();
        using var session = new AppVaultSession(CheapKeyDerivation.Policy, new ManualClock(AppClock.Start));
        using var model = new UnlockViewModel(session, fixture.Home, new FakeVaultFilePicker(), () => { });
        var window = Show(model);
        Set(nameof(model.UpgradeAsk), "Upgrade?");
        Button[] ways = [Named<Button>(window, "NotNow"), Named<Button>(window, "OpenAnotherVault"), Named<Button>(window, "CreateAVaultFoot")];
        Assert.All(ways, way => Assert.True(way.IsEffectivelyEnabled, way.Name));
        var ready = ways.Select(Ink).ToList();
        Assert.True(window.TryFindResource("KpDim", window.ActualThemeVariant, out var dim));
        var off = ((ISolidColorBrush)dim!).Color;
        Assert.DoesNotContain(off, ready.OfType<Color>());

        Set(nameof(model.Busy), true);
        Assert.All(ways, way => Assert.False(way.IsEffectivelyEnabled, way.Name));
        Assert.All(ways, way => Assert.Equal(off, Ink(way)));
        Assert.All(ways[1..], link => Assert.Equal(default, Face(link).BoxShadow));

        Set(nameof(model.Busy), false);
        Assert.All(ways, way => Assert.True(way.IsEffectivelyEnabled, way.Name));
        Assert.Equal(ready, ways.Select(Ink));

        void Set(string property, object value)
        {
            typeof(UnlockViewModel).GetProperty(property, System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.SetValue(model, value);
            WindowInput.Drain();
        }
    });

    /// <summary>While a backup is checked Cancel and the foot's links are off and drawn off, and are ready again once the check ends (A04, checking).</summary>
    [Fact]
    public Task Cancel_and_the_foots_links_are_drawn_off_while_a_backup_is_checked() => HeadlessSession.On(() =>
    {
        using var fixture = new TempVault();
        fixture.RememberSelf();
        var backups = Directory.CreateDirectory(Core.VaultBackups.DirectoryFor(fixture.Path_)).FullName;
        File.Copy(fixture.Path_, Path.Combine(backups, $"{Path.GetFileNameWithoutExtension(fixture.Path_)}.20261216T194700Z.kdbx"));
        using var session = new AppVaultSession(CheapKeyDerivation.Policy, new ManualClock(AppClock.Start));
        using var model = new UnlockViewModel(session, fixture.Home, new FakeVaultFilePicker(), () => { }, UiThread.Post);
        var window = Show(model);
        model.StartRestoreCommand.Press();
        WindowInput.Drain();
        Button[] ways = [Named<Button>(window, "CancelRestore"), Named<Button>(window, "OpenAnotherVault"), Named<Button>(window, "CreateAVaultFoot")];
        Assert.All(ways, way => Assert.True(way.IsEffectivelyEnabled, way.Name));
        var ready = ways.Select(Ink).ToList();
        Assert.True(window.TryFindResource("KpDim", window.ActualThemeVariant, out var dim));

        Check(true);
        Assert.All(ways, way => Assert.False(way.IsEffectivelyEnabled, way.Name));
        Assert.All(ways, way => Assert.Equal(((ISolidColorBrush)dim!).Color, Ink(way)));

        Check(false);
        Assert.All(ways, way => Assert.True(way.IsEffectivelyEnabled, way.Name));
        Assert.Equal(ready, ways.Select(Ink));

        void Check(bool runs)
        {
            typeof(RestoreBackupViewModel).GetProperty(nameof(RestoreBackupViewModel.Busy), System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.SetValue(model.Restore, runs);
            WindowInput.Drain();
        }
    });

    private static Color? Ink(Button button) => (Face(button).Foreground as ISolidColorBrush)?.Color;

    private static ContentPresenter Face(Button button) =>
        button.GetVisualDescendants().OfType<ContentPresenter>().First(part => part.Name == "PART_ContentPresenter");

    /// <summary>A damaged backup is listed, dim and said to be damaged, but can't be chosen, from the open list or by the arrow keys on the closed one; the form says why.</summary>
    [Fact]
    public Task A_damaged_backup_is_listed_but_cannot_be_chosen() => HeadlessSession.On(() =>
    {
        using var fixture = new TempVault();
        fixture.RememberSelf();
        var backups = Directory.CreateDirectory(Core.VaultBackups.DirectoryFor(fixture.Path_)).FullName;
        var name = Path.GetFileNameWithoutExtension(fixture.Path_);
        File.Copy(fixture.Path_, Path.Combine(backups, $"{name}.20261216T194700Z.kdbx"));
        File.WriteAllText(Path.Combine(backups, $"{name}.20261202T101400Z.kdbx"), "damaged");
        using var session = new AppVaultSession(CheapKeyDerivation.Policy, new ManualClock(AppClock.Start));
        using var model = new UnlockViewModel(session, fixture.Home, new FakeVaultFilePicker(), () => { }, UiThread.Post);
        var window = Show(model);

        model.StartRestoreCommand.Press();
        WindowInput.Drain();
        var list = Named<ComboBox>(window, "BackupList");
        var rows = model.Restore!.Rows;
        Assert.Contains(rows, row => row.IsDamaged);
        Assert.Contains(rows, row => !row.IsDamaged);

        // The list never opened has no items to disable, so the arrow keys reach the damaged copy: it is refused there too, and said why.
        var chosen = model.Restore.Selected;
        Assert.False(chosen!.IsDamaged);
        list.Focus();
        WindowInput.Drain();

        for (var press = 0; press < rows.Count; press++)
        {
            window.KeyPressQwerty(PhysicalKey.ArrowDown, RawInputModifiers.None);
            window.KeyReleaseQwerty(PhysicalKey.ArrowDown, RawInputModifiers.None);
            WindowInput.Drain();
        }

        Assert.False(list.IsDropDownOpen, "the arrow keys opened the list");
        Assert.Same(chosen, model.Restore.Selected);
        Assert.Same(chosen, list.SelectedItem);
        var said = window.GetVisualDescendants().OfType<TextBlock>().Single(text => text.Classes.Contains("form-message") && text.IsEffectivelyVisible);
        Assert.Equal("That copy is damaged, so it can't be restored.", said.Text);

        // Opened, the damaged copy's item takes no press.
        list.IsDropDownOpen = true;
        WindowInput.Drain();

        foreach (var row in rows)
        {
            var item = Assert.IsType<ComboBoxItem>(list.ContainerFromItem(row));
            Assert.Equal(!row.IsDamaged, item.IsEffectivelyEnabled);
        }

        list.IsDropDownOpen = false;
        WindowInput.Drain();
    });

    private static double Top(Visual control, Window window) => control.TranslatePoint(default, window)!.Value.Y;

    private static double Bottom(Visual control, Window window) => Top(control, window) + control.Bounds.Height;

    [Fact]
    public Task Opening_the_create_form_drops_the_refusal_the_screen_reader_last_heard() => HeadlessSession.On(async () =>
    {
        using var fixture = new TempVault();
        fixture.RememberSelf();
        var picker = new FakeVaultFilePicker { NewPath = Path.Combine(fixture.Home, "created.kdbx") };
        using var session = new AppVaultSession(CheapKeyDerivation.Policy, new ManualClock(AppClock.Start));
        using var model = new UnlockViewModel(session, fixture.Home, picker, () => { });
        var window = Show(model);
        var live = window.GetVisualDescendants().OfType<TextBlock>().First(text => text.Classes.Contains("live"));

        model.Type('x');
        await model.UnlockAsync();
        WindowInput.Drain();
        Assert.Equal("Wrong password or key file.", live.Text);
        var password = window.GetVisualDescendants().OfType<MaskedInput>().Single(control => control.Name == "Password");
        Assert.True(password.Editor!.IsFocused);
        var frame = password.GetVisualDescendants().OfType<Border>().Single(part => part.Name == "Frame");
        var cue = password.GetVisualDescendants().OfType<Border>().Single(part => part.Name == "ErrorFocus");
        Assert.Equal(password.FindResource(password.ActualThemeVariant, "KpDangerLine"), frame.BoxShadow);
        Assert.Equal(password.FindResource(password.ActualThemeVariant, "KpEditLine"), cue.BoxShadow);

        await model.StartCreateAsync();
        WindowInput.Drain();
        Assert.True(string.IsNullOrEmpty(live.Text));
    });

    /// <summary>A key file that is gone turns its own row's line red over the message, which is said once (A01, key file missing).</summary>
    [Fact]
    public Task A_missing_key_files_row_is_drawn_refused_and_its_message_is_said_once() => HeadlessSession.On(() =>
    {
        using var fixture = new TempVault();
        var keyfile = Path.Combine(fixture.Home, "gone.keyx");
        Core.Recent.RecentVaults.Save(Core.Home.KeypasteHome.RecentPath(fixture.Home), [new Core.Recent.RecentVault(fixture.Path_, AppClock.Start, keyfile)]);
        using var session = new AppVaultSession(CheapKeyDerivation.Policy, new ManualClock(AppClock.Start));
        using var model = new UnlockViewModel(session, fixture.Home, new FakeVaultFilePicker(), () => { });
        var window = new MainWindow();
        window.FindControl<ContentControl>("Root")!.Content = new UnlockView { DataContext = model };
        List<string?> said = [];
        window.Show();
        var live = window.GetVisualDescendants().OfType<TextBlock>().First(text => text.Classes.Contains("live"));
        said.Add(live.Text);
        live.PropertyChanged += (_, change) =>
        {
            if (change.Property == TextBlock.TextProperty)
            {
                said.Add(live.Text);
            }
        };
        WindowInput.Drain();

        Assert.True(model.IsKeyfileMissing);
        Assert.False(model.IsKeyfileRefused);
        var row = Named<Border>(window, "KeyfileRow");
        Assert.Equal(row.FindResource(row.ActualThemeVariant, "KpDangerLine"), row.BoxShadow);
        Assert.Equal([model.KeyfileHelp], said.Where(line => !string.IsNullOrEmpty(line)));

        model.ClearKeyfileCommand.Execute(null);
        WindowInput.Drain();
        Assert.False(row.IsEffectivelyVisible);
        window.Close();
    });

    /// <summary>A ghost class drawn after primary's wins, so a button carrying both shows no fill; the two are swapped, never combined.</summary>
    [Fact]
    public void No_button_carries_both_ghost_and_primary()
    {
        var views = Directory.GetFiles(Path.Combine(RepoRoot(), "src", "Keypaste.Desktop", "Views"), "*.axaml", SearchOption.AllDirectories);
        var both = views
            .SelectMany(view => XDocument.Load(view).Descendants().Select(element => (View: Path.GetFileName(view), Element: element)))
            .Where(found => Classes(found.Element) is var classes && classes.Contains("ghost") && classes.Contains("primary"))
            .Select(found => $"{found.View}: {found.Element.Attribute("Name")?.Value ?? found.Element.Name.LocalName}")
            .ToList();

        Assert.Empty(both);
    }

    /// <summary>An app a test makes reads no KeePassXC settings of the computer it runs on unless the test gives it some.</summary>
    [Fact]
    public Task An_app_given_no_KeePassXC_settings_reads_none() => HeadlessSession.On(() =>
    {
        using var app = new App();
        Assert.Empty(app.KeePassXcConfigs());
    });

    /// <summary>The app a person starts offers the databases KeePassXC last opened on this computer.</summary>
    /// <remarks>The mutation that must fail it: the line taken out of Program.cs, or made a comment.</remarks>
    [Fact]
    public void Program_gives_the_app_this_computers_KeePassXC_settings() =>
        Assert.Contains(
            File.ReadLines(Path.Combine(RepoRoot(), "src", "Keypaste.Desktop", "Program.cs")),
            line => line.Trim() == $"{nameof(App.KeePassXcConfigs)} = KeePassXcDatabases.LocalConfigPaths,");

    private static string RepoRoot()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            if (File.Exists(Path.Combine(directory.FullName, "keypaste.app.slnx")))
            {
                return directory.FullName;
            }
        }

        throw new InvalidOperationException("the repository is not above the tests");
    }

    private static HashSet<string> Classes(XElement element)
    {
        var classes = (element.Attribute("Classes")?.Value ?? string.Empty).Split(' ', StringSplitOptions.RemoveEmptyEntries).ToHashSet(StringComparer.Ordinal);
        classes.UnionWith(element.Attributes().Select(attribute => attribute.Name.LocalName).Where(name => name.StartsWith("Classes.", StringComparison.Ordinal)).Select(name => name["Classes.".Length..]));
        return classes;
    }

    private static T Named<T>(Window window, string name)
        where T : Control =>
        window.GetVisualDescendants().OfType<T>().Single(control => control.Name == name);

    private static MainWindow Show(UnlockViewModel model)
    {
        var window = new MainWindow();
        window.FindControl<ContentControl>("Root")!.Content = new UnlockView { DataContext = model };
        window.Show();
        WindowInput.Drain();
        return window;
    }
}
