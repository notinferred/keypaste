using Keypaste.Core;
using Keypaste.Core.Home;
using Keypaste.Core.Recent;
using Keypaste.Core.Settings;
using Keypaste.Core.Tests;
using Keypaste.Desktop.Clipboard;
using Keypaste.Desktop.Session;
using Keypaste.Desktop.Tests.Clipboard;
using Keypaste.Desktop.ViewModels.Items;
using Keypaste.Desktop.ViewModels.Vaults;
using Xunit;

namespace Keypaste.Desktop.Tests.ViewModels.Vaults;

/// <summary>
/// Making a vault from the desktop.
/// </summary>
/// <remarks>
/// <para>
/// <see cref="UnlockViewModel"/> names no Avalonia type and the picker is behind
/// <see cref="IVaultFilePicker"/>, so the whole create journey is assertable with no application and
/// no window. The headless session is for the claims that are only true of a visual tree, here the
/// accessibility sweep in <c>MaskedInputAutomationTests</c>.
/// </para>
/// <para>
/// <b>Every refusal asserts a directory snapshot, not just <c>File.Exists</c>.</b> "Nothing was
/// written" has to cover a <c>recent.toml</c> that should not be there and a stranded temporary from
/// a half-run save, neither of which a single-path check would see.
/// </para>
/// </remarks>
[Trait("Level", "Integration")]
public sealed class UnlockCreateTests : IDisposable
{
    private readonly TempHome _home = new();
    private readonly AppVaultSession _session = new(CheapKeyDerivation.Policy, new ManualClock(AppClock.Start));
    private readonly FakeVaultFilePicker _picker = new();

    private int _unlockedCalls;

    [Fact]
    public async Task A_created_vault_opens_an_unlocked_empty_entry_list()
    {
        using var model = NewModel();
        _picker.NewPath = _home.FreeVaultPath;

        await model.StartCreateAsync();
        Assert.True(model.IsCreating);
        Assert.Equal(Path.GetFileName(_home.FreeVaultPath), model.NewVaultName);

        Type(model, TempHome.Password, TempHome.Password);
        await model.CreateAsync();

        Assert.Equal(1, _unlockedCalls);
        Assert.True(_session.IsUnlocked);
        Assert.False(model.IsCreating);
        Assert.True(File.Exists(_home.FreeVaultPath));

        // The screen a person actually lands on, built the way the shell builds it.
        using var countdown = new ClipboardCountdown(new FakeClipboard(), new ManualClock(AppClock.Start));
        using var entries = new EntriesViewModel(_session, countdown);

        Assert.Empty(entries.Rows);
    }

    [Fact]
    public async Task The_created_vault_reopens_with_the_password_that_was_typed()
    {
        using var model = NewModel();
        _picker.NewPath = _home.FreeVaultPath;

        await model.StartCreateAsync();
        Type(model, TempHome.Password, TempHome.Password);
        await model.CreateAsync();

        using var reopened = ClaimedVault.Open(_home.FreeVaultPath, TempHome.Password);
        Assert.Empty(reopened.ReadEntries());
    }

    [Fact]
    public async Task A_cancelled_picker_writes_nothing()
    {
        using var model = NewModel();
        var before = _home.Snapshot();
        var path = model.SavedIn;

        // Null is a cancelled picker.
        _picker.NewPath = null;

        await model.StartCreateAsync();

        // The picker was reached, or the checks below pass for code that writes before any dialog.
        Assert.Equal(1, _picker.NewCalls);

        // With no vault opened here the screen is already the create form, at the place it chose, which a cancelled picker leaves.
        Assert.Equal(path, model.SavedIn);
        Assert.Equal(string.Empty, model.Message);
        Assert.False(_session.IsUnlocked);
        Assert.Equal(before, _home.Snapshot());
        Assert.Empty(Remembered());
    }

    /// <summary>
    /// The paired positive control for <see cref="A_cancelled_picker_writes_nothing"/>.
    /// </summary>
    /// <remarks>
    /// If <see cref="TempHome.Snapshot"/> ever stopped seeing the tree, the cancel test would pass
    /// for the wrong reason forever. This one fails first.
    /// </remarks>
    [Fact]
    public async Task A_completed_create_does_change_the_directory()
    {
        using var model = NewModel();
        var before = _home.Snapshot();
        _picker.NewPath = _home.FreeVaultPath;

        await model.StartCreateAsync();
        Type(model, TempHome.Password, TempHome.Password);
        await model.CreateAsync();

        Assert.NotEqual(before, _home.Snapshot());
        Assert.Equal(3, _home.Snapshot().Count - before.Count);
    }

