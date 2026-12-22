using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Keypaste.Core.Tests;
using Keypaste.Desktop.Controls;
using Keypaste.Desktop.Preferences;
using Keypaste.Desktop.Presentation;
using Keypaste.Desktop.Session;
using Keypaste.Desktop.Tests.Clipboard;
using Keypaste.Desktop.Tests.Rendering;
using Keypaste.Desktop.ViewModels.Settings;
using Keypaste.Desktop.Views.Settings;
using Xunit;

namespace Keypaste.Desktop.Tests.Controls;

/// <summary>
/// The three master-password fields in Settings, the current password, the new one and its
/// confirmation, publish only their length to the accessibility bus.
/// </summary>
/// <remarks>
/// Each field is a <see cref="MaskedInput"/>, which inherits the control and not its evidence, so
/// each is held to the same differential the unlock field is, with a guard that the sweep reached a
/// drawn mask, and takes a paste as the unlock field does.
/// </remarks>
[Trait("Level", "UI")]
public sealed class VaultAccessAutomationTests
{
    private const string _fixture = MaskedInputAutomationTests.Fixture;
    private const string _alpha = MaskedInputAutomationTests.Alpha;
    private const string _beta = MaskedInputAutomationTests.Beta;

    [Theory]
    [InlineData("CurrentPassword")]
    [InlineData("AccessNewPassword")]
    [InlineData("AccessConfirmPassword")]
    public Task Each_access_field_surface_depends_on_the_length_and_not_the_characters(string name) =>
        HeadlessSession.On(() =>
        {
            using var screen = new SettingsScreen();
            var field = screen.Field(name);
            Assert.Contains("field", field.Classes);
            Assert.Equal(34, field.Bounds.Height);

            field.Focus();
            AutomationSurface.AssertNamedByPurpose(field);
            screen.Window.KeyTextInput(_alpha);
            Assert.Equal(_alpha.Length, field.MaskedLength);
            var first = AutomationSurface.Of(field);
            AutomationSurface.AssertNamedByPurpose(field);

            WindowInput.Backspace(screen.Window, _alpha.Length);
            Assert.Equal(0, field.MaskedLength);

            screen.Window.KeyTextInput(_beta);
            var second = AutomationSurface.Of(field);
            AutomationSurface.AssertNamedByPurpose(field);

            Assert.Equal(first, second);
        });

    [Theory]
    [InlineData("CurrentPassword", "Current master password")]
    [InlineData("AccessNewPassword", "New master password")]
    [InlineData("AccessConfirmPassword", "Confirm new master password")]
    public Task The_mask_reaches_the_automation_tree_for_each_access_field(string name, string placeholder) =>
        HeadlessSession.On(() =>
        {
            using var screen = new SettingsScreen();
            var field = screen.Field(name);

            field.Focus();
            screen.Window.KeyTextInput(_fixture);

            var surface = AutomationSurface.Of(field).Select(entry => entry.Text).ToList();
            Assert.Contains(_fixture.Length.ToString(System.Globalization.CultureInfo.InvariantCulture), surface, StringComparer.Ordinal);
            Assert.Contains(placeholder, surface, StringComparer.Ordinal);
        });

    [Fact]
    public Task Nothing_on_the_settings_screen_exposes_any_of_the_three() => HeadlessSession.On(() =>
    {
        using var screen = new SettingsScreen();

        foreach (var name in new[] { "CurrentPassword", "AccessNewPassword", "AccessConfirmPassword" })
        {
            screen.Field(name).Focus();
            screen.Window.KeyTextInput(_fixture);
        }

        Assert.Equal(_fixture.Length, screen.Model.Access.CurrentMaskedLength);
        Assert.Equal(_fixture.Length, screen.Model.Access.NewMaskedLength);
        Assert.Equal(_fixture.Length, screen.Model.Access.ConfirmMaskedLength);
        AutomationSurface.AssertNothingExposes(screen.Window, _fixture);
    });

