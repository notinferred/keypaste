using System.Security.Cryptography;
using System.Text;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Keypaste.Core;
using Keypaste.Core.Internal;
using Keypaste.Core.Tests;
using Keypaste.Desktop.Session;
using Keypaste.Desktop.Tests.Clipboard;
using Keypaste.Desktop.ViewModels.Settings;
using Keypaste.Desktop.ViewModels.Sheets;
using Keypaste.Desktop.ViewModels.Shell;
using Xunit;

namespace Keypaste.Desktop.Tests.ViewModels.Shell;

/// <summary>The sidebar's "Import .kdbx": the picker, the dialog over the shell, and every way it closes.</summary>
[Trait("Level", "UI")]
public sealed class ShellImportTests : IDisposable
{
    private const string _sourcePassword = "import-source";

    private readonly TempVault _vault = new();
    private readonly AppVaultSession _session;
    private readonly FakeVaultFilePicker _picker = new();
    private readonly FakeClipboard _clipboard = new();
    private readonly List<(string Path, string? Keyfile)> _opened = [];
    private readonly string _source;
    private readonly string _keyfile;

    public ShellImportTests()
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
    public void Items_offers_import()
    {
        using var shell = NewShell();

        Assert.True(shell.ImportCommand.CanExecute(null));
        Assert.False(shell.HasImport);
    }

    [Fact]
    public async Task A_cancelled_picker_opens_nothing()
    {
        using var shell = NewShell();

        await shell.ImportCommand.PressAsync();
        await shell.ImportSheet!.ChooseCommand.ExecuteAsync(null);

        Assert.Equal(1, _picker.ExistingCalls);
        Assert.False(shell.ImportSheet.ContinueCommand.CanExecute(null));
        Assert.Null(shell.Import);
    }

    /// <summary>DESIGN 204: the sheet comes first, warns that another app's export is plaintext, and Cancel opens nothing.</summary>
    [Fact]
    public async Task Import_opens_the_sheet_first_which_warns_for_an_export_and_cancels_clean()
    {
        using var shell = NewShell();

        await shell.ImportCommand.PressAsync();
        var sheet = Assert.IsType<ImportSheetViewModel>(shell.ImportSheet);

        Assert.True(shell.HasImport);
        Assert.Equal(0, _picker.ExistingCalls);
        Assert.Equal($"Items come into the {Path.GetFileNameWithoutExtension(_vault.Path_)} vault.", sheet.Sub);
        Assert.False(sheet.WarnsPlaintext);
        sheet.IsExport = true;
        Assert.True(sheet.WarnsPlaintext);

        sheet.CancelCommand.Execute(null);

        Assert.Null(shell.ImportSheet);
        Assert.False(shell.HasImport);
        Assert.Null(shell.Import);
    }

    [Fact]
    public async Task The_picked_file_opens_in_the_dialog_and_cancel_closes_it()
    {
        using var shell = NewShell();
        _picker.ExistingPath = _source;

        await PickAsync(shell);

        var import = Assert.IsType<KdbxImportViewModel>(shell.Import);
        Assert.True(shell.HasImport);
        Assert.Equal("foreign.kdbx", import.FileName);
        Assert.True(import.NeedsUnlock);
        Assert.False(shell.ImportCommand.CanExecute(null));

        import.CancelCommand.Press();

        Assert.Null(shell.Import);
        Assert.False(shell.HasImport);
        Assert.True(shell.ImportCommand.CanExecute(null));
    }

    [Fact]
    public async Task An_import_closes_the_dialog_saves_and_says_so()
    {
        using var shell = NewShell();
        shell.OpenImport(_source);
        var import = shell.Import!;
        await Unlock(import);

        Assert.False(import.ShowsRows);
        Assert.Equal("3 items", import.CardDetail);
        Assert.Equal("KeePass database 4.0 · Argon2id · key file + password", import.CardFormat);

        import.ConfirmCommand.Press();

        Assert.Null(shell.Import);
        Assert.Equal("Imported 3 items from foreign.kdbx", shell.Toasts.Shown.Last().Message);
        Assert.Equal(VaultSaveStatus.Saved, _session.Unlocked!.SaveState().Status);
        Assert.NotNull(_session.Unlocked!.Find(new EntryName("foreign/Banking", "Checking")));
    }

    [Fact]
    public void Keeping_the_file_in_place_hands_it_to_the_unlock_screen_and_closes()
    {
        using var shell = NewShell();
        shell.OpenImport(_source);
        var import = shell.Import!;

        import.KeepEditingInPlace = true;
        Assert.False(import.NeedsUnlock);
        Assert.Contains("opens in its place", import.InPlaceNote, StringComparison.Ordinal);

        import.ConfirmCommand.Press();

        Assert.Equal([(Path.GetFullPath(_source), (string?)_keyfile)], _opened);
        Assert.Null(shell.Import);
    }