    [Fact]
    public async Task An_occupied_path_is_refused_and_the_file_there_is_untouched()
    {
        using (var existing = ClaimedVault.Create(_home.FreeVaultPath, "the other password"))
        {
            existing.AddEntry(new VaultEntry { Title = "keep me", Password = "secret" });
            existing.Save();
        }

        using var model = NewModel();
        var before = _home.Snapshot();
        _picker.NewPath = _home.FreeVaultPath;

        await model.StartCreateAsync();

        Assert.DoesNotContain(Path.GetFileName(_home.FreeVaultPath), model.SavedIn, StringComparison.Ordinal);
        Assert.Contains("already a file", model.Message, StringComparison.Ordinal);
        Assert.False(_session.IsUnlocked);
        Assert.Equal(before, _home.Snapshot());
        Assert.Empty(Remembered());

        using var untouched = ClaimedVault.Open(_home.FreeVaultPath, "the other password");
        Assert.Single(untouched.ReadEntries());
    }

    [Fact]
    public async Task A_mismatched_confirmation_is_refused_before_any_write()
    {
        using var model = NewModel();
        var before = _home.Snapshot();
        _picker.NewPath = _home.FreeVaultPath;

        await model.StartCreateAsync();
        Type(model, TempHome.Password, "something else");
        await model.CreateAsync();

        Assert.Equal(0, _unlockedCalls);
        Assert.False(_session.IsUnlocked);
        Assert.False(File.Exists(_home.FreeVaultPath));
        Assert.Equal("The passwords don’t match.", model.Message);
        Assert.True(model.IsConfirmRefused);
        Assert.Equal(before, _home.Snapshot());
        Assert.Empty(Remembered());
    }

    /// <summary>
    /// An empty password is refused by the rule, not merely by a disabled button.
    /// </summary>
    /// <remarks>
    /// <see cref="UnlockViewModel.CreateAsync"/> is driven directly here. Going through the command
    /// would prove only that <c>CanExecute</c> is false and would never reach the rule — so the
    /// button is asserted separately, below.
    /// </remarks>
    [Fact]
    public async Task An_empty_password_is_refused_before_any_write()
    {
        using var model = NewModel();
        var before = _home.Snapshot();
        _picker.NewPath = _home.FreeVaultPath;

        await model.StartCreateAsync();
        await model.CreateAsync();

        Assert.Equal(0, _unlockedCalls);
        Assert.False(_session.IsUnlocked);
        Assert.False(File.Exists(_home.FreeVaultPath));
        Assert.Contains("needs a master password", model.Message, StringComparison.Ordinal);
        Assert.Equal(before, _home.Snapshot());
        Assert.Empty(Remembered());
    }

    [Fact]
    public async Task The_create_button_is_disabled_until_both_passwords_are_typed()
    {
        using var model = NewModel();
        _picker.NewPath = _home.FreeVaultPath;

        Assert.False(model.CreateCommand.CanExecute(null));

        await model.StartCreateAsync();
        Assert.False(model.CreateCommand.CanExecute(null));

        model.TypeNew('a');
        Assert.False(model.CreateCommand.CanExecute(null));

        model.TypeConfirm('b');
        Assert.True(model.CreateCommand.CanExecute(null));

        model.BackspaceConfirm();
        Assert.False(model.CreateCommand.CanExecute(null));
    }

    [Fact]
    public async Task Recent_gains_the_vault_only_after_a_successful_create()
    {
        using var model = NewModel();
        _picker.NewPath = _home.FreeVaultPath;

        await model.StartCreateAsync();
        Type(model, TempHome.Password, "not the same");
        await model.CreateAsync();
        Assert.Empty(Remembered());

        Type(model, TempHome.Password, TempHome.Password);
        await model.CreateAsync();

        var remembered = Remembered();
        Assert.Single(remembered);
        Assert.Equal(_home.FreeVaultPath, remembered[0].Path, ignoreCase: true);
    }

    [Fact]
    public async Task Both_password_fields_are_kept_after_a_mismatch_and_emptied_after_a_create()
    {
        using var model = NewModel();
        _picker.NewPath = _home.FreeVaultPath;

        await model.StartCreateAsync();
        Type(model, TempHome.Password, "not the same");
        await model.CreateAsync();

        // Refused before any work, so the person fixes one field rather than typing the pair again.
        Assert.Equal(TempHome.Password.Length, model.NewMaskedLength);
        Assert.Equal("not the same".Length, model.ConfirmMaskedLength);

        Type(model, TempHome.Password, TempHome.Password);
        await model.CreateAsync();

        Assert.Equal(0, model.NewMaskedLength);
        Assert.Equal(0, model.ConfirmMaskedLength);
    }

