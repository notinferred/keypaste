using System.Text;
using Keypaste.Core.Projects;
using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>
/// Undoing "Import and convert to references" puts <c>.env</c> back byte for byte and removes the <c>.env.keypaste</c> and
/// <c>.gitignore</c> line the conversion added and, when asked, the variables it added; each only while it is as the
/// conversion left it, naming what changed since. The record that makes this possible keeps the original bytes only inside
/// the vault's encryption.
/// </summary>
[Trait("Level", "Process")]
public sealed class ImportUndoTests : IDisposable
{
    private const string _dbValue = "postgres://undo-db-sentinel-5c1d";
    private const string _apiValue = "undo-api-sentinel-77e2";

    // A byte-order mark, CRLF endings, a comment, a quoted value and a non-ASCII letter, none of which a rewrite from the parsed values would keep.
    private static readonly byte[] _original =
    [
        0xEF, 0xBB, 0xBF,
        .. Encoding.UTF8.GetBytes($"# local only\r\nDATABASE_URL=\"{_dbValue}\"\r\nAPI_KEY={_apiValue}\r\nGREETING=héllo\r\n"),
    ];

    private readonly GitFolder _folder = new();
    private readonly string _vaults = Directory.CreateTempSubdirectory("keypaste-undo-").FullName;
    private const string _home = "0123456789abcdef0123456789abcdef";

    private ManualClock _clock = new();
    private readonly Vault _vault;

    public ImportUndoTests()
    {
        _vault = ClaimedVault.Create(VaultPath, EnvStoreTests.MasterPassword, _clock);
        _folder.Init();
    }

    public void Dispose()
    {
        _vault.Dispose();
        _folder.Dispose();
        Directory.Delete(_vaults, recursive: true);
    }

    private string VaultPath => Path.Combine(_vaults, "vault.kdbx");

    private string DotEnv => _folder.File_(".env");

    private string References => _folder.File_(EnvReferenceFile.FileName);

    private string Ignore => _folder.File_(".gitignore");

    [Theory]
    [InlineData(null)]
    [InlineData("node_modules\n")]
    [InlineData("node_modules")]
    [InlineData("node_modules\r\n/dist\r\n")]
    public void Undo_restores_dotenv_byte_for_byte_and_removes_what_the_conversion_added(string? gitignore)
    {
        if (gitignore is not null)
        {
            File.WriteAllText(Ignore, gitignore);
        }

        // API_KEY was in the stage already, so the conversion replaced it rather than adding it, and undo never removes it.
        ProjectVariables.Set(_vault, "acme", "API_KEY", "older-key");
        _vault.Save();
        var mode = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead;
        Write(DotEnv, _original, mode);

        Convert();

        Assert.False(File.Exists(DotEnv));
        Assert.True(File.Exists(References));
        Assert.StartsWith("[acme id=", File.ReadAllText(References), StringComparison.Ordinal);
        Assert.Contains("/.env", File.ReadAllText(Ignore), StringComparison.Ordinal);

        using var undo = Prepare();
        Assert.Null(undo.Refusal);
        Assert.Equal(
            (ImportUndoAction.Undoes, ImportUndoAction.Undoes, ImportUndoAction.Undoes),
            (undo.DotEnv, undo.ReferenceFile, undo.GitIgnore));
        Assert.Equal(["DATABASE_URL", "GREETING"], undo.RemovableKeys);
        Assert.Empty(undo.ChangedKeys);

        var result = undo.Apply(Writer, removeVariables: true);

        Assert.True(result.Succeeded, result.Problem);
        Assert.Equal([ImportUndoStep.DotEnv, ImportUndoStep.ReferenceFile, ImportUndoStep.GitIgnore, ImportUndoStep.Vault], result.Done);
        Assert.Equal(_original, File.ReadAllBytes(DotEnv));
        Assert.False(File.Exists(References));

        if (gitignore is null)
        {
            Assert.False(File.Exists(Ignore), "the .gitignore the conversion created should be gone");
        }
        else
        {
            Assert.Equal(gitignore, File.ReadAllText(Ignore));
        }

        if (!OperatingSystem.IsWindows())
        {
            Assert.Equal(mode, File.GetUnixFileMode(DotEnv));
        }

        Assert.Null(_vault.ReadField(EnvStore.VariableItem("acme", "DATABASE_URL"), "DATABASE_URL"));
        Assert.Null(_vault.ReadField(EnvStore.VariableItem("acme", "GREETING"), "GREETING"));
        Assert.Equal(_apiValue, _vault.ReadField(ProjectVariables.Home("acme"), "API_KEY"));

        // The items the import made held nothing else, so undoing it moves them to Trash, where they can be restored.
        Assert.Null(_vault.Find(EnvStore.VariableItem("acme", "DATABASE_URL")));
        Assert.Equal(["DATABASE_URL", "GREETING"], _vault.ReadRecycled().Select(recycled => recycled.Title).Order(StringComparer.Ordinal));
        Assert.Null(ImportRecords.Latest(_vault, "acme", _clock.GetUtcNow(), _home));
        Assert.Empty(_vault.ReadImports());
        Assert.Equal(SavedRead.Current, _vault.ReadSaved(out _));
    }