    [Theory]
    [InlineData("CurrentPassword")]
    [InlineData("AccessNewPassword")]
    [InlineData("AccessConfirmPassword")]
    public Task Each_access_field_takes_the_paste_gesture(string name) => HeadlessSession.On(async () =>
    {
        using var screen = new SettingsScreen();
        var field = screen.Field(name);
        screen.Clipboard.Plant(_fixture + "\n");

        field.Focus();
        screen.Window.KeyPressQwerty(PhysicalKey.V, RawInputModifiers.Control);
        screen.Window.KeyReleaseQwerty(PhysicalKey.V, RawInputModifiers.Control);
        Dispatcher.UIThread.RunJobs();
        await field.PasteCompleted;

        Assert.True(field.CanPaste);
        Assert.IsType<FormSecret>(field.Sink);
        Assert.Equal(_fixture.Length, field.MaskedLength);
        AutomationSurface.AssertNothingExposes(screen.Window, _fixture);

        screen.Window.KeyTextInput(_alpha);
        Assert.Equal(_fixture.Length + _alpha.Length, field.MaskedLength);
    });

    /// <summary>Settings over an unlocked vault, with the new-password fields showing.</summary>
    /// <summary>
    /// Unlock methods (DESIGN, Settings place): each method's row with its state and its own Change…, which opens that method's form in
    /// place under the table, in the item pane, never as a sheet over the window.
    /// </summary>
    [Fact]
    public Task Change_opens_the_methods_form_in_place_under_unlock_methods() =>
        HeadlessSession.On(() =>
        {
            using var screen = new SettingsScreen();
            var view = (Avalonia.Controls.Control)screen.Window.Content!;
            Avalonia.Controls.Control Named(string name) => view.GetVisualDescendants().OfType<Avalonia.Controls.Control>().Single(control => control.Name == name);

            Assert.Equal("Always", ((Avalonia.Controls.TextBlock)Named("PasswordState")).Text);
            Assert.True(Named("ChangeKeyfile").IsEffectivelyVisible);
            Assert.True(Named("AccessForm").IsEffectivelyVisible);
            Assert.Same(Named("UnlockMethods").Parent, Named("AccessForm").Parent);
            Assert.True(Named("AccessNewPassword").IsEffectivelyVisible);
            Assert.False(Named("KeyfileChange").IsEffectivelyVisible);

            screen.Model.Access.ChangeMethodCommand.Execute(UnlockMethod.KeyFile);
            Dispatcher.UIThread.RunJobs();
            Assert.False(Named("AccessNewPassword").IsEffectivelyVisible);
            Assert.True(Named("KeyfileChange").IsEffectivelyVisible);
            Assert.DoesNotContain(view.GetVisualDescendants().OfType<Avalonia.Controls.Control>(), control => control.Name == "AccessSheet");
        });

    private sealed class SettingsScreen : IDisposable
    {
        private readonly TempVault _fixture = new();
        private readonly AppVaultSession _session = new(CheapKeyDerivation.Policy, new ManualClock(AppClock.Start));

        internal SettingsScreen()
        {
            using (var master = TempVault.Secret(TempVault.Password))
            {
                Assert.Equal(UnlockOutcome.Opened, _session.TryUnlock(_fixture.Path_, master.Value));
            }

            Model = new SettingsViewModel(_session, _fixture.Home, new DesktopPreferences(_fixture.Home), paste: Clipboard.TryPasteIntoAsync);
            Model.Section = SettingsSectionChoice.ThisVault;
            Model.Access.ChangeMethodCommand.Execute(UnlockMethod.Password);

            Window = new Window { Content = new SettingsView { DataContext = Model } };
            Window.Show();
            Dispatcher.UIThread.RunJobs();
        }

        internal FakeClipboard Clipboard { get; } = new();

        internal Window Window { get; }

        internal SettingsViewModel Model { get; }

        internal MaskedInput Field(string name) =>
            Window.GetVisualDescendants().OfType<MaskedInput>().Single(input => input.Name == name);

        public void Dispose()
        {
            Window.Close();
            Model.Dispose();
            _session.Dispose();
            _fixture.Dispose();
        }
    }
}