    [Fact]
    public async Task Locking_drops_the_dialog_and_its_source()
    {
        using var shell = NewShell();
        shell.OpenImport(_source);
        var import = shell.Import!;
        await Unlock(import);

        _session.Lock(VaultLockReason.Idle);

        Assert.Null(shell.Import);
        Assert.False(import.IsDecrypted);
    }

    [Fact]
    public async Task Disposing_the_shell_drops_the_dialog()
    {
        var shell = NewShell();
        shell.OpenImport(_source);
        var import = shell.Import!;
        await Unlock(import);

        shell.Dispose();

        Assert.Null(shell.Import);
        Assert.False(import.IsDecrypted);
        Assert.Equal(0, import.PasswordLength);
    }

    [Fact]
    public async Task A_keyfile_is_chosen_through_the_picker_and_a_vault_is_refused_as_one()
    {
        using var shell = NewShell();
        shell.OpenImport(_source);
        var import = shell.Import!;

        import.ClearKeyfileCommand.Press();
        Assert.False(import.HasKeyfile);

        _picker.KeyfilePath = _vault.Path_;
        await import.ChooseKeyfileCommand.PressAsync();
        Assert.Equal(1, _picker.KeyfileCalls);
        Assert.False(import.HasKeyfile);
        Assert.Equal("That's a KeePass vault, not a key file.", import.Message);

        _picker.KeyfilePath = _keyfile;
        await import.ChooseKeyfileCommand.PressAsync();
        Assert.Equal(_keyfile, import.KeyfilePath);
        Assert.Equal("foreign.keyx", import.KeyfileName);
        Assert.False(import.HasMessage);
    }

    /// <summary>The dialog the shell opens pastes through the shell's clipboard, the source Settings' master-password fields read.</summary>
    [Fact]
    public async Task The_password_arrives_through_the_field_sink_and_pastes_from_the_shells_clipboard()
    {
        using var shell = NewShell();
        shell.OpenImport(_source);
        var sink = shell.Import!.PasswordInput;

        sink.Type('a');
        sink.Type('b');
        _clipboard.Plant("cd\n");
        await sink.Paste();
        Assert.Equal(1, _clipboard.ReadCount);
        Assert.Equal(4, shell.Import!.PasswordLength);

        sink.Backspace();
        Assert.Equal(3, shell.Import.PasswordLength);

        sink.Clear();
        Assert.Equal(0, shell.Import.PasswordLength);
    }

    /// <summary>One entry point takes either kind of file: an export opens the export dialog, and a file that is neither names what the import reads.</summary>
    [Fact]
    public async Task An_export_opens_the_export_dialog_and_a_file_that_is_neither_names_what_the_import_reads()
    {
        using var shell = NewShell();
        _picker.ExistingPath = KeePassXcExport();

        await PickAsync(shell);

        var export = Assert.IsType<ExportImportViewModel>(shell.ExportImport);
        Assert.Null(shell.Import);
        Assert.True(shell.HasImport);
        Assert.True(shell.HasExportImport);
        Assert.False(shell.HasKdbxImport);
        Assert.False(shell.ImportCommand.CanExecute(null));
        await export.ReadAsync();
        Assert.Equal("KeePassXC CSV · 1 item", export.CardDetail);

        var notes = Path.Combine(_vault.Home, "notes.txt");
        await File.WriteAllTextAsync(notes, "neither a vault nor an export", TestContext.Current.CancellationToken);
        shell.OpenImport(notes);

        Assert.Null(shell.ExportImport);
        Assert.Null(export.Source);
        var refused = Assert.IsType<KdbxImportViewModel>(shell.Import);
        Assert.True(refused.IsUnreadable);
        Assert.Equal(
            "Not a KeePass file or an export keypaste reads.",
            refused.Message);
    }

    /// <summary>205: Back returns to the import sheet, the export still chosen as another app's export, and Continue reviews it again.</summary>
    [Fact]
    public async Task Back_from_an_export_s_review_returns_to_the_import_sheet_with_the_file_still_chosen()
    {
        using var shell = NewShell();
        var path = _picker.ExistingPath = KeePassXcExport();
        await PickAsync(shell);
        await shell.ExportImport!.ReadAsync();

        shell.ExportImport.BackCommand.Press();

        Assert.Null(shell.ExportImport);
        var sheet = Assert.IsType<ImportSheetViewModel>(shell.ImportSheet);
        Assert.Equal((path, true, true), (sheet.File, sheet.IsExport, sheet.WarnsPlaintext));

        sheet.ContinueCommand.Execute(null);

        Assert.Null(shell.ImportSheet);
        Assert.NotNull(shell.ExportImport);
        Assert.Empty(shell.Toasts.Shown);
    }

