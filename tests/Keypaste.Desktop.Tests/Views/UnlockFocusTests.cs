using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using Keypaste.Core.Tests;
using Keypaste.Desktop.Controls;
using Keypaste.Desktop.Session;
using Keypaste.Desktop.Tests.Session;
using Keypaste.Desktop.ViewModels;
using Keypaste.Desktop.Views;
using Xunit;

namespace Keypaste.Desktop.Tests.Views;

/// <summary>
/// The keyboard-first claim, asserted rather than believed.
/// </summary>
/// <remarks>
/// <para>
/// "Launch, type your password, press Enter, never touch the mouse" is what the unlock screen
/// promises, and it is exactly the kind of claim that quietly stops being true. These
/// run headless, in process, so they do not depend on which window happens to be in the foreground —
/// which is precisely why driving the real app with synthetic keystrokes proved nothing.
/// </para>
/// <para>
/// <b>Every test that types needs a selected vault, and that is the product's behaviour rather than
/// a fixture detail.</b> With nothing selected there is nothing to unlock, so the password field is
/// disabled and cannot take focus. The first version of this file missed that and failed for the
/// right reason.
/// </para>
/// </remarks>
[Trait("Level", "UI")]
public sealed class UnlockFocusTests
{
    [Fact]
    public Task The_password_field_has_focus_when_a_vault_is_waiting() => HeadlessSession.On(() =>
    {
        using var fixture = new TempVault();
        fixture.RememberSelf();

        using var session = new AppVaultSession(CheapKeyDerivation.Policy, new ManualClock(AppClock.Start));
        using var model = new UnlockViewModel(session, fixture.Home, new FakeVaultFilePicker(), () => { });

        var window = Show(model);

        Assert.NotEmpty(model.Recent);
        Assert.True(model.HasSelection);
        Assert.True(Password(window).IsKeyboardFocusWithin, "the master password field should have focus on open");
    });

    /// <summary>
    /// Nothing on the lock takes the first keystrokes from the password: not Open another vault in its foot, not the lock's tile, and not
    /// the menu of other vaults, which is built only as it opens.
    /// </summary>
    [Fact]
    public Task Nothing_in_the_column_or_its_foot_takes_the_first_keystrokes() => HeadlessSession.On(() =>
    {
        using var fixture = new TempVault();
        fixture.RememberSelf();

        using var session = new AppVaultSession(CheapKeyDerivation.Policy, new ManualClock(AppClock.Start));
        using var model = new UnlockViewModel(session, fixture.Home, new FakeVaultFilePicker(), () => { });

        var window = Show(model);

        Assert.False(window.GetVisualDescendants().OfType<Button>().Single(button => button.Name == "OpenAnotherVault").IsFocused);
        Assert.True(Password(window).IsKeyboardFocusWithin);
        window.KeyTextInput("a");
        Assert.Equal(1, model.MaskedLength);
    });

    /// <summary>
    /// With nothing selected there is nothing to type into, and the field says so by being
    /// disabled rather than by swallowing keystrokes.
    /// </summary>
    [Fact]
    public Task With_no_vault_selected_first_run_welcomes_and_no_password_field_can_take_keys() => HeadlessSession.On(() =>
    {
        using var fixture = new TempVault();
        using var session = new AppVaultSession(CheapKeyDerivation.Policy, new ManualClock(AppClock.Start));
        using var model = new UnlockViewModel(session, fixture.Home, new FakeVaultFilePicker(), () => { });

        var window = Show(model);

        Assert.False(model.HasSelection);
        Assert.True(model.ShowsWelcome);
        Assert.Equal(FirstRunStep.Welcome, model.FirstRun?.Step);
        Assert.DoesNotContain(window.GetVisualDescendants().OfType<MaskedInput>(), field => field.IsEffectivelyVisible);
    });

    [Fact]
    public Task Typing_reaches_the_buffer_and_backspace_removes() => HeadlessSession.On(() =>
    {
        using var fixture = new TempVault();
        fixture.RememberSelf();

        using var session = new AppVaultSession(CheapKeyDerivation.Policy, new ManualClock(AppClock.Start));
        using var model = new UnlockViewModel(session, fixture.Home, new FakeVaultFilePicker(), () => { });

        var window = Show(model);

        window.KeyTextInput("h");
        window.KeyTextInput("i");
        Assert.Equal(2, model.MaskedLength);

        window.KeyPressQwerty(PhysicalKey.Backspace, RawInputModifiers.None);
        window.KeyReleaseQwerty(PhysicalKey.Backspace, RawInputModifiers.None);
        Assert.Equal(1, model.MaskedLength);
    });

