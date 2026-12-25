using Avalonia.Automation.Peers;
using Avalonia.Automation.Provider;
using Avalonia.Controls;
using Keypaste.Core;
using Keypaste.Core.Tests;
using Keypaste.Desktop.Controls;
using Keypaste.Desktop.Navigation;
using Keypaste.Desktop.Tests.Rendering;
using Keypaste.Desktop.Tests.ViewModels.Items;
using Keypaste.Desktop.ViewModels.Items;
using Keypaste.Desktop.ViewModels.Projects;
using Xunit;

namespace Keypaste.Desktop.Tests.Controls;

/// <summary>A screen reader that keeps a list's rows until the list says they changed, as Linux's does, holds the rows there are now.</summary>
[Trait("Level", "UI")]
public sealed class ListRowChangesTests
{
    [Fact]
    public Task An_item_added_moved_or_removed_reaches_the_reader() => HeadlessSession.On(() =>
    {
        using var shell = Open(vault =>
        {
            vault.AddEntry(new VaultEntry { Title = "alpha", Password = "first-password" });
            vault.AddEntry(new VaultEntry { Title = "zulu", Password = "last-password" });
        });
        var entries = shell.Show<EntriesViewModel>(DestinationKind.Entries);
        entries.SortByCommand.Execute("title");
        shell.Settle();
        var reader = new Reader(shell.Named<ListBox>("Rows"));

        NewItemForm.Open(entries, "middle");
        entries.ConfirmAddCommand.Press();
        shell.Settle();
        reader.HoldsTheRowsShown("an item was added", shows: "middle");

        entries.RunSortCommand.Execute(true);
        shell.Settle();
        reader.HoldsTheRowsShown("the order was turned round");

        entries.Selected = entries.Rows.Single(row => row.Title == "alpha");
        entries.DeleteCommand.Execute(null);
        shell.Settle();
        reader.HoldsTheRowsShown("an item was deleted", hides: "alpha");
    });

    [Fact]
    public Task A_project_added_moved_or_removed_reaches_the_reader() => HeadlessSession.On(async () =>
    {
        using var shell = Open(vault => ProjectVariables.Set(vault, "website", "SITE_KEY", "site-value"));
        var project = shell.OpenProject();
        shell.Window.Width = 1280;
        shell.Settle();
        var reader = new Reader(shell.Named<ListBox>("Nav"));

        Write(shell, vault => ProjectVariables.Set(vault, "payments", "PAY_KEY", "pay-value"));
        shell.Settle();
        reader.HoldsTheRowsShown("a project was added", shows: "payments");

        project.BeginRenameCommand.Press();
        shell.Settle();
        shell.Named<TextBox>("RenameTo").SelectAll();
        WindowInput.Type(shell.Window, "zebra");
        WindowInput.Enter(shell.Window);
        shell.Settle();
        reader.HoldsTheRowsShown("a project's new name moved it", shows: "zebra", hides: "billing");

        project = Assert.IsType<EnvProjectViewModel>(Assert.IsType<EnvSetsViewModel>(shell.Shell.Content).OpenProject);
        project.BeginDeleteCommand.Press();
        shell.Settle();
        await project.ConfirmRemovalCommand.ExecuteAsync(null);
        shell.Settle();
        reader.HoldsTheRowsShown("a project was deleted", hides: "zebra");
    });

    [Fact]
    public void Avalonia_still_leaves_a_lists_rows_unsaid_to_linuxs_readers() =>
        Assert.True(
            typeof(ListBox).Assembly.GetName().Version < new Version(12, 2, 2),
            "Avalonia 12.2.2 follows a list's rows itself (issue 22583): remove ListRowChanges, its Install in App and these tests.");

    private static RenderedShell Open(Action<Vault> seed)
    {
        ListRowChanges.Install();
        return new RenderedShell("keypaste-list-changes-", seed);
    }

    private static void Write(RenderedShell shell, Action<Vault> change) =>
        shell.Session.Write(
            vault =>
            {
                change(vault);
                return true;
            },
            changed => changed);

    /// <summary>Keeps the rows under a list's panel and looks for them again only when the list itself says its children changed.</summary>
    private sealed class Reader
    {
        private readonly ListBox _list;
        private readonly AutomationPeer _peer;
        private IReadOnlyList<AutomationPeer> _rows;

        internal Reader(ListBox list)
        {
            _list = list;
            _peer = ControlAutomationPeer.CreatePeerForElement(list);
            _rows = RowsUnder(_peer);
            _peer.ChildrenChanged += (_, _) => _rows = RowsUnder(_peer);
            HoldsTheRowsShown("it first read them");
        }

        internal void HoldsTheRowsShown(string after, string? shows = null, string? hides = null)
        {
            var shown = _list.GetRealizedContainers().OrderBy(_list.IndexFromContainer).Select(row => ControlAutomationPeer.CreatePeerForElement(row).GetName()).ToList();
            var held = _rows.Select(row => row.GetName()).ToList();
            Assert.True(shows is null || shown.Exists(row => Is(row, shows)), $"after {after} the list doesn't show {shows}");
            Assert.False(hides is not null && shown.Exists(row => Is(row, hides)), $"after {after} the list still shows {hides}");
            Assert.True(shown.SequenceEqual(held), $"after {after} the reader holds {string.Join(", ", held)} where the list shows {string.Join(", ", shown)}");
        }

        // An item's row says its title first, a project's its name alone.
        private static bool Is(string row, string name) => row.Split(',')[0] == name;

        private static IReadOnlyList<AutomationPeer> RowsUnder(AutomationPeer peer) =>
            [.. peer.GetChildren().SelectMany(child => child.GetProvider<ISelectionItemProvider>() is null ? RowsUnder(child) : [child])];
    }
}
