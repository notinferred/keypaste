using System.Globalization;
using System.Text;
using KeePassLib;
using KeePassLib.Security;
using Keypaste.Core.Projects;
using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>
/// The original <c>.env</c> an earlier keypaste kept of each conversion is never shown and goes 7 days after it, and a conversion now keeps none.
/// </summary>
[Trait("Level", "Process")]
public sealed class ImportRecordsTests : IDisposable
{
    private const string _original = "API_KEY=kept-original-sentinel-77e2\n";

    private readonly string _directory = Directory.CreateTempSubdirectory("keypaste-imports-").FullName;
    private readonly ManualClock _clock = new();

    public ImportRecordsTests()
    {
        using var vault = ClaimedVault.Create(VaultPath, EnvStoreTests.MasterPassword, _clock);
        vault.Save();
    }

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    private string VaultPath => Path.Combine(_directory, "vault.kdbx");

    [Fact]
    public void A_record_inside_its_seven_days_is_kept_and_never_listed_or_found()
    {
        AddRecord(At(_clock.GetUtcNow() - TimeSpan.FromDays(6)));

        using (var vault = Open())
        {
            Assert.DoesNotContain(vault.ReadEntries(), entry => ReservedGroups.IsReserved(entry.GroupPath));
            vault.Save();
        }

        Assert.Equal(1, RecordsInFile());
    }

    [Theory]
    [InlineData(-7)]
    [InlineData(-30)]
    [InlineData(1)]
    [InlineData(null)]
    public void One_past_its_time_dated_ahead_or_unreadable_leaves_the_file_at_the_next_save(int? days)
    {
        AddRecord(days is { } offset ? At(_clock.GetUtcNow() + TimeSpan.FromDays(offset)) : "not json");

        using (var vault = Open())
        {
            vault.Save();
        }

        Assert.Equal(0, RecordsInFile());
    }

    [Fact]
    public void One_that_expires_while_the_vault_is_open_leaves_at_the_next_save()
    {
        AddRecord(At(_clock.GetUtcNow() - TimeSpan.FromDays(6)));

        using (var vault = Open())
        {
            _clock.Advance(TimeSpan.FromDays(1));
            vault.Save();
        }

        Assert.Equal(0, RecordsInFile());
    }

    [Fact]
    public void Converting_a_file_keeps_no_copy_of_it()
    {
        using var folder = new GitFolder();
        File.WriteAllText(folder.File_(".env"), _original);

        using (var vault = Open())
        {
            var result = FolderAdoption.Prepare(vault, folder.Path_, "acme", "dev", GitFolder.Runner).Apply(
                edit =>
                {
                    Assert.True(edit(vault));
                    vault.Save();
                    return null;
                },
                deleteDotEnv: true);

            Assert.True(result.Succeeded, result.Problem);
        }

        Assert.False(File.Exists(folder.File_(".env")));
        Assert.Equal(0, RecordsInFile());
    }

    private Vault Open() => ClaimedVault.Open(VaultPath, EnvStoreTests.MasterPassword, _clock);

    private static string At(DateTimeOffset at) => $$"""{"version":1,"at":"{{at.ToString("O", CultureInfo.InvariantCulture)}}","added":[]}""";

    /// <summary>Adds a record straight in the file, as keypaste 1.0.1 and 1.0.2 kept one.</summary>
    private void AddRecord(string json) => ForeignEdit.InFile(VaultPath, EnvStoreTests.MasterPassword, database =>
    {
        PwEntry kept = new(true, true);
        kept.Strings.Set(PwDefs.TitleField, new ProtectedString(false, "acme · dev"));
        kept.Strings.Set(PwDefs.PasswordField, new ProtectedString(true, Convert.ToBase64String(Encoding.UTF8.GetBytes(_original))));
        kept.CustomData.Set("keypaste.import", json);
        database.RootGroup.FindCreateGroup(".keypaste", true).FindCreateGroup("imports", true).AddEntry(kept, true);
    });

    private int RecordsInFile() => ForeignEdit.Read(VaultPath, EnvStoreTests.MasterPassword, database =>
        database.RootGroup.GetEntries(true).Count(entry => entry.CustomData.Get("keypaste.import") is not null));
}