    [Fact]
    public void Anything_changed_since_the_import_is_left_as_it_is_and_named()
    {
        File.WriteAllText(Ignore, "node_modules\n");
        Write(DotEnv, _original);
        Convert();

        var newer = Encoding.UTF8.GetBytes("DATABASE_URL=typed-after-the-import\n");
        Write(DotEnv, newer);
        File.AppendAllText(References, "EXTRA=kp://acme/dev/EXTRA\n");
        File.AppendAllText(Ignore, "/build\n");
        ProjectVariables.Set(_vault, "acme", "DATABASE_URL", "rotated-since");
        _vault.Save();
        var references = File.ReadAllBytes(References);
        var ignore = File.ReadAllBytes(Ignore);

        using var undo = Prepare();

        Assert.Equal(
            (ImportUndoAction.ChangedSince, ImportUndoAction.ChangedSince, ImportUndoAction.ChangedSince),
            (undo.DotEnv, undo.ReferenceFile, undo.GitIgnore));
        Assert.Equal(["DATABASE_URL"], undo.ChangedKeys);
        Assert.Equal(["API_KEY", "GREETING"], undo.RemovableKeys);

        var result = undo.Apply(Writer, removeVariables: true);

        Assert.True(result.Succeeded, result.Problem);
        Assert.Equal([ImportUndoStep.Vault], result.Done);
        Assert.Equal(newer, File.ReadAllBytes(DotEnv));
        Assert.Equal(references, File.ReadAllBytes(References));
        Assert.Equal(ignore, File.ReadAllBytes(Ignore));
        Assert.Equal("rotated-since", _vault.ReadField(EnvStore.VariableItem("acme", "DATABASE_URL"), "DATABASE_URL"));
        Assert.Null(_vault.ReadField(EnvStore.VariableItem("acme", "API_KEY"), "API_KEY"));
        Assert.Null(_vault.ReadField(EnvStore.VariableItem("acme", "GREETING"), "GREETING"));
    }

    [Fact]
    public void A_dotenv_already_back_as_it_was_is_left_and_variables_stay_unless_asked()
    {
        Write(DotEnv, _original);
        Convert();
        Write(DotEnv, _original);

        using var undo = Prepare();
        Assert.Equal(ImportUndoAction.NothingToUndo, undo.DotEnv);

        var result = undo.Apply(Writer, removeVariables: false);

        Assert.True(result.Succeeded, result.Problem);
        Assert.Equal(_original, File.ReadAllBytes(DotEnv));
        Assert.False(File.Exists(References));
        Assert.Equal(_dbValue, _vault.ReadField(EnvStore.VariableItem("acme", "DATABASE_URL"), "DATABASE_URL"));
        Assert.Equal(_apiValue, _vault.ReadField(EnvStore.VariableItem("acme", "API_KEY"), "API_KEY"));
        Assert.Empty(_vault.ReadImports());
    }

