using System.Security.Cryptography;
using System.Text;
using Keypaste.Core;
using Keypaste.Core.Import;
using Keypaste.Core.Internal;
using Keypaste.Core.Tests;
using Keypaste.Desktop.Session;
using Keypaste.Desktop.ViewModels.Sheets;
using Xunit;

namespace Keypaste.Desktop.Tests.ViewModels.Sheets;

/// <summary>The KDBX import dialog, driven through its view model against real files.</summary>
[Trait("Level", "Integration")]
public sealed class KdbxImportViewModelTests : IDisposable
{
    private const string _sourcePassword = "import-source";

    private readonly TempVault _vault = new();
    private readonly AppVaultSession _session;
    private readonly string _source;
    private readonly string _keyfile;
    private readonly List<string> _announced = [];
    private readonly List<(string Path, string? Keyfile)> _opened = [];

    public KdbxImportViewModelTests()
    {
        _keyfile = Path.Combine(_vault.Home, "foreign.keyx");
        File.WriteAllBytes(_keyfile, RandomNumberGenerator.GetBytes(64));
        _source = Path.Combine(_vault.Home, "foreign.kdbx");
        KeePassInterop.WriteForeignUnchecked(_source, Encoding.UTF8.GetBytes(_sourcePassword), _keyfile, "Argon2id", "ChaCha20");

        _session = new AppVaultSession(CheapKeyDerivation.Policy, new ManualClock(AppClock.Start), home: _vault.Home);
        using var master = TempVault.Secret(TempVault.Password);
        Assert.Equal(UnlockOutcome.Opened, _session.TryUnlock(_vault.Path_, master.Value));
    }

    public void Dispose()
    {
        _session.Dispose();
        _vault.Dispose();
    }

    [Fact]
    public async Task CardText_AfterUnlock()
    {
        using var import = NewImport();
        Assert.Equal("foreign.kdbx · KeePass database 4.0 · Argon2id · Locked", import.CardText);
        Assert.Equal(_keyfile, import.KeyfilePath);

        await Unlock(import);

        Assert.True(import.IsDecrypted);
        Assert.Equal("key file + password", import.KeyFactors);
        Assert.Equal("foreign.kdbx · KeePass database 4.0 · Argon2id · 3 items · key file + password · Decrypted", import.CardText);
        Assert.Equal(0, import.PasswordLength);
    }

    [Fact]
    public async Task ConfirmText_CountsEntries()
    {
        using var import = NewImport();
        await Unlock(import);

        Assert.Equal("Import 3 items", import.ConfirmText);
        Assert.Equal("No folder", import.Rows.Single(row => row.Row.IsRootEntries).SourceGroup);

        import.Rows.Single(row => row.SourceGroup == "Banking").Include = false;
        Assert.Equal("Import 1 item", import.ConfirmText);

        import.KeepEditingInPlace = true;
        Assert.Equal("Open foreign.kdbx", import.ConfirmText);
    }

    [Fact]
    public async Task ABlockedRow_DisablesConfirm()
    {
        using var import = NewImport();
        await Unlock(import);
        Assert.True(import.CanConfirm);

        var banking = import.Rows.Single(row => row.SourceGroup == "Banking");
        banking.Destination = ".keypaste/tokens";

        Assert.False(import.CanConfirm);
        Assert.False(import.ConfirmCommand.CanExecute(null));
        Assert.True(banking.Blocks);
        Assert.Contains("keypaste's own group", banking.Problem, StringComparison.Ordinal);

        banking.Include = false;
        Assert.True(import.CanConfirm);
    }

    [Fact]
    public async Task Import_SavesThroughTheSession()
    {
        using var import = NewImport();
        await Unlock(import);

        import.ConfirmCommand.Press();

        Assert.Equal(["Imported 3 items from foreign.kdbx"], _announced);
        Assert.False(import.IsDecrypted);
        Assert.Empty(_opened);

        _session.Lock(VaultLockReason.Manual);
        using var reopened = ClaimedVault.Open(_vault.Path_, TempVault.Password);
        Assert.Equal("v2", reopened.Find(new EntryName("foreign/Banking", "Checking"))!.Password);
        Assert.NotNull(reopened.Find(new EntryName("foreign/Banking/Cards", "Visa")));
        Assert.NotNull(reopened.Find(new EntryName(string.Empty, "example")));
    }

