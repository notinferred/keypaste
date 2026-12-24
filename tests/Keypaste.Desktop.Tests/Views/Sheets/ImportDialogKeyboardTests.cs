using System.Text;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using Keypaste.Core;
using Keypaste.Core.Internal;
using Keypaste.Core.Tests;
using Keypaste.Desktop.Controls;
using Keypaste.Desktop.Presentation;
using Keypaste.Desktop.Session;
using Keypaste.Desktop.Tests.Clipboard;
using Keypaste.Desktop.Tests.Controls;
using Keypaste.Desktop.Tests.Rendering;
using Keypaste.Desktop.ViewModels.Sheets;
using Keypaste.Desktop.ViewModels.Shell;
using Keypaste.Desktop.Views.Sheets;
using Keypaste.Desktop.Views.Shell;
using Xunit;

namespace Keypaste.Desktop.Tests.Views.Sheets;

/// <summary>The import dialog keeps the keyboard: after unlock Enter imports, and Esc cancels wherever focus is.</summary>
[Trait("Level", "UI")]
public sealed class ImportDialogKeyboardTests
{
    private const string _sourcePassword = "import-source";

    [Fact]
    public Task After_unlock_focus_moves_to_the_import_button_and_Enter_imports() => HeadlessSession.On(() =>
    {
        using var fixture = new TempVault();
        using var session = Open(fixture);
        var announced = new List<string>();
        using var import = new KdbxImportViewModel(session, Source(fixture), (_, _, _) => { }, announced.Add);
        var window = Show(import);

        foreach (var c in _sourcePassword)
        {
            import.TypePassword(c);
        }

        Drain(import.UnlockAsync());

        var confirm = window.GetVisualDescendants().OfType<Button>().Single(button => button.Name == "ImportConfirm");
        Assert.True(confirm.IsFocused);

        window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
        window.KeyReleaseQwerty(PhysicalKey.Enter, RawInputModifiers.None);
        Drain(import.ConfirmCommand.ExecutionTask ?? Task.CompletedTask);

        Assert.Equal(["Imported 3 items from foreign.kdbx"], announced);
    });

    // A62: the sheet reads top to bottom, so Tab from the password reaches Use a key before the footer's Cancel and Unlock; its eye is in its menu.
    [Fact]
    public Task Tab_walks_the_password_then_Use_a_key_then_the_footer() => HeadlessSession.On(() =>
    {
        using var fixture = new TempVault();
        using var session = Open(fixture);
        using var import = new KdbxImportViewModel(session, Source(fixture), (_, _, _) => { }, _ => { });
        var window = Show(import);
        var password = PasswordField(window);
        password.Focus();
        List<string> reached = [];

        for (var step = 0; step < 3; step++)
        {
            window.KeyPressQwerty(PhysicalKey.Tab, RawInputModifiers.None);
            window.KeyReleaseQwerty(PhysicalKey.Tab, RawInputModifiers.None);
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            var focused = window.FocusManager?.GetFocusedElement() as Control;
            reached.Add(focused is null ? string.Empty : Avalonia.Automation.AutomationProperties.GetName(focused) is { Length: > 0 } name ? name : (focused as ContentControl)?.Content as string ?? focused.Name ?? string.Empty);
        }

        Assert.Equal([Keypaste.Desktop.Resources.Strings.UseAKey, Keypaste.Desktop.Resources.Strings.Cancel, Keypaste.Desktop.Resources.Strings.Unlock], reached);

        // The walk wraps round the sheet, so its order is held where it starts: the fields come before the footer, as a screen reader reads them.
        var stops = window.GetVisualDescendants().OfType<InputElement>().Where(stop => stop.Focusable && stop.IsEffectivelyVisible && KeyboardNavigation.GetIsTabStop(stop)).ToList();
        var cancel = window.GetVisualDescendants().OfType<Button>().Single(button => button.IsEffectivelyVisible && button.Content as string == Keypaste.Desktop.Resources.Strings.Cancel);
        var field = stops.FindIndex(stop => stop == password || password.IsVisualAncestorOf(stop));
        Assert.InRange(field, 0, stops.IndexOf(cancel) - 1);
    });

    [Fact]
    public Task Escape_cancels_with_focus_outside_the_dialog() => HeadlessSession.On(() =>
    {
        using var fixture = new TempVault();
        using var session = Open(fixture);
        using var import = new KdbxImportViewModel(session, Source(fixture), (_, _, _) => { }, _ => { });
        var closed = false;
        import.Closed += (_, _) => closed = true;
        var outside = new Button { Content = "Behind" };
        var window = Show(import, outside);

        outside.Focus();
        Assert.True(outside.IsFocused);
        window.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
        window.KeyReleaseQwerty(PhysicalKey.Escape, RawInputModifiers.None);

        Assert.True(closed);
    });

