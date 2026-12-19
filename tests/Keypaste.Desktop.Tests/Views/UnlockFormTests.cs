using System.Xml.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.VisualTree;
using Keypaste.Core.Tests;
using Keypaste.Desktop.Controls;
using Keypaste.Desktop.Session;
using Keypaste.Desktop.Tests.Rendering;
using Keypaste.Desktop.ViewModels;
using Keypaste.Desktop.Views;
using Keypaste.Desktop.Views.Shell;
using Xunit;

namespace Keypaste.Desktop.Tests.Views;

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

    /// <summary>A damaged backup is listed, dim and said to be damaged, but can't be chosen, as A04 draws it; a sound copy can.</summary>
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
        using var model = new UnlockViewModel(session, fixture.Home, new FakeVaultFilePicker(), () => { });
        var window = Show(model);

        model.StartRestoreCommand.Press();
        WindowInput.Drain();
        var list = Named<ComboBox>(window, "BackupList");
        list.IsDropDownOpen = true;
        WindowInput.Drain();

        var rows = model.Restore!.Rows;
        Assert.Contains(rows, row => row.IsDamaged);
        Assert.Contains(rows, row => !row.IsDamaged);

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

        await model.StartCreateAsync();
        WindowInput.Drain();
        Assert.True(string.IsNullOrEmpty(live.Text));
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
