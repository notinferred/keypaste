using Avalonia.Controls;
using Avalonia.VisualTree;
using Keypaste.Core;
using Keypaste.Core.Tests;
using Keypaste.Desktop.Tests.Rendering;
using Keypaste.Desktop.Views.Items;
using Xunit;

namespace Keypaste.Desktop.Tests.Views.Items;

/// <summary>
/// The claims about the organize controls that are only true of a real visual tree.
/// </summary>
/// <remarks>
/// A compiled binding to a property that does not exist is already a build error, so this is not
/// here to check binding paths, with one exception: the pane's Duplicate reaches across data contexts
/// to the screen's own command, and an ancestor selector resolves at runtime. It fails as a button that
/// does nothing, which nothing else would notice. A rename's button once named <c>$parent[ContentControl]</c>,
/// copied from <c>EnvSetsView</c>; a <c>ScrollViewer</c> is a <c>ContentControl</c>, so the selector stopped at
/// the pane's own scroll viewer and the button was inert. The pane names <c>$parent[views:EntriesView]</c> now,
/// which has exactly one match.
/// </remarks>
[Trait("Level", "UI")]
public sealed class EntriesViewOrganizeTests : IDisposable
{
    internal const string Master = "correct horse battery staple";

    private readonly string _directory;
    private readonly string _vaultPath;

    public EntriesViewOrganizeTests()
    {
        _directory = Directory.CreateTempSubdirectory("keypaste-organize-view-").FullName;
        _vaultPath = Path.Combine(_directory, "vault.kdbx");

        using var vault = ClaimedVault.Create(_vaultPath, Master);
        vault.AddEntry(new VaultEntry
        {
            Title = "production",
            Username = "dba@example.test",
            Password = "p",
            GroupPath = "servers",
        });
        vault.Save();
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_directory, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    /// <summary>The pane's Duplicate reaches the screen's command across the same two data contexts, and the copy is selected.</summary>
    [Fact]
    public Task The_pane_button_duplicates_the_item() => HeadlessSession.On(() =>
    {
        using var context = New();
        var window = Shown(context);

        context.Entries.Selected = context.Entries.Rows.Single(row => row.Title == "production");
        window.UpdateLayout();

        PressInPaneMenu(window, "DuplicateEntry");

        Assert.Null(context.Entries.Error);
        Assert.Equal(new EntryName("servers", "production (copy)"), context.Entries.Selected?.Name);
    });

    private static void PressInPaneMenu(Window window, string name)
    {
        var (menu, _) = Menus.Open(Named<Button>(window, "EntryMenu")!);
        var item = Menus.Item(menu, name);
        item.Command!.Press(item.CommandParameter);
        menu.Hide();
        WindowInput.Drain();
    }

    private static T? Named<T>(Window window, string name)
        where T : Control =>
        window.GetVisualDescendants().OfType<T>().FirstOrDefault(control => control.Name == name);

    private static Window Shown(UnlockedScreens context)
    {
        var window = new Window { Content = new EntriesView { DataContext = context.Entries } };
        window.Show();
        // The window comes in front before a menu opens, as a person's has, since its coming in front closes every open menu.
        WindowInput.Drain();
        window.UpdateLayout();
        return window;
    }

    private UnlockedScreens New() => new(_vaultPath, Master);
}