    [Fact]
    public async Task An_import_a_newer_keypastes_save_refuses_says_to_update_and_import_again()
    {
        _session.MergeThrough(_session.CurrentUnlock!.Value.Lifetime, (open, _) => open.MergeAnotherSave());
        using var import = NewImport();
        await Unlock(import);
        ForeignEdit.InFile(_vault.Path_, TempVault.Password, database => database.RootGroup.CustomData.Set("keypaste.format", "2"));

        import.ConfirmCommand.Press();

        Assert.EndsWith(" Update keypaste. Nothing was imported. Do that, then import again.", import.Message, StringComparison.Ordinal);
    }

    /// <summary>
    /// While the import's write waits its turn, Cancel is refused, and a close lets the file go only once the write has
    /// read it, so the import lands whole and is still announced (D.6).
    /// </summary>
    [Fact]
    public async Task A_close_while_the_import_waits_its_turn_keeps_the_file_until_the_import_lands()
    {
        using var import = NewImport();
        await Unlock(import);
        var source = import.Source!;
        using var held = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        var holding = _session.WriteAsync(
            _ =>
            {
                held.Set();
                release.Wait(TestContext.Current.CancellationToken);
                return false;
            },
            changed => changed);
        Assert.True(held.Wait(TimeSpan.FromSeconds(20), TestContext.Current.CancellationToken), "the holding write never ran");

        var importing = import.ConfirmCommand.ExecuteAsync(null);

        Assert.True(import.IsImporting);
        Assert.False(import.CancelCommand.CanExecute(null), "Cancel could close the dialog while its import was queued");
        import.Dispose();
        _ = source.Interop;
        release.Set();
        await holding;
        await importing;

        Assert.Equal(["Imported 3 items from foreign.kdbx"], _announced);
        AssertDisposed(source);
        _session.Lock(VaultLockReason.Manual);
        using var reopened = ClaimedVault.Open(_vault.Path_, TempVault.Password);
        Assert.Equal("v2", reopened.Find(new EntryName("foreign/Banking", "Checking"))!.Password);
    }

    /// <summary>
    /// The commit saves for itself, so a save another program's write refuses takes every copy back out of the open vault:
    /// the vault is as it was, the dialog stays open saying nothing was imported, and a later save writes no copy.
    /// </summary>
    [Fact]
    public async Task ASaveThatFails_LeavesTheVaultAsItWas_AndKeepsTheDialogOpen()
    {
        using var import = NewImport();
        await Unlock(import);
        var before = _session.Unlocked!.Search(string.Empty).Select(match => match.Name).ToList();

        using (var other = ClaimedVault.Open(_vault.Path_, TempVault.Password))
        {
            other.AddEntry(new VaultEntry { GroupPath = "elsewhere", Title = "x", Password = "x" });
            other.Save();
        }

        import.ConfirmCommand.Press();

        Assert.Equal(before, _session.Unlocked!.Search(string.Empty).Select(match => match.Name));
        Assert.DoesNotContain(_session.Unlocked!.ReadGroupPaths(includeReserved: true), group => group.StartsWith("foreign", StringComparison.Ordinal));
        Assert.Empty(_announced);
        Assert.True(import.IsDecrypted);
        Assert.True(import.CanConfirm);
        Assert.Contains("Reload to see it", import.Message, StringComparison.Ordinal);
        Assert.EndsWith("Nothing was imported.", import.Message, StringComparison.Ordinal);
        Assert.True(import.HasTrailingMessage);
    }

    [Fact]
    public void KeepEditingInPlace_OpensTheFile()
    {
        var before = File.ReadAllBytes(_vault.Path_);
        using var import = NewImport();

        import.KeepEditingInPlace = true;
        Assert.True(import.CanConfirm);
        import.ConfirmCommand.Press();

        Assert.Equal([(Path.GetFullPath(_source), (string?)_keyfile)], _opened);
        Assert.Empty(_announced);
        Assert.Equal(before, File.ReadAllBytes(_vault.Path_));
    }