    /// <summary>A variable moved to another item, or held twice, is not the one the import wrote, so it is named and kept.</summary>
    [Fact]
    public void A_variable_held_by_a_second_item_since_is_not_removable()
    {
        Write(DotEnv, _original);
        Convert();
        var other = new EntryName("env/acme", "shared");
        _vault.AddEntry(new VaultEntry { GroupPath = other.GroupPath, Title = other.Title });
        Assert.True(_vault.AddTag(other, "env:acme"));
        Assert.True(_vault.SetFields(other, [new FieldWrite("API_KEY", _apiValue, Protect: true)]));
        _vault.Save();

        using var undo = Prepare();

        Assert.Contains("API_KEY", undo.ChangedKeys);
        Assert.DoesNotContain("API_KEY", undo.RemovableKeys);
    }

    [Fact]
    public void The_original_and_its_values_stay_inside_the_vaults_encryption_and_out_of_the_folder()
    {
        File.WriteAllText(Ignore, "node_modules\n");
        Write(DotEnv, _original);
        Convert();

        var vaultFile = File.ReadAllBytes(VaultPath);
        foreach (var sentinel in new[] { _dbValue, _apiValue, System.Convert.ToBase64String(_original) })
        {
            Assert.True(vaultFile.AsSpan().IndexOf(Encoding.UTF8.GetBytes(sentinel)) < 0, $"the vault file holds '{sentinel}' unencrypted");
        }

        var (_, json) = Assert.Single(_vault.ReadImports());
        Assert.DoesNotContain(_dbValue, json, StringComparison.Ordinal);
        Assert.DoesNotContain(_apiValue, json, StringComparison.Ordinal);
        Assert.DoesNotContain(_vault.ReadEntries(), entry => ReservedGroups.IsReserved(entry.GroupPath));

        AssertNoValueInFolder();
        using (var undo = Prepare())
        {
            Assert.True(undo.Apply(Writer, removeVariables: true).Succeeded);
        }

        // The restored .env is the one file that holds values again, as it did before the import.
        AssertNoValueInFolder(except: ".env");
        using var reopened = ClaimedVault.Open(VaultPath, EnvStoreTests.MasterPassword, _clock);
        Assert.Empty(reopened.ReadImports());
    }

    [Fact]
    public void Undo_is_offered_for_the_folders_latest_conversion_until_its_lifetime_ends()
    {
        Write(DotEnv, _original);
        Convert();
        var first = ImportRecords.Latest(_vault, "acme", _clock.GetUtcNow(), _home);
        Assert.NotNull(first);

        File.Delete(References);
        Write(DotEnv, Encoding.UTF8.GetBytes("PORT=8080\n"));
        _clock.Advance(TimeSpan.FromHours(1));
        Convert();

        var latest = ImportRecords.Latest(_vault, "acme", _clock.GetUtcNow(), _home);
        Assert.NotNull(latest);
        Assert.NotEqual(first.Id, latest.Id);
        Assert.Single(_vault.ReadImports());
        Assert.Equal(["PORT"], latest.Added.Select(variable => variable.Key));

        Assert.NotNull(ImportRecords.Latest(_vault, "acme", _clock.GetUtcNow() + ImportRecords.Lifetime - TimeSpan.FromMinutes(1), _home));
        Assert.Null(ImportRecords.Latest(_vault, "acme", _clock.GetUtcNow() + ImportRecords.Lifetime, _home));
        Assert.Null(ImportRecords.Latest(_vault, "other", _clock.GetUtcNow(), _home));
    }

