using System.Diagnostics;
using Avalonia;
using Avalonia.Animation;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.VisualTree;
using Keypaste.Core.Ownership;
using Keypaste.Core.Tests;
using Keypaste.Desktop.Controls;
using Keypaste.Desktop.Session;
using Keypaste.Desktop.Tests.Rendering;
using Keypaste.Desktop.Tests.Session;
using Keypaste.Desktop.ViewModels;
using Keypaste.Desktop.Views;
using Xunit;

namespace Keypaste.Desktop.Tests.Views;

/// <summary>
/// How the unlock screen draws: each vault's tile in its hue with no accent per row, the form's one filled Unlock in its shape
/// whether or not it can be pressed, a wrong password's shake, the browser's request as a small card, the welcome's headline
/// and list, and the screen cross-fading out as the window takes its place.
/// </summary>
[Trait("Level", "UI")]
public sealed class UnlockScreenDrawnTests
{
    [Fact]
    public Task Each_vault_row_draws_its_tile_in_its_hue_and_a_muted_lock_never_the_accent() => HeadlessSession.On(() =>
    {
        using var fixture = new TempVault();
        fixture.RememberSelf();
        using var session = new AppVaultSession(CheapKeyDerivation.Policy, new ManualClock(AppClock.Start));
        using var model = new UnlockViewModel(session, fixture.Home, new FakeVaultFilePicker(), () => { });
        var window = Show(model);

        var list = Named<ListBox>(window, "RecentList");
        var tile = list.GetVisualDescendants().OfType<Monogram>().Single();
        Assert.Equal(model.Recent[0].Hue, tile.Id);
        Assert.Equal(ItemMark.Vault, tile.Mark);

        var lockIcon = list.GetVisualDescendants().OfType<KpIcon>().Single(icon => icon.Icon == "lock");
        Assert.Equal(ColorOf("KpTextMuted"), ((ISolidColorBrush)lockIcon.Foreground!).Color);
    });

    [Fact]
    public Task The_form_heads_with_the_chosen_vaults_tile_in_its_hue_its_title_and_where_its_file_is() => HeadlessSession.On(() =>
    {
        using var fixture = new TempVault();
        fixture.RememberSelf();
        using var session = new AppVaultSession(CheapKeyDerivation.Policy, new ManualClock(AppClock.Start));
        using var model = new UnlockViewModel(session, fixture.Home, new FakeVaultFilePicker(), () => { });
        var window = Show(model);

        var tile = Named<Monogram>(window, "VaultTile");
        Assert.Equal(model.SelectedHue, tile.Id);
        Assert.Equal(64, tile.Bounds.Height);
        Assert.Equal(model.Recent[0].Hue, model.SelectedHue);

        var place = Named<TextBlock>(window, "UnlockFile");
        Assert.Equal($"{Path.GetFileName(fixture.Path_)} · {Path.GetFileName(Path.GetDirectoryName(fixture.Path_))}", place.Text);
    });

    [Fact]
    public Task Unlock_is_the_forms_one_filled_button_as_tall_as_the_field_and_keeps_its_fill_and_corners_while_it_waits_for_a_password() => HeadlessSession.On(() =>
    {
        using var fixture = new TempVault();
        fixture.RememberSelf();
        using var session = new AppVaultSession(CheapKeyDerivation.Policy, new ManualClock(AppClock.Start));
        using var model = new UnlockViewModel(session, fixture.Home, new FakeVaultFilePicker(), () => { });
        var window = Show(model);
        var unlock = Named<Button>(window, "Unlock");
        var face = unlock.GetVisualDescendants().OfType<ContentPresenter>().Single(part => part.Name == "PART_ContentPresenter");

        Assert.False(unlock.IsEffectivelyEnabled);
        Assert.Equal(Named<MaskedInput>(window, "Password").Bounds.Height, unlock.Bounds.Height);
        Assert.Equal(ColorOf("AccentButtonBackground"), ((ISolidColorBrush)face.Background!).Color);
        Assert.Equal(ColorOf("AccentButtonForeground"), ((ISolidColorBrush)face.Foreground!).Color);
        var waiting = face.CornerRadius;

        model.Type('x');
        WindowInput.Drain();
        Assert.True(unlock.IsEffectivelyEnabled);
        Assert.Equal(waiting, face.CornerRadius);
        Assert.Equal(1, unlock.Opacity);
        AccentElements.AssertOne(window, unlock, "the unlock form");
    });