    [Fact]
    public Task Escape_in_the_password_field_cancels_the_dialog() => HeadlessSession.On(() =>
    {
        using var fixture = new TempVault();
        using var session = Open(fixture);
        using var import = new KdbxImportViewModel(session, Source(fixture), (_, _, _) => { }, _ => { });
        var closed = false;
        import.Closed += (_, _) => closed = true;
        var window = Show(import);

        var focused = window.FocusManager?.GetFocusedElement() as Avalonia.Visual;
        Assert.Equal("ImportPassword", focused?.GetSelfAndVisualAncestors().OfType<MaskedInput>().FirstOrDefault()?.Name);
        window.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
        window.KeyReleaseQwerty(PhysicalKey.Escape, RawInputModifiers.None);

        Assert.True(closed);
    });

    /// <summary>
    /// The imported file's password field answers the paste gesture as the master-password fields do:
    /// one trailing line break goes, nothing of it is on the screen, and what was pasted opens the file.
    /// </summary>
    [Fact]
    public Task The_password_field_takes_a_paste_that_opens_the_file() => HeadlessSession.On(async () =>
    {
        using var fixture = new TempVault();
        using var session = Open(fixture);
        var clipboard = new FakeClipboard();
        using var import = new KdbxImportViewModel(session, Source(fixture), (_, _, _) => { }, _ => { }, paste: clipboard.TryPasteIntoAsync);
        var window = Show(import);
        var field = PasswordField(window);
        clipboard.Plant(_sourcePassword + "\n");

        await Paste(window, field);

        Assert.True(field.CanPaste);
        Assert.Equal(1, clipboard.ReadCount);
        Assert.Equal(_sourcePassword.Length, field.MaskedLength);
        AutomationSurface.AssertNothingExposes(window, _sourcePassword);

        Drain(import.UnlockAsync());

        Assert.True(import.IsDecrypted, import.Message);
        Assert.Equal(0, import.PasswordLength);
    });

    /// <summary>What no keyboard can type is refused whole, and the dialog says so.</summary>
    [Fact]
    public Task The_password_field_refuses_a_paste_no_keyboard_could_type() => HeadlessSession.On(async () =>
    {
        using var fixture = new TempVault();
        using var session = Open(fixture);
        var clipboard = new FakeClipboard();
        using var import = new KdbxImportViewModel(session, Source(fixture), (_, _, _) => { }, _ => { }, paste: clipboard.TryPasteIntoAsync);
        var window = Show(import);
        clipboard.Plant("import\tsource");

        await Paste(window, PasswordField(window));

        Assert.Equal(0, import.PasswordLength);
        Assert.Equal(SecretField.NoteFor(PasteOutcome.Refused), import.Message);
    });

    [Fact]
    public Task A_destination_that_cannot_be_used_has_a_red_line_from_the_first_and_while_it_is_typed() => HeadlessSession.On(() =>
    {
        using var fixture = new TempVault();
        using var session = Open(fixture);
        using var import = new KdbxImportViewModel(session, Source(fixture), (_, _, _) => { }, _ => { });
        var window = Show(import);

        foreach (var c in _sourcePassword)
        {
            import.TypePassword(c);
        }

        Drain(import.UnlockAsync());
        Drain(Task.CompletedTask);
        var row = import.Rows[0];
        row.Destination = ".keypaste/s";
        Drain(Task.CompletedTask);
        var field = window.GetVisualDescendants().OfType<TextBox>().First(box => box.DataContext == row);
        var line = field.GetVisualDescendants().OfType<Border>().Single(part => part.Name == "PART_BorderElement");
        Assert.True(field.TryFindResource("KpDangerLine", field.ActualThemeVariant, out var red));
        Assert.True(row.Blocks);
        Assert.Equal(red, line.BoxShadow);

        field.Focus();
        field.CaretIndex = row.Destination.Length;

        foreach (var typed in new[] { "s", "h" })
        {
            window.KeyTextInput(typed);
            Drain(Task.CompletedTask);
            Assert.True(row.Blocks);
            Assert.Equal(red, line.BoxShadow);
        }

        field.SelectAll();
        window.KeyTextInput("personal/ssh");
        Drain(Task.CompletedTask);
        Assert.False(row.Blocks);
        Assert.NotEqual(red, line.BoxShadow);
    });