    [Fact]
    public async Task Lock_DisposesTheSource()
    {
        using var import = NewImport();
        await Unlock(import);
        Assert.NotEmpty(import.Rows);
        var source = import.Source!;

        _session.Lock(VaultLockReason.Idle);

        Assert.False(import.IsDecrypted);
        Assert.Empty(import.Rows);
        Assert.False(import.CanConfirm);
        Assert.Equal(0, import.EntryCount);
        AssertDisposed(source);
    }

    [Fact]
    public async Task Cancel_DisposesTheSource()
    {
        using var import = NewImport();
        await Unlock(import);
        var source = import.Source!;

        import.CancelCommand.Press();

        Assert.False(import.IsDecrypted);
        AssertDisposed(source);
    }

    [Fact]
    public async Task Confirm_DisposesTheSource()
    {
        using var import = NewImport();
        await Unlock(import);
        var source = import.Source!;

        import.ConfirmCommand.Press();

        Assert.Single(_announced);
        AssertDisposed(source);
    }

    private static void AssertDisposed(ImportSource source) =>
        Assert.Throws<ObjectDisposedException>(() => source.Interop);

    [Fact]
    public async Task A_wrong_password_is_an_error_under_the_field()
    {
        using var import = NewImport();
        import.TypePassword('x');

        await import.UnlockAsync();

        Assert.Equal("That password and key file do not open foreign.kdbx. Type it again, or choose another key file.", import.Message);
        Assert.True(import.NeedsUnlock);
        Assert.False(import.HasTrailingMessage);
    }

    [Fact]
    public async Task An_unreadable_file_is_named_and_offers_only_another_file()
    {
        var notes = Path.Combine(_vault.Home, "notes.kdbx");
        await File.WriteAllTextAsync(notes, "not a vault", TestContext.Current.CancellationToken);
        var asked = 0;

        using var import = new KdbxImportViewModel(
            _session, notes, (_, _, _) => { }, _announced.Add, chooseAnother: () => { asked++; return Task.CompletedTask; });

        Assert.True(import.IsUnreadable);
        Assert.Equal("notes.kdbx", import.FileName);
        Assert.Equal("This file is not a KeePass database.", import.Message);
        Assert.False(import.ShowsConfirm);
        Assert.False(import.NeedsUnlock);
        Assert.True(import.CanChooseAnother);

        await import.ChooseAnotherCommand.PressAsync();
        Assert.Equal(1, asked);
    }

    [Fact]
    public async Task A_blocked_row_says_how_to_unblock_it()
    {
        using var import = NewImport();
        await Unlock(import);
        var row = import.Rows.First(row => row.SourceGroup == "Banking");

        row.Destination = ".keypaste/tokens";

        Assert.True(row.Blocks);
        Assert.EndsWith("Type another destination or untick Banking.", row.Problem, StringComparison.Ordinal);
    }

    private KdbxImportViewModel NewImport() =>
        new(_session, _source, (path, keyfile, _) => _opened.Add((path, keyfile)), _announced.Add);

    [Fact]
    public void A_readable_file_asks_first_whether_to_copy_it_in_or_open_it_as_its_own_vault()
    {
        using var copy = NewImport();

        Assert.True(copy.ShowsChoice);
        Assert.False(copy.ShowsUnlockForm);
        Assert.False(copy.ShowsConfirm);

        copy.ChooseCopyCommand.Execute(null);
        Assert.False(copy.ShowsChoice);
        Assert.True(copy.ShowsUnlockForm);

        using var open = NewImport();
        open.ChooseOpenCommand.Execute(null);
        Assert.False(open.ShowsChoice);
        Assert.True(open.KeepEditingInPlace);
        Assert.True(open.ShowsConfirm);
    }

    private static async Task Unlock(KdbxImportViewModel import)
    {
        foreach (var c in _sourcePassword)
        {
            import.TypePassword(c);
        }

        await import.UnlockAsync();
        Assert.True(import.IsDecrypted, import.Message);
    }
}