    [Fact]
    public Task A_wrong_password_shakes_the_field_sideways_twice_then_holds_it_still_and_says_so_under_it() => HeadlessSession.On(async () =>
    {
        using var fixture = new TempVault();
        fixture.RememberSelf();
        using var session = new AppVaultSession(CheapKeyDerivation.Policy, new ManualClock(AppClock.Start));
        using var model = new UnlockViewModel(session, fixture.Home, new FakeVaultFilePicker(), () => { });
        var window = Show(model);
        Named<UnlockForm>(window, "Form").ReducesMotion = false;
        var password = Named<MaskedInput>(window, "Password");
        List<Action<TimeSpan>> waiting = [];
        UnlockForm.RequestFrame = (_, frame) => waiting.Add(frame);

        try
        {
            model.Type('x');
            await model.UnlockAsync();
            WindowInput.Drain();

            var shake = UnlockForm.RefusedShake;
            Assert.Equal(TimeSpan.FromMilliseconds(300), shake.Duration);
            Assert.Equal([0, -1, 1, -1, 1, 0], shake.Stops.Select(stop => Math.Sign(stop.Offset)));

            // The test hands out each frame at the time it names: at each stop's cue the field is at that stop, moved only sideways, and after the last it rests.
            foreach (var (cue, offset) in shake.Stops)
            {
                var due = waiting.ToList();
                waiting.Clear();
                Assert.NotEmpty(due);
                due.ForEach(frame => frame(shake.Duration * cue));
                WindowInput.Drain();
                Assert.Equal((offset, 0d), (password.RenderTransform!.Value.M31, password.RenderTransform.Value.M32));
            }

            Assert.Empty(waiting);
        }
        finally
        {
            UnlockForm.RequestFrame = (window, frame) => window.RequestAnimationFrame(frame);
        }

        Assert.Contains("refused", password.Classes);
        var message = window.GetVisualDescendants().OfType<TextBlock>().Single(text => text.Name == "PasswordMessage");
        Assert.True(message.IsEffectivelyVisible);
        Assert.True(message.TranslatePoint(default, window)!.Value.Y > password.TranslatePoint(default, window)!.Value.Y);
    });

    [Fact]
    public Task Under_reduced_motion_a_wrong_password_moves_nothing() => HeadlessSession.On(async () =>
    {
        using var fixture = new TempVault();
        fixture.RememberSelf();
        using var session = new AppVaultSession(CheapKeyDerivation.Policy, new ManualClock(AppClock.Start));
        using var model = new UnlockViewModel(session, fixture.Home, new FakeVaultFilePicker(), () => { });
        var window = Show(model);
        Named<UnlockForm>(window, "Form").ReducesMotion = true;
        var password = Named<MaskedInput>(window, "Password");

        model.Type('x');
        await model.UnlockAsync();

        for (var watch = Stopwatch.StartNew(); watch.ElapsedMilliseconds < 500;)
        {
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            WindowInput.Drain();
            Assert.Equal(0, password.RenderTransform?.Value.M31 ?? 0);
            Thread.Sleep(5);
        }

        Assert.Contains("refused", password.Classes);
    });

    [Fact]
    public Task Windows_Hello_sits_at_the_end_of_the_password_field_it_stands_in_for() => HeadlessSession.On(async () =>
    {
        using var fixture = new TempVault();
        fixture.RememberSelf();
        using var session = new AppVaultSession(CheapKeyDerivation.Policy, new ManualClock(AppClock.Start), home: fixture.Home, quickUnlock: new FakeQuickUnlockKeys());

        using (var first = new UnlockViewModel(session, fixture.Home, new FakeVaultFilePicker(), () => { }))
        {
            foreach (var c in TempVault.Password)
            {
                first.Type(c);
            }

            await first.UnlockAsync();
        }

        session.Lock(VaultLockReason.Manual);
        using var model = new UnlockViewModel(session, fixture.Home, new FakeVaultFilePicker(), () => { }, lockedBy: VaultLockReason.Manual);
        var window = Show(model);

        var password = Named<MaskedInput>(window, "Password");
        var quick = Named<Button>(window, "QuickUnlock");
        Assert.True(password.IsEffectivelyVisible);
        Assert.True(quick.IsEffectivelyVisible);
        Assert.Equal("Unlock with Windows Hello", AutomationProperties.GetName(quick));

        var field = new Rect(password.TranslatePoint(default, window)!.Value, password.Bounds.Size);
        var button = new Rect(quick.TranslatePoint(default, window)!.Value, quick.Bounds.Size);
        Assert.True(field.Contains(button), "the quick unlock is not inside the password field");
        Assert.True(button.Right > field.Right - 12, "the quick unlock is not at the field's end");
    });

