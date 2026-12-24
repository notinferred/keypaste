using System.Reflection;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using Keypaste.Desktop.Navigation;
using Keypaste.Desktop.Preferences;
using Keypaste.Desktop.Tests.Rendering;
using Keypaste.Desktop.ViewModels.Settings;
using Keypaste.Desktop.Views.Settings;
using Xunit;

namespace Keypaste.Desktop.Tests.Views.Settings;

/// <summary>A sheet over Settings takes the keyboard as it opens, keeps Tab inside it, closes at Escape and gives the keyboard back.</summary>
[Trait("Level", "UI")]
public sealed class SettingsSheetKeyboardTests
{
    [Fact]
    public Task The_sign_in_sheet_starts_in_the_code_and_keeps_the_keyboard() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-sign-in-sheet-");
        var settings = shell.Show<SettingsViewModel>(DestinationKind.Settings);
        settings.Section = SettingsSectionChoice.Account;
        shell.Settle();
        var signIn = settings.Account!.SignIn;
        var email = shell.Named<TextBox>("SignInEmail");
        email.Focus(NavigationMethod.Tab);

        // Only the service's answer starts a wait, so the test sets the state that answer leaves.
        typeof(AccountSignInViewModel).GetProperty(nameof(AccountSignInViewModel.IsWaiting), BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(signIn, true);
        shell.Settle();

        var sheet = Sheet(shell.Window, "SignInSheet");
        Assert.Equal("SignInCode", Focused(shell.Window)?.Name);
        KeepsTheKeyboard(shell.Window, sheet);
        WindowInput.Escape(shell.Window);
        shell.Settle();
        Assert.False(signIn.IsWaiting, "Escape left the sign-in waiting");
        Assert.False(sheet.IsVisible);
    });

    [Fact]
    public Task A_crash_reports_sheet_starts_on_Done_and_keeps_the_keyboard() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-report-sheet-");
        using var crashes = new CrashReporting(shell.Home, new DesktopPreferences(shell.Home), endpoint: null);
        crashes.SetSending(true);
        crashes.Crash(new InvalidOperationException("sample"));
        var diagnostics = new DiagnosticsViewModel(shell.Session, shell.Home, crashes);
        var window = new Window { Width = 1000, Height = 800, Content = new DiagnosticsView { DataContext = diagnostics } };
        window.Show();
        WindowInput.Drain();
        var row = Assert.Single(diagnostics.Reports);
        var view = window.GetVisualDescendants().OfType<Button>().Single(button => button.Command == row.ViewCommand);
        view.Focus(NavigationMethod.Tab);
        WindowInput.Enter(window);
        WindowInput.Drain();

        var sheet = Sheet(window, "CrashReportSheet");
        Assert.True(sheet.IsVisible);
        Assert.Equal(row.CloseViewCommand, Assert.IsType<Button>(Focused(window)).Command);
        KeepsTheKeyboard(window, sheet);
        WindowInput.Escape(window);
        WindowInput.Drain();
        Assert.False(row.IsViewing, "Escape left the report open");
        Assert.True(view.IsFocused, "the keyboard did not go back to View");
        window.Close();
    });

    private static Border Sheet(Window window, string name) => window.GetVisualDescendants().OfType<Border>().Single(border => border.Name == name && border.Classes.Contains("backdrop"));

    private static Control? Focused(Window window) => window.FocusManager?.GetFocusedElement() as Control;

    private static void KeepsTheKeyboard(Window window, Border sheet)
    {
        foreach (var held in new[] { RawInputModifiers.None, RawInputModifiers.Shift })
        {
            for (var press = 0; press < 8; press++)
            {
                window.KeyPressQwerty(PhysicalKey.Tab, held);
                window.KeyReleaseQwerty(PhysicalKey.Tab, held);
                WindowInput.Drain();
                Assert.True(sheet.IsKeyboardFocusWithin, $"Tab left the sheet for {Focused(window)?.Name ?? "nothing"}");
            }
        }
    }
}