    [Fact]
    public void Importing_and_keeping_the_file_keeps_no_record()
    {
        Write(DotEnv, _original);

        Assert.True(FolderAdoption.Prepare(_vault, _folder.Path_, "acme", "dev", GitFolder.Runner).ImportOnly(Writer).Succeeded);

        Assert.Empty(_vault.ReadImports());
    }

    [Fact]
    public void A_folder_not_on_this_computer_refuses_and_writes_nothing()
    {
        Write(DotEnv, _original);
        Convert();
        var record = ImportRecords.Latest(_vault, "acme", _clock.GetUtcNow(), _home)!;

        using var undo = ImportUndo.Prepare(_vault, record with { DotEnvPath = Path.Combine(_vaults, "gone", ".env") }, _home);

        Assert.Contains("on this computer", undo.Refusal, StringComparison.Ordinal);
        Assert.False(undo.Apply(Writer, removeVariables: true).Succeeded);
        Assert.Single(_vault.ReadImports());
        Assert.Equal(_dbValue, _vault.ReadField(EnvStore.VariableItem("acme", "DATABASE_URL"), "DATABASE_URL"));
    }

    [Fact]
    public void An_expired_record_is_deleted_at_the_next_save_without_another_conversion()
    {
        Write(DotEnv, _original);
        Convert();
        Assert.Single(_vault.ReadImports());

        _clock.Advance(ImportRecords.Lifetime);
        _vault.Save();

        Assert.Empty(_vault.ReadImports());
        using var reopened = ClaimedVault.Open(VaultPath, EnvStoreTests.MasterPassword, _clock);
        Assert.Empty(reopened.ReadImports());
    }

    [Theory]
    [InlineData(-8 * 24)]
    [InlineData(24)]
    public void An_expired_or_future_dated_record_is_gone_at_unlock_and_from_the_file_at_the_next_save(int hoursFromNow)
    {
        // The conversion and its own save judge by the same shifted clock, so the record reaches the file.
        var unlocking = _clock;
        _clock = new ManualClock(unlocking.GetUtcNow() + TimeSpan.FromHours(hoursFromNow));
        _vault.Clock = _clock;
        Write(DotEnv, _original);
        Convert();
        Assert.Single(_vault.ReadImports());
        _vault.Dispose();

        using (var reopened = ClaimedVault.Open(VaultPath, EnvStoreTests.MasterPassword, unlocking))
        {
            Assert.Empty(reopened.ReadImports());
            Assert.Null(ImportRecords.Latest(reopened, "acme", unlocking.GetUtcNow(), _home));
            Assert.Equal(SavedRead.Current, reopened.ReadSaved(out _));
            reopened.Save();
        }

        using var again = ClaimedVault.Open(VaultPath, EnvStoreTests.MasterPassword, unlocking);
        Assert.Empty(again.ReadImports());
    }

    [Fact]
    public void Another_computer_with_the_same_folder_path_is_offered_nothing_and_cannot_undo()
    {
        Write(DotEnv, _original);
        Convert();
        var record = ImportRecords.Latest(_vault, "acme", _clock.GetUtcNow(), _home)!;
        const string elsewhere = "fedcba9876543210fedcba9876543210";

        Assert.Null(ImportRecords.Latest(_vault, "acme", _clock.GetUtcNow(), elsewhere));
        Assert.Null(ImportRecords.Latest(_vault, "acme", _clock.GetUtcNow(), null));
        using var undo = ImportUndo.Prepare(_vault, record, elsewhere);
        Assert.Contains("another computer", undo.Refusal, StringComparison.Ordinal);
        Assert.False(undo.Apply(Writer, removeVariables: true).Succeeded);
        Assert.False(File.Exists(DotEnv));
        Assert.Single(_vault.ReadImports());
    }