    [Fact]
    public Task Waiting_to_unlock_lists_each_request_above_the_form_and_an_asleep_field_takes_nothing_until_Unlock_is_pressed_T7() => HeadlessSession.On(() =>
    {
        using var fixture = new TempVault();
        fixture.RememberSelf();
        var clock = new ManualClock(AppClock.Start);
        using var session = new AppVaultSession(CheapKeyDerivation.Policy, clock);
        using var model = new UnlockViewModel(session, fixture.Home, new FakeVaultFilePicker(), () => { });
        var woken = 0;
        model.Woken += (_, _) => woken++;
        var window = Show(model);
        var waiting = new WaitingToUnlock(clock);
        var vault = VaultIdentity.Of(fixture.Home, model.SelectedPath!);
        waiting.TryAdd(UnlockWaitKind.Agent, "claude-code", vault, "a value", out _);
        waiting.TryAdd(UnlockWaitKind.Agent, "elsewhere", VaultIdentity.Of(fixture.Home, Path.Combine(fixture.Home, "other.kdbx")), "a value", out _);
        clock.Advance(TimeSpan.FromSeconds(3));

        model.ShowWaiting(waiting.Waiting, clock.GetUtcNow());
        model.Sleep();
        WindowInput.Drain();

        var list = Named<Border>(window, "WaitingList");
        var password = Named<MaskedInput>(window, "Password");
        var wake = Named<Button>(window, "Wake");
        Assert.True(list.IsEffectivelyVisible);
        Assert.True(list.TranslatePoint(default, window)!.Value.Y < password.TranslatePoint(default, window)!.Value.Y, "the list is not above the form");
        var row = Assert.Single(model.Waiting);
        Assert.Equal(("claude-code", "a value", "0:42"), (row.Requester, row.Asked, row.TimeLeft));
        Assert.False(password.IsEffectivelyEnabled, "an asleep field can be typed in");
        Assert.False(password.IsFocused, "an asleep field holds the keyboard");
        Assert.False(model.AsksQuickUnlockAtOnce);
        Assert.False(Named<Button>(window, "Unlock").IsEffectivelyVisible);

        wake.Command!.Execute(null);
        WindowInput.Drain();

        Assert.Equal(1, woken);
        Assert.False(model.IsAsleep);
        Assert.True(password.IsEffectivelyEnabled);
        Assert.False(wake.IsEffectivelyVisible);
    });

    [Fact]
    public Task A_screen_with_a_password_begun_does_not_fall_asleep() => HeadlessSession.On(() =>
    {
        using var fixture = new TempVault();
        fixture.RememberSelf();
        using var session = new AppVaultSession(CheapKeyDerivation.Policy, new ManualClock(AppClock.Start));
        using var model = new UnlockViewModel(session, fixture.Home, new FakeVaultFilePicker(), () => { });
        Show(model);

        model.Type('h');
        model.Sleep();

        Assert.False(model.IsAsleep);
    });

    [Fact]
    public Task The_welcome_has_a_headline_and_lists_KeePassXCs_databases_as_rows_with_a_tile_and_a_chevron() => HeadlessSession.On(() =>
    {
        using var home = new TempHome();
        using var files = new TempHome();
        var vault = Path.Combine(files.Path, "work.kdbx");
        using (var created = ClaimedVault.Create(vault, TempVault.Password))
        {
            created.Save();
        }

        var ini = Path.Combine(files.Path, "keepassxc.ini");
        File.WriteAllText(ini, $"[General]\nLastDatabases={vault.Replace(@"\", @"\\", StringComparison.Ordinal)}\n");
        using var session = new AppVaultSession(CheapKeyDerivation.Policy, new ManualClock(AppClock.Start), home: home.Path);
        using var model = new UnlockViewModel(session, home.Path, new FakeVaultFilePicker(), () => { }, keePassXcConfigs: () => [ini]);
        var window = Show(model);

        var headline = Named<TextBlock>(window, "WelcomeHeadline");
        Assert.Equal("Welcome to keypaste", headline.Text);
        Assert.Equal(1, AutomationProperties.GetHeadingLevel(headline));

        var list = Named<ListBox>(window, "KeePassXcList");
        var row = list.GetVisualDescendants().OfType<ListBoxItem>().Single();
        Assert.Equal(model.KeePassXc[0].Hue, row.GetVisualDescendants().OfType<Monogram>().Single().Id);
        Assert.Contains(row.GetVisualDescendants().OfType<KpIcon>(), icon => icon.Icon == "chevron-right");
        Assert.Contains(row.GetVisualDescendants().OfType<TextBlock>(), text => text.Text == model.KeePassXc[0].Place);
    });