    [Fact]
    public async Task An_export_imported_stays_open_to_report_and_Done_closes_it_saying_what_it_copied()
    {
        using var shell = NewShell();
        shell.OpenImport(KeePassXcExport());
        var export = shell.ExportImport!;
        await export.ReadAsync();

        export.ConfirmCommand.Press();

        Assert.True(export.IsImported, export.Message);
        Assert.True(shell.HasImport);
        Assert.Empty(shell.Toasts.Shown);
        Assert.NotNull(_session.Unlocked!.Find(new EntryName("imports", "site")));

        export.CancelCommand.Press();

        Assert.False(shell.HasImport);
        Assert.Equal("Imported 1 item from keepassxc.csv", shell.Toasts.Shown.Last().Message);
        Assert.True(shell.ImportCommand.CanExecute(null));
    }

    [Fact]
    public async Task Locking_drops_the_export_dialog()
    {
        using var shell = NewShell();
        shell.OpenImport(KeePassXcExport());
        var export = shell.ExportImport!;
        await export.ReadAsync();

        _session.Lock(VaultLockReason.Idle);

        Assert.Null(shell.ExportImport);
        Assert.Null(export.Source);
        Assert.Empty(shell.Toasts.Shown);
    }

    [Fact]
    public Task Search_and_page_chords_do_nothing_behind_the_import_dialog() => HeadlessSession.On(() =>
    {
        using var shell = NewShell();
        var window = new Window { Content = new TextBox() };
        using var shortcuts = new Shortcuts(window, _session, () => null, () => shell);
        window.Show();
        var searched = 0;
        shell.SearchFocusRequested += (_, _) => searched++;
        var before = shell.Current;
        var command = OperatingSystem.IsMacOS() ? RawInputModifiers.Meta : RawInputModifiers.Control;

        shell.OpenImport(_source);
        window.KeyPressQwerty(PhysicalKey.K, command);
        window.KeyPressQwerty(PhysicalKey.Digit3, command);

        Assert.Equal(0, searched);
        Assert.Same(before, shell.Current);
        Assert.True(shell.HasImport);
        window.Close();
    });

    /// <summary>A CSV as KeePassXC exports one, its root group's one item.</summary>
    private string KeePassXcExport()
    {
        var path = Path.Combine(_vault.Home, "keepassxc.csv");
        File.WriteAllText(path, "\"Group\",\"Title\",\"Username\",\"Password\",\"URL\",\"Notes\"\n\"Root\",\"site\",\"maya\",\"kpxc-pw-site\",\"\",\"\"\n");
        return path;
    }

    private ShellViewModel NewShell() =>
        new(_session, _vault.Home, null, clipboard: _clipboard, clock: new ManualClock(AppClock.Start), picker: _picker,
            openInPlace: (path, keyfile, _) => _opened.Add((path, keyfile)));

    private static async Task Unlock(KdbxImportViewModel import)
    {
        foreach (var c in _sourcePassword)
        {
            import.TypePassword(c);
        }

        await import.UnlockAsync();
        Assert.True(import.IsDecrypted, import.Message);
    }

    /// <summary>DESIGN 206: Export… opens the sheet first, which names the vault and its count, and its Export… leads into the save dialog; Cancel asks nothing.</summary>
    [Fact]
    public async Task Export_opens_the_sheet_first_and_leads_into_the_save_dialog()
    {
        using var shell = NewShell();

        shell.ExportCommand.Execute(null);
        var sheet = Assert.IsType<ExportSheetViewModel>(shell.ExportSheet);
        Assert.Equal($"Export {Path.GetFileNameWithoutExtension(_vault.Path_)} vault", sheet.Title);
        // The vault holds one item, counted as one.
        Assert.Equal("1 item", sheet.Sub);
        Assert.False(shell.ImportCommand.CanExecute(null));

        sheet.CancelCommand.Execute(null);
        Assert.Null(shell.ExportSheet);
        Assert.Equal(0, _picker.ExportCalls);

        shell.ExportCommand.Execute(null);
        shell.ExportSheet!.ExportCommand.Execute(null);
        await Task.Yield();

        Assert.Null(shell.ExportSheet);
        Assert.Equal(1, _picker.ExportCalls);
        Assert.IsType<SettingsViewModel>(shell.Content);
    }

    /// <summary>Import, then the sheet's Choose… and Continue, as a person does.</summary>
    private static async Task PickAsync(ShellViewModel shell)
    {
        await shell.ImportCommand.PressAsync();
        await shell.ImportSheet!.ChooseCommand.ExecuteAsync(null);
        shell.ImportSheet.ContinueCommand.Execute(null);
    }
}
