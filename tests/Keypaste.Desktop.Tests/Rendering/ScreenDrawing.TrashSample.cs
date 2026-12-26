using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using Keypaste.Core;
using Keypaste.Core.Tests;
using Keypaste.Desktop.Navigation;
using Keypaste.Desktop.Platform;
using Keypaste.Desktop.Presentation;
using Keypaste.Desktop.Resources;
using Keypaste.Desktop.Session;
using Keypaste.Desktop.Tests.Clipboard;
using Keypaste.Desktop.ViewModels.Items;
using Keypaste.Desktop.ViewModels.Shell;
using Keypaste.Desktop.Views.Shell;
using Xunit;

namespace Keypaste.Desktop.Tests.Rendering;

/// <content>
/// Trash with an item open, or several chosen and the question that deletes them: its rows deleted as long ago as drawn, the open one by the
/// person, from the project its details name.
/// </content>
internal static partial class ScreenDrawing
{
    private static bool IsTrash(DrawnSample? sample) => sample is { List.Title: var title } && title == Strings.Trash;

    private static void DrawTrashSeeded(string id, DrawnSample sample, string output, int width, double scaling, Action<Window, string>? check)
    {
        var directory = Directory.CreateTempSubdirectory("keypaste-drawn-trash-").FullName;

        try
        {
            var path = Path.Combine(directory, (sample.Vault ?? "Personal") + ".kdbx");
            var rows = sample.List!.Rows!;
            // The sidebar's places are the vault's as for any list; the drawn rows are written and deleted below.
            FillFromSample(path, directory, sample with { Item = null, List = sample.List with { Rows = [] } });

            using (var vault = ClaimedVault.Open(path, _master, new ManualClock(_sampleNow)))
            {
                var project = sample.Table(Strings.WasIn)?.Split(" › ") is [_, var named] ? named : sample.Sidebar?.FirstOrDefault(place => place.Section == "Projects")?.Place;

                foreach (var row in rows)
                {
                    var title = Title(row);
                    var (item, fields, tags) = IsOpen(row) ? OpenEntry(title, KindOf(row.Icon), string.Empty, sample) : ListedEntry(title, SecondLine(row), KindOf(row.Icon), 0);
                    vault.CreateEntry(item, fields, [.. tags, .. project is not null && (IsOpen(row) || KindOf(row.Icon) == EntryKind.Project) ? new[] { Tag(project) } : []]);

                    if (IsOpen(row))
                    {
                        HideDrawnNotes(vault, new EntryName(item.GroupPath, item.Title), sample);
                    }

                    Assert.Equal(DeletionOutcome.Recycled, vault.RemoveEntry(new EntryName(item.GroupPath, item.Title), out _));
                }

                // The project keeps items of its own, since a deleted one no longer puts it in the sidebar.
                if (project is not null)
                {
                    vault.CreateEntry(new VaultEntry { Title = ".env" }, [new FieldWrite("PORT", "8080", Protect: false, Type: FieldType.Text)], [Tag(project)]);
                }

                StarOne(vault, sample);
                vault.Save();
            }

            ForeignEdit.InFile(path, _master, database =>
            {
                foreach (var (row, order) in rows.Select((row, order) => (row, order)))
                {
                    var entry = database.RootGroup.GetEntries(true).Single(entry => entry.Strings.ReadSafe(KeePassLib.PwDefs.TitleField) == Title(row)
                        && (SecondLine(row) is not { } username || entry.Strings.ReadSafe(KeePassLib.PwDefs.UserNameField) == username));
                    entry.CreationTime = _sampleCreated;
                    // Trash lists the last deleted first, and rows of one age keep the drawn order.
                    entry.LocationChanged = _sampleNow.UtcDateTime - Ago(SecondLine(row) is null ? row.Sub : sample.Table(row.Name) ?? row.Sub) - TimeSpan.FromSeconds(order);
                }
            });

            var clock = new ManualClock(_sampleNow);
#pragma warning disable CA2000 // The authority owns the session it serves and disposes it.
            using var authority = new AppAuthority(new AppVaultSession(CheapKeyDerivation.Policy, clock, home: directory), null, () => new HoldsEveryAsk());
#pragma warning restore CA2000
            var session = authority.Session;

            using (var master = TempVault.Secret(_master))
            {
                Assert.Equal(UnlockOutcome.Opened, session.TryUnlock(path, master.Value));
            }

            var open = sample.Item is { } drawn ? session.Read(vault => vault.ReadRecycled(), [])!.Single(recycled => recycled.Title == drawn.Title) : null;

            if (open is not null)
            {
                session.NotePersonDeleted(open.Id, new DateTimeOffset(DateTime.SpecifyKind(open.DeletedUtc, DateTimeKind.Utc)));
            }

            using var shell = new ShellViewModel(session, directory, authority, clipboard: new FakeClipboard(), clock: clock);
            var window = new MainWindow { Width = width == _width ? sample.Window?.Width ?? width : width, Height = sample.Window?.Height ?? _height };
            window.FindControl<ContentControl>("Root")!.Content = new ShellView { DataContext = shell };
            window.Show();

            if (scaling != 1)
            {
                window.SetRenderScaling(scaling);
            }

            shell.Current = Destinations.Of(DestinationKind.Trash);
            var trash = Assert.IsType<TrashViewModel>(shell.Content);

            if (open is not null)
            {
                trash.Selected = trash.Rows.Single(row => row.Id == open.Id);
            }

            WindowInput.Drain();

            if (sample.Strip is { } sentence)
            {
                SetDrawnState(shell.AccessStrip, nameof(AccessStripViewModel.Sentence), sentence);
                SetDrawnState(shell.AccessStrip, nameof(AccessStripViewModel.OffersEnd), true);
                SetDrawnState(shell.AccessStrip, nameof(AccessStripViewModel.IsShown), true);
            }

            ShowSampleCounts(window, shell, sample);

            if (open is null)
            {
                AskToDelete(window, trash, rows.Count(row => row.Selected));
            }

            Save(window, output, id);
            check?.Invoke(window, id);
            window.Close();
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }

        bool IsOpen(DrawnRow row) => row.Selected && sample.Item is not null;
    }