    [Fact]
    public void A_crafted_record_naming_a_path_outside_its_folder_is_refused()
    {
        Write(DotEnv, _original);
        Convert();
        var record = ImportRecords.Latest(_vault, "acme", _clock.GetUtcNow(), _home)!;
        var sub = Directory.CreateDirectory(_folder.File_("sub")).FullName;

        using (var traversal = ImportUndo.Prepare(_vault, record with { DotEnvPath = sub + Path.DirectorySeparatorChar + ".." + Path.DirectorySeparatorChar + "x.env" }, _home))
        {
            Assert.Contains("not a file keypaste converts", traversal.Refusal, StringComparison.Ordinal);
        }

        using (var named = ImportUndo.Prepare(_vault, record with { DotEnvPath = Ignore }, _home))
        {
            Assert.Contains("not a file keypaste converts", named.Refusal, StringComparison.Ordinal);
        }

        Assert.SkipWhen(OperatingSystem.IsWindows(), "a symbolic link needs a privilege Windows grants few");
        var outside = Path.Combine(_vaults, "outside.txt");
        File.Move(References, outside);
        File.CreateSymbolicLink(References, outside);
        var kept = File.ReadAllBytes(outside);

        using var linked = ImportUndo.Prepare(_vault, record, _home);

        Assert.Contains("leads outside", linked.Refusal, StringComparison.Ordinal);
        Assert.False(linked.Apply(Writer, removeVariables: true).Succeeded);
        Assert.Equal(kept, File.ReadAllBytes(outside));
        Assert.False(File.Exists(DotEnv));
    }

    [Fact]
    [System.Runtime.Versioning.UnsupportedOSPlatform("windows")]
    public void The_gitignore_line_is_taken_out_in_place_keeping_its_mode_and_a_link_to_it()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Unix modes and symbolic links");
        File.WriteAllText(Ignore, "node_modules\n");
        Write(DotEnv, _original);
        Convert();

        // The person makes .gitignore a link to a file beside it, with its own mode, after the conversion.
        var target = _folder.File_("ignore.shared");
        File.Move(Ignore, target);
        File.SetUnixFileMode(target, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead);
        File.CreateSymbolicLink(Ignore, target);

        using var undo = Prepare();
        Assert.Equal(ImportUndoAction.Undoes, undo.GitIgnore);
        Assert.True(undo.Apply(Writer, removeVariables: false).Succeeded);

        Assert.NotNull(new FileInfo(Ignore).LinkTarget);
        Assert.Equal("node_modules\n", File.ReadAllText(target));
        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead, File.GetUnixFileMode(target));
    }

    private void Convert()
    {
        var adoption = FolderAdoption.Prepare(_vault, _folder.Path_, "acme", "dev", GitFolder.Runner);
        Assert.Null(adoption.Refusal);
        var result = adoption.Apply(Writer, deleteDotEnv: true, _home, _clock);
        Assert.True(result.Succeeded, result.Problem);
    }

    private ImportUndo Prepare()
    {
        var record = ImportRecords.Latest(_vault, "acme", _clock.GetUtcNow(), _home);
        Assert.NotNull(record);
        return ImportUndo.Prepare(_vault, record, _home);
    }

    private string? Writer(Func<Vault, bool> edit)
    {
        if (edit(_vault))
        {
            _vault.Save();
        }

        return null;
    }

    private static void Write(string path, byte[] bytes, UnixFileMode? mode = null)
    {
        File.WriteAllBytes(path, bytes);

        if (mode is { } bits && !OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(path, bits);
        }
    }

    private void AssertNoValueInFolder(string? except = null)
    {
        foreach (var file in Directory.EnumerateFiles(_folder.Path_, "*", SearchOption.AllDirectories)
            .Where(file => !file.Contains(Path.DirectorySeparatorChar + ".git" + Path.DirectorySeparatorChar, StringComparison.Ordinal))
            .Where(file => Path.GetFileName(file) != except))
        {
            var text = File.ReadAllText(file);
            Assert.False(text.Contains(_dbValue, StringComparison.Ordinal) || text.Contains(_apiValue, StringComparison.Ordinal), $"{file} holds a value");
        }
    }
}
