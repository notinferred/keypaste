using KeePassLib;
using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>
/// The icon a vault stores for an item, as another KeePass app writes it: read as the file holds it, shared by the items that show it,
/// and none for an item whose icon the file lacks or one in keypaste's own groups.
/// </summary>
[Trait("Level", "Integration")]
public sealed class VaultStoredIconTests : IDisposable
{
    private const string _master = "correct horse battery staple";

    private readonly string _directory = Directory.CreateTempSubdirectory("keypaste-stored-icon-tests-").FullName;

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    [Fact]
    public void Each_item_with_a_stored_icon_reads_its_bytes_and_items_sharing_one_share_it()
    {
        var path = Path.Combine(_directory, "icons.kdbx");

        using (var vault = ClaimedVault.Create(path, _master))
        {
            foreach (var title in new[] { "northwind.dev", "fabrikam.com", "Home router", "missing icon" })
            {
                vault.AddEntry(new VaultEntry { Title = title, Password = "pw", Kind = ItemKind.Login });
            }

            vault.AddEntry(new VaultEntry { Title = "token", GroupPath = ReservedGroups.Tokens, Password = "pw" });
            vault.Save();
        }

        byte[] picture = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 1, 2, 3];
        var iconId = new PwUuid(true);
        ForeignEdit.InFile(path, _master, database =>
        {
            database.CustomIcons.Add(new PwCustomIcon(iconId, picture));

            foreach (var entry in database.RootGroup.GetEntries(true))
            {
                entry.CustomIconUuid = entry.Strings.ReadSafe(PwDefs.TitleField) switch
                {
                    "Home router" => PwUuid.Zero,
                    "missing icon" => new PwUuid(true),
                    _ => iconId,
                };
            }
        });

        using (var vault = ClaimedVault.Open(path, _master))
        {
            var uuids = vault.ReadEntries(includeReserved: true).ToDictionary(entry => entry.Title, entry => entry.Uuid!);
            var icons = vault.ReadStoredIcons();

            Assert.Equal(new[] { uuids["northwind.dev"], uuids["fabrikam.com"] }.Order(StringComparer.Ordinal), icons.Keys.Order(StringComparer.Ordinal));
            Assert.Same(icons[uuids["northwind.dev"]], icons[uuids["fabrikam.com"]]);
            Assert.Equal(iconId.ToHexString(), icons[uuids["northwind.dev"]].Id);
            Assert.Equal(picture, icons[uuids["northwind.dev"]].Data.ToArray());
        }
    }
}