    // The username under a row whose title another row has too, "github.com" over "sam@northwind.dev", or null.
    private static string? SecondLine(DrawnRow row) => Title(row) == row.Name ? null : row.Sub;

    /// <summary>Chooses the first rows, by a click and a Shift-click, and presses the Delete forever that acts on them all.</summary>
    private static void AskToDelete(MainWindow window, TrashViewModel trash, int chosen)
    {
        var list = window.GetVisualDescendants().OfType<ListBox>().Single(list => list.Name == "TrashRows");
        // Where the window has room for the list alone, the first click opens its item over it, so the rows are chosen before it is narrowed.
        var drawn = window.Width;
        window.Width = Math.Max(drawn, _width * InterfaceZoom.Factor);
        WindowInput.Drain();
        Click(trash.Rows[0], RawInputModifiers.None);
        Click(trash.Rows[chosen - 1], RawInputModifiers.Shift);
        Assert.Equal(chosen, trash.SelectedRows.Count);
        window.Width = drawn;
        WindowInput.Drain();
        var delete = window.GetVisualDescendants().OfType<Button>().Single(button => button.Name == "PurgeSeveral");
        WindowInput.Reveal(window, delete);
        WindowInput.Tap(window, delete);
        WindowInput.Drain();

        void Click(TrashRow row, RawInputModifiers modifiers)
        {
            var container = list.ContainerFromItem(row)!;
            var at = container.TranslatePoint(new Point(container.Bounds.Width / 2, container.Bounds.Height / 2), window)!.Value;
            window.MouseDown(at, MouseButton.Left, modifiers);
            window.MouseUp(at, MouseButton.Left, modifiers);
            WindowInput.Drain();
        }
    }
}