    [Fact]
    public Task Leaving_the_unlock_screen_fades_it_out_over_the_window_in_220_ms_taking_no_input_until_it_is_let_go() => HeadlessSession.On(() =>
    {
        using var fixture = new TempVault();
        fixture.RememberSelf();
        using var session = new AppVaultSession(CheapKeyDerivation.Policy, new ManualClock(AppClock.Start));
        using var model = new UnlockViewModel(session, fixture.Home, new FakeVaultFilePicker(), () => { });
        var window = Show(model);
        var root = window.FindControl<ContentControl>("Root")!;
        var screen = (UnlockView)root.Content!;
        MainWindow.CrossFadesUnlock = true;

        try
        {
            root.Content = new Border();
        }
        finally
        {
            MainWindow.CrossFadesUnlock = false;
        }

        WindowInput.Drain();

        var leaving = window.FindControl<ContentControl>("Leaving")!;
        Assert.Same(screen, leaving.Content);
        Assert.False(leaving.IsHitTestVisible);
        Assert.False(leaving.IsEnabled);
        var fade = Assert.Single(leaving.Transitions!.OfType<DoubleTransition>());
        Assert.Equal(Visual.OpacityProperty, fade.Property);
        Assert.Equal(TimeSpan.FromMilliseconds(220), fade.Duration);

        // The next screen change, such as a lock right after the unlock, lets go of the screen still fading.
        root.Content = new Border();
        WindowInput.Drain();
        Assert.Null(leaving.Content);
    });

    [Fact]
    public Task The_chosen_vault_row_stays_highlighted_after_a_click_and_an_arrow_press() => HeadlessSession.On(() =>
    {
        using var fixture = new TempVault();
        var other = Path.Combine(fixture.Home, "other.kdbx");
        File.Copy(fixture.Path_, other);
        Core.Recent.RecentVaults.Save(
            Core.Audit.KeypasteHome.RecentPath(fixture.Home),
            [new Core.Recent.RecentVault(fixture.Path_, DateTimeOffset.UtcNow), new Core.Recent.RecentVault(other, DateTimeOffset.UtcNow.AddDays(-1))]);
        using var session = new AppVaultSession(CheapKeyDerivation.Policy, new ManualClock(AppClock.Start));
        using var model = new UnlockViewModel(session, fixture.Home, new FakeVaultFilePicker(), () => { });
        var window = Show(model);
        var list = Named<ListBox>(window, "RecentList");
        var rows = model.Recent.ToList();

        WindowInput.Tap(window, Row(list, 1));
        Assert.Equal(other, model.SelectedPath);
        Assert.Same(rows[1], list.SelectedItem);
        Assert.True(Row(list, 1).IsSelected, "the clicked row lost its highlight");

        window.KeyPressQwerty(PhysicalKey.ArrowUp, RawInputModifiers.None);
        window.KeyReleaseQwerty(PhysicalKey.ArrowUp, RawInputModifiers.None);
        WindowInput.Drain();
        Assert.Equal(fixture.Path_, model.SelectedPath);
        Assert.Same(rows[0], list.SelectedItem);
        Assert.True(Row(list, 0).IsSelected, "the row the arrow moved to is not highlighted");
        Assert.Equal(rows, model.Recent);
    });

