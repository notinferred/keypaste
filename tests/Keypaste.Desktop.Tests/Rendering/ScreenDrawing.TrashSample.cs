using Avalonia.Controls;
using Avalonia.Headless;
using Keypaste.Core;
using Keypaste.Core.Tests;
using Keypaste.Desktop.Navigation;
using Keypaste.Desktop.Presentation;
using Keypaste.Desktop.Resources;
using Keypaste.Desktop.Session;
using Keypaste.Desktop.Tests.Clipboard;
using Keypaste.Desktop.ViewModels.Items;
using Keypaste.Desktop.ViewModels.Shell;
using Keypaste.Desktop.Views.Shell;
using Xunit;

namespace Keypaste.Desktop.Tests.Rendering;

/// <content>Trash with an item open: its rows deleted as long ago as drawn, the open one by the person, from the project its details name.</content>
internal static partial class ScreenDrawing
{
    private static bool IsTrash(DrawnSample? sample) => sample is { List.Title: var title, Item: not null } && title == Strings.Trash;

    private static void DrawTrashSeeded(string id, DrawnSample sample, string output, int width, double scaling, Action<Window, string>? check)
    {
        var directory = Directory.CreateTempSubdirectory("keypaste-drawn-trash-").FullName;

        try
        {
            var path = Path.Combine(directory, (sample.Vault ?? "Personal") + ".kdbx");
            var rows = sample.List!.Rows!;
            // The sidebar's places are the vault's as for any list; the drawn rows were its items until they were deleted.
            FillFromSample(path, sample with { Item = null });

            using (var vault = ClaimedVault.Open(path, _master, new ManualClock(_sampleNow)))
            {
                var project = sample.Table(Strings.WasIn)?.Split(" › ") is [_, var named] ? named : null;

                foreach (var row in rows)
                {
                    foreach (var entry in vault.ReadEntries().Where(entry => entry.Title == row.Name).ToList())
                    {
                        Assert.Equal(DeletionOutcome.Recycled, vault.RemoveEntry(new EntryName(entry.GroupPath, entry.Title) { Uuid = entry.Uuid }, out var replaced));
                        Assert.True(vault.PurgeRecycled(replaced));
                    }

                    var (item, fields, tags) = row.Selected ? OpenEntry(row.Name, KindOf(row.Icon), string.Empty, sample) : ListedEntry(row.Name, null, KindOf(row.Icon), 0);
                    vault.CreateEntry(item, fields, [.. tags, .. project is not null && (row.Selected || KindOf(row.Icon) == EntryKind.Project) ? new[] { Tag(project) } : []]);

                    if (row.Selected)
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

                vault.Save();
            }

            ForeignEdit.InFile(path, _master, database =>
            {
                foreach (var row in rows)
                {
                    var entry = database.RootGroup.GetEntries(true).Single(entry => entry.Strings.ReadSafe(KeePassLib.PwDefs.TitleField) == row.Name);
                    entry.CreationTime = _sampleCreated;
                    entry.LocationChanged = _sampleNow.UtcDateTime - Ago(row.Sub);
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

            var open = session.Read(vault => vault.ReadRecycled(), [])!.Single(recycled => recycled.Title == sample.Item!.Title);
            session.NotePersonDeleted(open.Id, new DateTimeOffset(DateTime.SpecifyKind(open.DeletedUtc, DateTimeKind.Utc)));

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
            trash.Selected = trash.Rows.Single(row => row.Id == open.Id);
            WindowInput.Drain();
            ShowSampleCounts(window, shell, sample);
            Save(window, output, id);
            check?.Invoke(window, id);
            window.Close();
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }
}
