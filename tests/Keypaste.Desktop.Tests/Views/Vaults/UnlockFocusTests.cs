using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using Keypaste.Core.HardwareKeys;
using Keypaste.Core.Tests;
using Keypaste.Core.Tests.HardwareKeys;
using Keypaste.Desktop.Controls;
using Keypaste.Desktop.Platform;
using Keypaste.Desktop.Session;
using Keypaste.Desktop.Tests.Rendering;
using Keypaste.Desktop.Tests.Session;
using Keypaste.Desktop.ViewModels.Vaults;
using Keypaste.Desktop.Views.Shell;
using Keypaste.Desktop.Views.Vaults;
using Xunit;

namespace Keypaste.Desktop.Tests.Views.Vaults;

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
    /// With nothing selected and no KeePass file found there is no vault to unlock: the screen is the create form, and only its two
    /// new-password fields show, the first holding the keyboard.
    /// </summary>
    [Fact]
    public Task With_no_vault_selected_the_screen_is_the_create_form_and_only_its_password_fields_show() => HeadlessSession.On(() =>
    {
        using var fixture = new TempVault();
        using var session = new AppVaultSession(CheapKeyDerivation.Policy, new ManualClock(AppClock.Start));
        using var model = new UnlockViewModel(session, fixture.Home, new FakeVaultFilePicker(), () => { });

        var window = Show(model);

        Assert.False(model.HasSelection);
        Assert.True(model.IsCreating);
        Assert.Equal(FirstRunStep.Form, model.FirstRun?.Step);
        Assert.Equal(
            ["NewPassword", "ConfirmPassword"],
            window.GetVisualDescendants().OfType<MaskedInput>().Where(field => field.IsEffectivelyVisible).Select(field => field.Name));
        Eventually.Holds(() => { WindowInput.Drain(); return window.GetVisualDescendants().OfType<MaskedInput>().Single(field => field.Name == "NewPassword").IsKeyboardFocusWithin; }, TimeSpan.FromSeconds(5), "the first new-password field never took the keyboard");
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
        session.TurnedOnEarlier(fixture.Path_);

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

    /// <summary>
    /// While an unlock runs, here a YubiKey waiting for its touch, the password takes no typing: its field is disabled, so its editor gives
    /// up the keyboard and draws no caret, a key pressed then neither adds to what was typed nor loses it, and the field takes the keyboard
    /// back once the wait ends.
    /// </summary>
    [Fact]
    public Task The_password_takes_no_typing_while_an_unlock_runs_and_keeps_what_was_typed() => HeadlessSession.On(async () =>
    {
        using var home = new TempHome();
        var secret = Convert.FromHexString("3c1d5e7f90a2b4c6d8e0f1325476980badcfe102");
        var path = Path.Combine(home.Path, "keyed.kdbx");

        using (var key = new HardwareKey(new SoftwareYubiKey(secret), 2))
        using (var created = ClaimedVault.CreateWith(path, TempVault.Password, null, key))
        {
            created.Save();
        }

        var device = new SoftwareYubiKey(secret) { NeverTouched = true };
        using var session = new AppVaultSession(CheapKeyDerivation.Policy, new ManualClock(AppClock.Start), home: home.Path, hardwareKeys: device);
        using var model = new UnlockViewModel(session, home.Path, new FakeVaultFilePicker(), () => { }, UiThread.Post);
        Assert.True(model.Offer(path));
        model.UseHardwareKeyCommand.Press();
        var window = Show(model);
        window.Activate();
        WindowInput.Drain();
        var password = Password(window);
        window.KeyTextInput("a");
        window.KeyTextInput("b");
        Assert.Equal(2, model.MaskedLength);
        Assert.True(password.Editor!.HasCaret, "the password drew no caret while it took typing");

        var unlocking = model.UnlockAsync();
        Eventually.Holds(() => { WindowInput.Drain(); return model.IsWaitingForTouch; }, TimeSpan.FromSeconds(10), "the unlock never waited for a touch");

        var slot = window.GetVisualDescendants().OfType<Button>().Single(button => button.Name == "HardwareKeySlot");
        Assert.False(slot.IsEffectivelyEnabled);
        Assert.False(slot.IsHitTestVisible);
        var face = slot.GetVisualDescendants().OfType<ContentPresenter>().Single(part => part.Name == "PART_ContentPresenter");
        Assert.Equal(0, face.BoxShadow.Count);

        // The field around the editor is what goes disabled, as the form binds it; the editor gives up the keyboard with it and draws its dots alone.
        Assert.False(password.IsEffectivelyEnabled, "the password took typing while the unlock ran");
        Assert.False(password.Editor.IsKeyboardFocusWithin, "the editor kept the keyboard inside its disabled field");
        Assert.False(password.Editor.HasCaret, "the editor drew its caret inside its disabled field");
        Assert.Equal("••", password.Editor.Drawn);
        window.KeyTextInput("c");
        WindowInput.Drain();
        Assert.Equal(2, model.MaskedLength);

        model.CancelTouchCommand.Press();
        await unlocking;
        Eventually.Holds(() => { WindowInput.Drain(); return password.IsKeyboardFocusWithin; }, TimeSpan.FromSeconds(5), "the password never took the keyboard back after the wait");
    });

    /// <summary>A refused unlock gives the password the keyboard back, which it gave up while the unlock ran, so the person types again without reaching for it.</summary>
    [Fact]
    public Task After_a_refused_unlock_the_password_has_the_keyboard_again() => HeadlessSession.On(() =>
    {
        using var fixture = new TempVault();
        fixture.RememberSelf();

        using var session = new AppVaultSession(CheapKeyDerivation.Policy, new ManualClock(AppClock.Start));
        using var model = new UnlockViewModel(session, fixture.Home, new FakeVaultFilePicker(), () => { }, UiThread.Post);
        var window = Show(model);
        var password = Password(window);
        Assert.True(password.IsKeyboardFocusWithin);

        window.KeyTextInput("x");
        window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
        window.KeyReleaseQwerty(PhysicalKey.Enter, RawInputModifiers.None);
        Eventually.Holds(() => { WindowInput.Drain(); return model.IsPasswordRefused && !model.Busy; }, TimeSpan.FromSeconds(10), "the wrong password was never refused");

        Eventually.Holds(() => { WindowInput.Drain(); return password.IsKeyboardFocusWithin; }, TimeSpan.FromSeconds(5), "the password did not take the keyboard back after the refusal");
        window.KeyTextInput("y");
        Assert.Equal(1, model.MaskedLength);
    });

    /// <summary>A sheet over the lock keeps the keyboard however often the form asks for it, and the password has it once the sheet closes.</summary>
    [Fact]
    public Task A_sheet_over_the_lock_keeps_the_keyboard_until_it_closes() => HeadlessSession.On(() =>
    {
        using var fixture = new TempVault();
        fixture.RememberSelf();
        using var session = new AppVaultSession(CheapKeyDerivation.Policy, new ManualClock(AppClock.Start));
        using var model = new UnlockViewModel(session, fixture.Home, new FakeVaultFilePicker(), () => { });
        var inSheet = new TextBox();
        var sheet = new Border { Classes = { "backdrop" }, Child = inSheet };
        var window = new Window { Content = new Panel { Children = { new UnlockView { DataContext = model }, sheet } } };
        window.Show();
        inSheet.Focus();
        WindowInput.Drain();
        window.GetVisualDescendants().OfType<UnlockForm>().Single().FocusForm();
        WindowInput.Drain();

        WindowInput.Type(window, "ab");
        Assert.Equal(("ab", 0), (inSheet.Text, model.MaskedLength));

        sheet.IsVisible = false;
        WindowInput.Drain();
        WindowInput.Type(window, "a");
        Assert.Equal(1, model.MaskedLength);
        window.Close();
    });

    /// <summary>A form that came to ask for another field while a prompt was in front gives that field the keyboard once the person comes to the lock, the prompt still open.</summary>
    [Fact]
    public Task A_field_asked_for_behind_a_prompt_has_the_keyboard_once_the_person_comes_to_the_lock() => HeadlessSession.On(() =>
    {
        using var fixture = new TempVault();
        fixture.RememberSelf();
        var picker = new FakeVaultFilePicker { NewPath = Path.Combine(fixture.Home, "created.kdbx") };
        using var session = new AppVaultSession(CheapKeyDerivation.Policy, new ManualClock(AppClock.Start));
        using var model = new UnlockViewModel(session, fixture.Home, picker, () => { });
        var prompt = new Window();
        var window = new MainWindow { AppWindows = () => [prompt] };
        window.FindControl<ContentControl>("Root")!.Content = new UnlockView { DataContext = model };
        window.Show();
        WindowInput.Drain();
        prompt.Show();
        prompt.Activate();
        WindowInput.Deactivate(window);

        model.StartCreateAsync().GetAwaiter().GetResult();
        WindowInput.Deactivate(prompt);
        Assert.False(Field(window, "NewPassword").IsKeyboardFocusWithin);

        WindowInput.ActivateFromAnotherApp(window);
        Assert.True(prompt.IsVisible);
        Assert.True(Field(window, "NewPassword").IsKeyboardFocusWithin);
        prompt.Close();
        window.Close();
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
