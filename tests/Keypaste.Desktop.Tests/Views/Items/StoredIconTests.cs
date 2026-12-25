using Avalonia.Controls;
using Avalonia.Threading;
using Avalonia.VisualTree;
using KeePassLib;
using Keypaste.Core;
using Keypaste.Core.Tests;
using Keypaste.Desktop.Controls;
using Keypaste.Desktop.Views.Items;
using Xunit;

namespace Keypaste.Desktop.Tests.Views.Items;

/// <summary>An item whose vault stores an icon for it, as KeePass and KeePassXC do, shows its kind's icon in the list and its header.</summary>
[Trait("Level", "UI")]
public sealed class StoredIconTests
{
    /// <summary>A picture that decodes, a plain green square, so that showing it would change what is drawn.</summary>
    internal static readonly byte[] Png = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAABAAAAAQCAIAAACQkWg2AAAAFklEQVR42mPQ6w4nCTGMahjVMHw1AABycBAQhz2mEAAAAABJRU5ErkJggg==");

    [Fact]
    public Task The_list_and_the_header_draw_the_kinds_icon_and_no_picture() => HeadlessSession.On(() =>
    {
        using var file = new TempVault();
        EntryName site = new(string.Empty, "northwind.dev");

        using (var vault = ClaimedVault.Open(file.Path_, TempVault.Password))
        {
            vault.AddEntry(new VaultEntry { Title = site.Title, Username = "sam", Password = "pw", Url = "https://northwind.dev", Kind = ItemKind.Login });
            vault.Save();
        }

        ForeignEdit.InFile(file.Path_, TempVault.Password, database =>
        {
            PwCustomIcon icon = new(new PwUuid(true), Png);
            database.CustomIcons.Add(icon);
            database.RootGroup.GetEntries(true).Single(entry => entry.Strings.ReadSafe(PwDefs.TitleField) == site.Title).CustomIconUuid = icon.Uuid;
        });

        using var context = new UnlockedScreens(file.Path_, TempVault.Password, home: file.Home);
        context.Open(site);
        var view = new EntriesView { DataContext = context.Entries };
        var window = new Window { Width = 1100, Height = 640, Content = view };
        window.Show();
        Dispatcher.UIThread.RunJobs();

        try
        {
            var listed = Assert.Single(view.GetVisualDescendants().OfType<IconTile>(), icon => icon.IsEffectivelyVisible && ReferenceEquals(icon.DataContext, context.Entries.Selected));
            var header = Assert.Single(view.GetVisualDescendants().OfType<IconTile>(), icon => icon.Name == "ItemTile");

            foreach (var shown in new[] { listed, header })
            {
                var kind = Assert.Single(shown.GetVisualDescendants().OfType<KpIcon>());
                Assert.True(kind.IsEffectivelyVisible);
                Assert.Equal("globe", kind.Icon);
                Assert.Empty(shown.GetVisualDescendants().OfType<Image>());
            }
        }
        finally
        {
            window.Close();
        }
    });
}