    /// <summary>
    /// The mask is derived from a length, never from the password — so there is nothing in the
    /// visual tree that could be read back, by an automation peer or by anything else.
    /// </summary>
    [Fact]
    public Task The_control_shows_dots_and_never_the_characters() => HeadlessSession.On(() =>
    {
        using var fixture = new TempVault();
        fixture.RememberSelf();

        using var session = new AppVaultSession(CheapKeyDerivation.Policy, new ManualClock(AppClock.Start));
        using var model = new UnlockViewModel(session, fixture.Home, new FakeVaultFilePicker(), () => { });

        var window = Show(model);

        window.KeyTextInput("s");
        window.KeyTextInput("e");
        window.KeyTextInput("c");

        var password = Password(window);

        Assert.Equal("•••", password.Editor!.Drawn);
        Assert.DoesNotContain('s', password.Editor.Drawn);
    });

    [Fact]
    public Task The_create_form_takes_focus_when_it_opens_and_gives_it_back_on_cancel() => HeadlessSession.On(() =>
    {
        using var fixture = new TempVault();
        fixture.RememberSelf();

        var picker = new FakeVaultFilePicker { NewPath = Path.Combine(fixture.Home, "created.kdbx") };
        using var session = new AppVaultSession(CheapKeyDerivation.Policy, new ManualClock(AppClock.Start));
        using var model = new UnlockViewModel(session, fixture.Home, picker, () => { });

        var window = Show(model);
        model.StartCreateAsync().GetAwaiter().GetResult();
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();

        Assert.True(Field(window, "NewPassword").IsKeyboardFocusWithin);
        window.KeyTextInput("a");
        Assert.Equal(1, model.NewMaskedLength);

        model.CancelCreateAsync().GetAwaiter().GetResult();
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();

        Assert.True(Password(window).IsKeyboardFocusWithin);
    });

    [Fact]
    public Task Where_quick_unlock_is_offered_the_password_has_the_keyboard_and_Return_on_it_empty_asks_Touch_ID() => HeadlessSession.On(async () =>
    {
        using var fixture = new TempVault();
        fixture.RememberSelf();
        var keys = new FakeQuickUnlockKeys(MachineQuickUnlock.TouchIdName);
        using var session = new AppVaultSession(CheapKeyDerivation.Policy, new ManualClock(AppClock.Start), home: fixture.Home, quickUnlock: keys);

        using (var first = new UnlockViewModel(session, fixture.Home, new FakeVaultFilePicker(), () => { }))
        {
            foreach (var c in TempVault.Password)
            {
                first.Type(c);
            }

            await first.UnlockAsync();
        }

        session.Lock(VaultLockReason.Manual);
        var landed = 0;
        using var model = new UnlockViewModel(session, fixture.Home, new FakeVaultFilePicker(), () => landed++, lockedBy: VaultLockReason.Manual);
        var window = Show(model);

        Assert.True(model.LeadsWithQuickUnlock);
        Assert.True(Password(window).IsKeyboardFocusWithin, "the password should have the keyboard, with Touch ID at its end");

        window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
        window.KeyReleaseQwerty(PhysicalKey.Enter, RawInputModifiers.None);

        Eventually.Holds(() => { Avalonia.Threading.Dispatcher.UIThread.RunJobs(); return landed == 1; }, TimeSpan.FromSeconds(10), "Return on the empty password did not ask Touch ID");
        Assert.Equal(2, keys.Asked);
        Assert.True(session.IsUnlocked);
    });

    private static MaskedInput Field(Window window, string name) =>
        window.GetVisualDescendants().OfType<MaskedInput>().Single(input => input.Name == name);

    // By name, not Single(): the two create fields are in the tree too, even with the form hidden.
    private static MaskedInput Password(Window window) =>
        window.GetVisualDescendants().OfType<MaskedInput>().Single(input => input.Name == "Password");

    private static Window Show(UnlockViewModel model)
    {
        var window = new Window { Content = new UnlockView { DataContext = model } };
        window.Show();

        // Focus is posted at Background priority, so drain the jobs first, as the real window does.
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        return window;
    }
}