    [Fact]
    public Task Each_vault_row_draws_the_vault_mark_as_the_form_and_the_welcome_do() => HeadlessSession.On(() =>
    {
        using var fixture = new TempVault();
        fixture.RememberSelf();
        using var session = new AppVaultSession(CheapKeyDerivation.Policy, new ManualClock(AppClock.Start));
        using var model = new UnlockViewModel(session, fixture.Home, new FakeVaultFilePicker(), () => { });
        var window = Show(model);

        Assert.Equal(ItemMark.Vault, Named<ListBox>(window, "RecentList").GetVisualDescendants().OfType<Monogram>().Single().Mark);
        Assert.Equal(ItemMark.Vault, Named<Monogram>(window, "VaultTile").Mark);
    });

    [Fact]
    public Task The_password_fields_focus_ring_follows_its_corners_and_is_its_one_ring() => HeadlessSession.On(() =>
    {
        using var fixture = new TempVault();
        fixture.RememberSelf();
        using var session = new AppVaultSession(CheapKeyDerivation.Policy, new ManualClock(AppClock.Start));
        using var model = new UnlockViewModel(session, fixture.Home, new FakeVaultFilePicker(), () => { });
        var window = Show(model);
        var password = Named<MaskedInput>(window, "Password");
        Assert.True(password.IsFocused);

        var frame = password.GetVisualDescendants().OfType<Border>().Single(border => border.Name == "Frame");
        var ring = password.GetVisualDescendants().OfType<Border>().Single(border => border.Name == "FocusRing");
        Assert.True(ring.IsEffectivelyVisible);
        Assert.Equal(new CornerRadius(frame.CornerRadius.TopLeft + 2), ring.CornerRadius);
        Assert.Equal(new Thickness(-2), ring.Margin);
        Assert.Equal(0, frame.BoxShadow.Count);

        Named<Button>(window, "ChooseKeyfile").Focus();
        WindowInput.Drain();
        Assert.False(ring.IsEffectivelyVisible);
    });

    [Fact]
    public Task Return_asks_Windows_Hello_only_with_nothing_typed_and_no_key_file_or_YubiKey_chosen() => HeadlessSession.On(async () =>
    {
        using var fixture = new TempVault();
        fixture.RememberSelf();
        var keys = new FakeQuickUnlockKeys();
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
        var keyfile = Path.Combine(fixture.Home, "chosen.keyx");
        File.WriteAllText(keyfile, "chosen");
        using var model = new UnlockViewModel(session, fixture.Home, new FakeVaultFilePicker { KeyfilePath = keyfile }, () => { }, lockedBy: VaultLockReason.Manual);
        var window = Show(model);
        var quick = Named<Button>(window, "QuickUnlock");
        var unlock = Named<Button>(window, "Unlock");

        // Return outside the field asks it too, rather than pressing an Unlock that has nothing to try.
        Assert.True(model.ReturnAsksQuickUnlock);
        Assert.True(quick.IsDefault);
        Assert.False(unlock.IsDefault);

        model.Type('x');
        WindowInput.Drain();
        Assert.False(model.ReturnAsksQuickUnlock);
        Assert.False(quick.IsDefault);
        Assert.True(unlock.IsDefault);
        model.ClearPassword();

        await model.ChooseKeyfileCommand.ExecuteAsync(null);
        WindowInput.Drain();
        Assert.False(model.ReturnAsksQuickUnlock);
        Assert.True(unlock.IsDefault);

        var asked = keys.Asked;
        window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
        window.KeyReleaseQwerty(PhysicalKey.Enter, RawInputModifiers.None);
        Assert.True(SpinWait.SpinUntil(() => { WindowInput.Drain(); return model.HasMessage; }, TimeSpan.FromSeconds(10)), "Return with a key file did not try it");
        Assert.Equal(asked, keys.Asked);
    });

    private static ListBoxItem Row(ListBox list, int index) => (ListBoxItem)list.ContainerFromIndex(index)!;

    private static Color ColorOf(string key)
    {
        var app = Application.Current!;
        return ((ISolidColorBrush)app.FindResource(app.ActualThemeVariant, key)!).Color;
    }

    private static T Named<T>(Window window, string name)
        where T : Control =>
        window.GetVisualDescendants().OfType<T>().Single(control => control.Name == name);

    private static MainWindow Show(UnlockViewModel model)
    {
        var window = new MainWindow();
        window.FindControl<ContentControl>("Root")!.Content = new UnlockView { DataContext = model };
        window.Show();
        WindowInput.Drain();
        return window;
    }
}