    [Theory]
    [InlineData("cancel")]
    [InlineData("escape")]
    public Task Closing_the_dialog_gives_the_keyboard_back_to_the_new_menu(string how) => HeadlessSession.On(() =>
    {
        using var fixture = new TempVault();
        using var session = Open(fixture);
        var picker = new FakeVaultFilePicker { ExistingPath = Source(fixture) };
        using var shell = new ShellViewModel(session, fixture.Home, null, clock: new ManualClock(AppClock.Start), picker: picker);
        var window = new Window { Width = 1280, Height = 800, Content = new ShellView { DataContext = shell } };
        window.Show();
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();

        var button = window.GetVisualDescendants().OfType<Button>().Single(button => button.Name == "NewButton");
        button.Focus();
        Drain(shell.ImportCommand.PressAsync());
        Drain(shell.ImportSheet!.ChooseCommand.ExecuteAsync(null));
        shell.ImportSheet!.ContinueCommand.Execute(null);
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        Assert.NotNull(shell.Import);
        Assert.False(button.IsFocused);

        if (how == "cancel")
        {
            shell.Import!.CancelCommand.Press();
        }
        else
        {
            window.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
            window.KeyReleaseQwerty(PhysicalKey.Escape, RawInputModifiers.None);
        }

        Avalonia.Threading.Dispatcher.UIThread.RunJobs();

        Assert.False(shell.HasImport);
        Assert.Same(button, window.FocusManager?.GetFocusedElement());
        window.Close();
    });

    /// <summary>
    /// The export dialog keeps the keyboard as the KeePass database one does: once read, its import button has focus and is
    /// the one amber element, Enter imports, the report's Done takes focus and the amber, and Esc closes it, saying what it did.
    /// </summary>
    [Fact]
    public Task The_export_dialog_imports_on_Enter_moves_to_Done_and_closes_on_Escape() => HeadlessSession.On(() =>
    {
        using var fixture = new TempVault();
        using var session = Open(fixture);
        var announced = new List<string>();
        var path = Path.Combine(fixture.Home, "keepassxc.csv");
        File.WriteAllText(path, "\"Group\",\"Title\",\"Username\",\"Password\",\"URL\",\"Notes\"\n\"Root\",\"site\",\"maya\",\"kpxc-pw-site\",\"\",\"\"\n");
        using var import = new ExportImportViewModel(session, path, announced.Add);
        var window = Show(new ExportImportView { DataContext = import });

        Drain(import.ReadAsync());

        var confirm = Named(window, "ExportConfirm");
        Assert.True(confirm.IsFocused);
        AccentElements.AssertOne(window, confirm, "the export dialog's preview");

        window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
        window.KeyReleaseQwerty(PhysicalKey.Enter, RawInputModifiers.None);
        Drain(import.ConfirmCommand.ExecutionTask ?? Task.CompletedTask);

        Assert.True(import.IsImported, import.Message);
        var done = Named(window, "ExportDone");
        Assert.True(done.IsFocused);
        AccentElements.AssertOne(window, done, "the export dialog's report");
        Assert.Empty(announced);

        window.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
        window.KeyReleaseQwerty(PhysicalKey.Escape, RawInputModifiers.None);

        Assert.Equal(["Imported 1 item from keepassxc.csv"], announced);
        window.Close();
    });

    private static Button Named(Window window, string name) =>
        window.GetVisualDescendants().OfType<Button>().Single(button => button.Name == name);

    private static AppVaultSession Open(TempVault fixture)
    {
        var session = new AppVaultSession(CheapKeyDerivation.Policy, new ManualClock(AppClock.Start), home: fixture.Home);
        using var master = TempVault.Secret(TempVault.Password);
        Assert.Equal(UnlockOutcome.Opened, session.TryUnlock(fixture.Path_, master.Value));
        return session;
    }

    private static string Source(TempVault fixture)
    {
        var source = Path.Combine(fixture.Home, "foreign.kdbx");
        KeePassInterop.WriteForeignUnchecked(source, Encoding.UTF8.GetBytes(_sourcePassword), null, "Argon2id", "ChaCha20");
        return source;
    }

    private static Window Show(KdbxImportViewModel import, Control? behind = null)
    {
        import.ChooseCopyCommand.Execute(null);
        var panel = new StackPanel();

        if (behind is not null)
        {
            panel.Children.Add(behind);
        }

        panel.Children.Add(new KdbxImportView { DataContext = import });
        var window = new Window { Content = panel };
        window.Show();
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        return window;
    }

    /// <summary>Tall enough for the export dialog's report, so its Done is drawn.</summary>
    private static Window Show(ExportImportView view)
    {
        var window = new Window { Width = 900, Height = 1000, Content = view };
        window.Show();
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        return window;
    }

    private static MaskedInput PasswordField(Window window) =>
        window.GetVisualDescendants().OfType<MaskedInput>().Single(input => input.Name == "ImportPassword");

    private static async Task Paste(Window window, MaskedInput field)
    {
        field.Focus();
        window.KeyPressQwerty(PhysicalKey.V, RawInputModifiers.Control);
        window.KeyReleaseQwerty(PhysicalKey.V, RawInputModifiers.Control);
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();

        await field.PasteCompleted;
    }

    private static void Drain(Task task)
    {
        Eventually.Holds(() => { Avalonia.Threading.Dispatcher.UIThread.RunJobs(); return task.IsCompleted; }, TimeSpan.FromSeconds(30), "the task never finished");
        task.GetAwaiter().GetResult();
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
    }
}