    [Fact]
    public async Task Cancelling_the_form_forgets_both_passwords_and_leaves_the_open_controls()
    {
        using var model = NewModel();
        _picker.NewPath = _home.FreeVaultPath;

        await model.StartCreateAsync();
        Type(model, TempHome.Password, TempHome.Password);

        await model.CancelCreateAsync();

        Assert.False(model.IsCreating);
        Assert.True(model.IsOpening);
        Assert.Equal(0, model.NewMaskedLength);
        Assert.Equal(0, model.ConfirmMaskedLength);
        Assert.False(File.Exists(_home.FreeVaultPath));
        Assert.Empty(Remembered());
    }

    [Fact]
    public async Task The_first_vault_created_is_chosen_for_agents_and_the_CLI_and_says_so_once()
    {
        using (var first = NewModel())
        {
            _picker.NewPath = _home.FreeVaultPath;
            await first.StartCreateAsync();
            Type(first, TempHome.Password, TempHome.Password);
            await first.CreateAsync();

            Assert.Equal(UnlockViewModel.ChosenNotice, first.News);
            Assert.Null(first.Notice);
        }

        Assert.Equal(_home.FreeVaultPath, ChosenVault.Read(_home.Path));
        _session.Lock(VaultLockReason.Manual);

        var another = Path.Combine(_home.Path, "another.kdbx");
        using var model = NewModel();
        _picker.NewPath = another;
        await model.StartCreateAsync();
        Type(model, TempHome.Password, TempHome.Password);
        await model.CreateAsync();

        Assert.True(File.Exists(another));
        Assert.Null(model.News);
        Assert.Null(model.Notice);
        Assert.Equal(_home.FreeVaultPath, ChosenVault.Read(_home.Path));
    }

    // A key file is made in Settings › This vault, never by the create form; the words said of one keypaste made are shared.
    [Fact]
    public void A_keyfile_made_beside_the_vault_says_so_and_one_made_elsewhere_only_says_to_keep_a_copy()
    {
        var vault = Path.Combine(_home.Path, "new.kdbx");
        using var elsewhere = new TempHome();

        var beside = UnlockViewModel.CreatedKeyfileNote(Path.Combine(_home.Path, "new.keyx"), vault);
        var away = UnlockViewModel.CreatedKeyfileNote(Path.Combine(elsewhere.Path, "new.keyx"), vault);

        Assert.Contains("Keep a copy somewhere other than this computer", beside, StringComparison.Ordinal);
        Assert.Contains("vault's folder", beside, StringComparison.Ordinal);
        Assert.Contains("Keep a copy", away, StringComparison.Ordinal);
        Assert.DoesNotContain("vault's folder", away, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_created_vault_needs_its_password_alone()
    {
        using var model = NewModel();
        _picker.NewPath = _home.FreeVaultPath;

        await model.StartCreateAsync();
        Type(model, TempHome.Password, TempHome.Password);
        await model.CreateAsync();

        Assert.Equal(1, _unlockedCalls);
        Assert.Null(Remembered().Single().KeyfilePath);
        Assert.Null(Remembered().Single().HardwareKeySlot);
        using var reopened = ClaimedVault.Open(_home.FreeVaultPath, TempHome.Password);
        Assert.Empty(reopened.ReadEntries());
    }

    [Fact]
    public async Task A_cancelled_browse_selects_nothing()
    {
        using var model = NewModel();
        _picker.ExistingPath = null;

        await model.BrowseAsync();

        Assert.Equal(1, _picker.ExistingCalls);
        Assert.Null(model.SelectedPath);
        Assert.Equal(string.Empty, model.Message);
    }

    public void Dispose()
    {
        _session.Dispose();
        _home.Dispose();
    }

    private UnlockViewModel NewModel() =>
        new(_session, _home.Path, _picker, () => _unlockedCalls++);

    private IReadOnlyList<RecentVault> Remembered() =>
        RecentVaults.Load(KeypasteHome.RecentPath(_home.Path));

    private static void Type(UnlockViewModel model, string password, string confirmation)
    {
        model.ClearNew();
        model.ClearConfirm();

        foreach (var c in password)
        {
            model.TypeNew(c);
        }

        foreach (var c in confirmation)
        {
            model.TypeConfirm(c);
        }
    }
}
