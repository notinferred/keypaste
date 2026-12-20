using KeePassLib;
using Keypaste.Core;
using Keypaste.Core.Tests;
using Xunit;

namespace Keypaste.Desktop.Tests.ViewModels.Items;

/// <summary>
/// The icon another KeePass app stored for an item reaches its list row and its open pane, and an item without one shows its kind's.
/// </summary>
[Trait("Level", "Integration")]
public sealed class StoredIconRowsTests : IDisposable
{
    private const string _master = "correct horse battery staple";

    private static readonly EntryName _site = new(string.Empty, "northwind.dev");
    private static readonly EntryName _router = new(string.Empty, "Home router");

    private readonly string _directory = Directory.CreateTempSubdirectory("keypaste-stored-icon-rows-").FullName;
    private readonly string _vaultPath;
    private readonly byte[] _picture = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 7, 7, 7];

    public StoredIconRowsTests()
    {
        _vaultPath = Path.Combine(_directory, "vault.kdbx");

        using (var vault = ClaimedVault.Create(_vaultPath, _master))
        {
            vault.AddEntry(new VaultEntry { Title = _site.Title, Username = "sam", Password = "pw", Url = "https://northwind.dev", Kind = ItemKind.Login });
            vault.AddEntry(new VaultEntry { Title = _router.Title, Username = "admin", Password = "pw", Kind = ItemKind.Login });
            vault.Save();
        }

        ForeignEdit.InFile(_vaultPath, _master, database =>
        {
            PwCustomIcon icon = new(new PwUuid(true), _picture);
            database.CustomIcons.Add(icon);
            database.RootGroup.GetEntries(true).Single(entry => entry.Strings.ReadSafe(PwDefs.TitleField) == _site.Title).CustomIconUuid = icon.Uuid;
        });
    }

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    [Fact]
    public void The_row_and_the_pane_carry_the_icon_the_vault_stores_and_none_for_an_item_without_one()
    {
        using var context = new UnlockedScreens(_vaultPath, _master);

        Assert.Equal(_picture, context.Entries.Rows.Single(row => row.Title == _site.Title).StoredIcon?.Data.ToArray());
        Assert.Null(context.Entries.Rows.Single(row => row.Title == _router.Title).StoredIcon);
        Assert.Equal(_picture, context.Open(_site).StoredIcon?.Data.ToArray());
        Assert.Null(context.Open(_router).StoredIcon);
    }
}
