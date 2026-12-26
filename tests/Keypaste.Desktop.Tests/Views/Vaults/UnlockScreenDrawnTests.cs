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
using Keypaste.Core;
using Keypaste.Core.Home;
using Keypaste.Core.Ownership;
using Keypaste.Core.Tests;
using Keypaste.Desktop.Controls;
using Keypaste.Desktop.Session;
using Keypaste.Desktop.Tests.Rendering;
using Keypaste.Desktop.Tests.Session;
using Keypaste.Desktop.ViewModels.Vaults;
using Keypaste.Desktop.Views.Shell;
using Keypaste.Desktop.Views.Vaults;
using Xunit;

namespace Keypaste.Desktop.Tests.Views.Vaults;

/// <summary>
/// How the lock screen draws as DESIGN's full-window flow: one 400 px column on the backdrop with no panes, the lock's tile, the vault's
/// name and Locked; Touch ID or Windows Hello before the masked password; Unlock in the design's disabled look until something is typed;
/// a wrong password's danger-line, shake and one line; Unlock first while requests wait; the other vaults in Open another vault…;
/// and the screen cross-fading out as the window takes its place.
/// </summary>
[Trait("Level", "UI")]
public sealed class UnlockScreenDrawnTests
{
    [Fact]
    public Task Open_another_vault_lists_the_other_vaults_this_computer_opened_then_a_file_and_the_foot_offers_a_new_vault() => HeadlessSession.On(() =>
    {
        using var fixture = new TempVault();
        var other = Path.Combine(fixture.Home, "other.kdbx");
        File.Copy(fixture.Path_, other);
        Core.Recent.RecentVaults.Save(
            KeypasteHome.RecentPath(fixture.Home),
            [new Core.Recent.RecentVault(fixture.Path_, AppClock.Start), new Core.Recent.RecentVault(other, AppClock.Start.AddDays(-1))]);
        using var session = new AppVaultSession(CheapKeyDerivation.Policy, new ManualClock(AppClock.Start));
        using var model = new UnlockViewModel(session, fixture.Home, new FakeVaultFilePicker(), () => { });
        var window = Show(model);

        var open = Named<Button>(window, "OpenAnotherVault");
        Assert.True(open.IsEffectivelyVisible);
        var menu = (MenuFlyout)open.Flyout!;
        menu.ShowAt(open);
        WindowInput.Drain();

        var items = menu.Items.OfType<MenuItem>().ToList();
        Assert.Equal(["other", "Open a vault…"], items.Select(item => item.Header as string));
        Assert.Same(model.BrowseCommand, items[1].Command);

        // Create a vault… is offered once, in the foot beside Open another vault….
        Assert.Same(model.StartCreateCommand, Named<Button>(window, "CreateAVaultFoot").Command);

        items[0].Command!.Execute(null);
        menu.Hide();
        WindowInput.Drain();
        Assert.Equal(other, model.SelectedPath);
        Assert.Equal("other", Named<TextBlock>(window, "UnlockHeading").Text);
        Assert.Equal(fixture.Path_, Assert.Single(model.OtherVaults).Path);
    });

    [Fact]
    public Task The_lock_is_one_400_wide_column_on_the_backdrop_heading_with_the_lock_the_vaults_name_and_Locked() => HeadlessSession.On(() =>
    {
        using var fixture = new TempVault();
        fixture.RememberSelf();
        using var session = new AppVaultSession(CheapKeyDerivation.Policy, new ManualClock(AppClock.Start));
        using var model = new UnlockViewModel(session, fixture.Home, new FakeVaultFilePicker(), () => { });
        var window = Show(model);

        Assert.Null(((UnlockView)window.FindControl<ContentControl>("Root")!.Content!).Background);
        Assert.DoesNotContain(window.GetVisualDescendants().OfType<ListBox>(), list => list.IsEffectivelyVisible);
        Assert.Equal(400, Named<UnlockForm>(window, "Form").Bounds.Width);

        var tile = Named<IconTile>(window, "LockTile");
        Assert.Same(tile, Assert.Single(window.GetVisualDescendants().OfType<IconTile>(), icon => icon.IsEffectivelyVisible));
        Assert.Empty(tile.GetVisualDescendants().OfType<Image>());
        Assert.Contains("plain", tile.Classes);
        Assert.Contains(tile.GetVisualDescendants().OfType<KpIcon>(), icon => icon.Icon == "lock");
        Assert.Equal(Path.GetFileNameWithoutExtension(fixture.Path_), Named<TextBlock>(window, "UnlockHeading").Text);
        Assert.Equal("Locked", Named<TextBlock>(window, "UnlockFile").Text);
        Assert.True(Named<Button>(window, "OpenAnotherVault").IsEffectivelyVisible);
    });

    [Fact]
    public Task Unlock_waits_for_a_password_with_no_fill_dim_words_and_a_line_ring_then_is_the_one_filled_button() => HeadlessSession.On(() =>
    {
        using var fixture = new TempVault();
        fixture.RememberSelf();
        using var session = new AppVaultSession(CheapKeyDerivation.Policy, new ManualClock(AppClock.Start));
        using var model = new UnlockViewModel(session, fixture.Home, new FakeVaultFilePicker(), () => { });
        var window = Show(model);
        var unlock = Named<Button>(window, "Unlock");
        var face = unlock.GetVisualDescendants().OfType<ContentPresenter>().Single(part => part.Name == "PART_ContentPresenter");

        // DESIGN's disabled button: it stays in place with no fill, dim words and a 1 px line ring, rather than a faded accent.
        Assert.False(unlock.IsEffectivelyEnabled);
        Assert.True(unlock.IsEffectivelyVisible);
        Assert.Equal(Colors.Transparent, ((ISolidColorBrush)face.Background!).Color);
        Assert.Equal(ColorOf("KpDim"), ((ISolidColorBrush)face.Foreground!).Color);
        Assert.Equal(1, face.BoxShadow.Count);
        Assert.True(face.BoxShadow[0] is { IsInset: true, Spread: 1, Blur: 0 });
        Assert.Equal(ColorOf("KpLine"), face.BoxShadow[0].Color);
        var bounds = unlock.Bounds;

        model.Type('x');
        WindowInput.Drain();
        Assert.True(unlock.IsEffectivelyEnabled);
        Assert.Equal(bounds, unlock.Bounds);
        Assert.Equal(0, face.BoxShadow.Count);
        Assert.Equal(ColorOf("AccentButtonBackground"), ((ISolidColorBrush)face.Background!).Color);
        AccentElements.AssertOne(window, unlock, "the lock screen");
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

        Assert.Contains(":error", password.Classes);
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

        Assert.Contains(":error", password.Classes);
    });

    [Fact]
    public Task Windows_Hello_comes_first_across_the_column_and_the_masked_password_under_it() => HeadlessSession.On(async () =>
    {
        using var fixture = new TempVault();
        fixture.RememberSelf();
        using var session = new AppVaultSession(CheapKeyDerivation.Policy, new ManualClock(AppClock.Start), home: fixture.Home, quickUnlock: new FakeQuickUnlockKeys());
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
        using var model = new UnlockViewModel(session, fixture.Home, new FakeVaultFilePicker(), () => { }, lockedBy: VaultLockReason.Manual);
        var window = Show(model);

        var password = Named<MaskedInput>(window, "Password");
        var quick = Named<Button>(window, "QuickUnlock");
        Assert.True(password.IsEffectivelyVisible);
        Assert.True(quick.IsEffectivelyVisible);
        Assert.Equal("Unlock with Windows Hello", AutomationProperties.GetName(quick));
        Assert.Contains(quick.GetVisualDescendants().OfType<TextBlock>(), text => text.Text == "Use Windows Hello");

        var field = new Rect(password.TranslatePoint(default, window)!.Value, password.Bounds.Size);
        var button = new Rect(quick.TranslatePoint(default, window)!.Value, quick.Bounds.Size);
        Assert.True(button.Bottom <= field.Top, "Windows Hello is not above the password");
        Assert.Equal(field.Width, button.Width);
        // 111 draws the quick unlock as the column's wide button, 34 tall.
        Assert.Equal(34, button.Height);
        Assert.False(Named<Button>(window, "Unlock").IsEffectivelyVisible, "Unlock showed beside the Windows Hello that leads");

        // Typed, the field masks one dot per character, and no line says what Return does.
        model.Type('a');
        model.Type('b');
        WindowInput.Drain();
        Assert.Equal(2, password.MaskedLength);
        Assert.DoesNotContain(window.GetVisualDescendants().OfType<TextBlock>(), text => text.IsEffectivelyVisible && text.Text is "Return unlocks" or "Enter unlocks");
    });

    [Fact]
    public Task With_requests_waiting_Unlock_comes_first_then_what_waits_and_the_field_wakes_only_on_its_press_T7() => HeadlessSession.On(() =>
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

        var list = Named<StackPanel>(window, "WaitingList");
        var password = Named<MaskedInput>(window, "Password");
        var wake = Named<Button>(window, "Wake");
        Assert.True(list.IsEffectivelyVisible);
        Assert.True(wake.IsEffectivelyVisible);
        Assert.True(wake.TranslatePoint(default, window)!.Value.Y < list.TranslatePoint(default, window)!.Value.Y, "Unlock does not come before what waits");
        Assert.Contains(list.GetVisualDescendants().OfType<TextBlock>(), text => text.Text == "Unlocking answers none of these.");
        var row = Assert.Single(model.Waiting);
        Assert.Equal(("claude-code", "a value", "42 s"), (row.Requester, row.Asked, row.TimeLeft));
        Assert.False(password.IsEffectivelyVisible, "an asleep field shows before Unlock is pressed");
        Assert.False(password.IsKeyboardFocusWithin, "an asleep field holds the keyboard");
        Assert.False(model.AsksQuickUnlockAtOnce);
        Assert.False(Named<Button>(window, "Unlock").IsEffectivelyVisible);

        wake.Command!.Execute(null);
        WindowInput.Drain();

        Assert.Equal(1, woken);
        Assert.False(model.IsAsleep);
        Assert.True(password.IsEffectivelyVisible);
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
    public Task The_vault_screen_lists_KeePassXCs_databases_first_then_Create_and_a_database_opens_in_the_form() => HeadlessSession.On(() =>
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

        Assert.Single(window.GetVisualDescendants().OfType<BrandLockup>(), mark => mark.IsEffectivelyVisible);
        Assert.Equal(FirstRunStep.Choose, model.FirstRun!.Step);
        Assert.True(Named<Button>(window, "CreateVault").IsEffectivelyVisible);
        Assert.False(Named<Button>(window, "OpenAnotherVault").IsEffectivelyVisible, "the lock's vault menu showed on the vault screen");
        Assert.True(Named<Button>(window, "OpenAFile").IsEffectivelyVisible);
        Assert.True(Named<Button>(window, "ReadTerms").IsEffectivelyVisible);

        var list = Named<ListBox>(window, "KeePassXcList");
        var row = list.GetVisualDescendants().OfType<ListBoxItem>().Single();
        Assert.Contains(row.GetVisualDescendants().OfType<KpIcon>(), icon => icon.Icon == "chevron-right");
        Assert.Contains(row.GetVisualDescendants().OfType<TextBlock>(), text => text.Text == model.KeePassXc[0].Folder);

        WindowInput.Tap(window, row);
        Assert.Equal(vault, model.SelectedPath);
        Assert.Equal(FirstRunStep.Form, model.FirstRun.Step);
        WindowInput.Drain();
        Assert.Equal("Open a KeePass file", Named<TextBlock>(window, "OpenHeading").Text);
        Assert.True(Named<Button>(window, "Open").IsEffectivelyVisible);
        Assert.True(Named<Button>(window, "BackFromOpen").IsEffectivelyVisible);
        Assert.False(Named<Button>(window, "Unlock").IsEffectivelyVisible);
    });

    /// <summary>Each set of links the foot shows, on the lock screen and on the vault screen.</summary>
    [Fact]
    public Task The_foot_has_a_dot_between_each_two_links_it_shows_and_none_at_an_end() => HeadlessSession.On(async () =>
    {
        using var fixture = new TempVault();
        using var session = new AppVaultSession(CheapKeyDerivation.Policy, new ManualClock(AppClock.Start));
        var bare = Path.Combine(fixture.Home, "bare.kdbx");
        File.Copy(fixture.Path_, bare);

        using (var vault = ClaimedVault.Open(fixture.Path_, TempVault.Password))
        {
            vault.AddEntry(new VaultEntry { Title = "second", Password = "another-secret" });
            vault.Save();
        }

        Assert.NotEmpty(VaultBackups.List(fixture.Path_));

        using (var first = new UnlockViewModel(session, fixture.Home, new FakeVaultFilePicker(), () => { }))
        {
            var window = Show(first);
            Assert.True(first.IsCreating);
            Assert.Equal("Open a file… · Terms of use", FootOf(window));

            await first.CancelCreateAsync();
            Assert.True(first.Offer(bare));
            WindowInput.Drain();
            Assert.Equal("Terms of use", FootOf(window));

            Assert.True(first.Offer(fixture.Path_));
            WindowInput.Drain();
            Assert.Equal("Restore a backup… · Terms of use", FootOf(window));

            first.StartRestoreCommand.Execute(null);
            WindowInput.Drain();
            Assert.Equal("Terms of use", FootOf(window));

            first.CloseRestoreCommand.Execute(null);
            WindowInput.Drain();
            Assert.Equal("Restore a backup… · Terms of use", FootOf(window));
            window.Close();
        }

        fixture.RememberSelf();
        var picker = new FakeVaultFilePicker { NewPath = Path.Combine(fixture.Home, "new.kdbx") };
        using var locked = new UnlockViewModel(session, fixture.Home, picker, () => { });
        var lockScreen = Show(locked);
        Assert.Equal("Open another vault… · Create a vault… · Restore a backup…", FootOf(lockScreen));

        await locked.StartCreateAsync();
        WindowInput.Drain();
        Assert.True(locked.IsCreating);
        Assert.Equal("Open another vault… · Create a vault…", FootOf(lockScreen));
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
        var clock = new ManualClock(AppClock.Start);
        window.Clock = clock;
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

        // Held however long the runner takes until the fade's time has passed on the window's clock, then let go.
        clock.Advance(TimeSpan.FromMilliseconds(200));
        WindowInput.Drain();
        Assert.Same(screen, leaving.Content);
        clock.Advance(TimeSpan.FromMilliseconds(100));
        WindowInput.Drain();
        Assert.Null(leaving.Content);

        root.Content = new UnlockView { DataContext = model };
        WindowInput.Drain();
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
        Assert.NotNull(leaving.Content);

        // The next screen change, such as a lock right after the unlock, lets go of the screen still fading.
        root.Content = new Border();
        WindowInput.Drain();
        Assert.Null(leaving.Content);
    });

    [Fact]
    public Task A_missing_vault_chosen_in_Open_another_vault_says_so_and_offers_Locate_and_Remove_in_the_column() => HeadlessSession.On(() =>
    {
        using var fixture = new TempVault();
        var gone = Path.Combine(fixture.Home, "gone.kdbx");
        Core.Recent.RecentVaults.Save(
            KeypasteHome.RecentPath(fixture.Home),
            [new Core.Recent.RecentVault(fixture.Path_, AppClock.Start), new Core.Recent.RecentVault(gone, AppClock.Start.AddDays(-1))]);
        using var session = new AppVaultSession(CheapKeyDerivation.Policy, new ManualClock(AppClock.Start));
        using var model = new UnlockViewModel(session, fixture.Home, new FakeVaultFilePicker(), () => { });
        var window = Show(model);

        var open = Named<Button>(window, "OpenAnotherVault");
        var menu = (MenuFlyout)open.Flyout!;
        menu.ShowAt(open);
        WindowInput.Drain();
        var missing = menu.Items.OfType<MenuItem>().First();
        Assert.Equal("gone (missing)", missing.Header);
        missing.Command!.Execute(null);
        menu.Hide();
        WindowInput.Drain();

        Assert.Null(model.SelectedPath);
        Assert.True(Named<StackPanel>(window, "NoVault").IsEffectivelyVisible);
        Assert.False(Named<UnlockForm>(window, "Form").IsVisible);
        Assert.True(Named<Button>(window, "LocateMissing").IsEffectivelyVisible);
        Assert.True(Named<Button>(window, "ForgetMissing").IsEffectivelyVisible);
    });

    [Fact]
    public Task A_wrong_password_draws_danger_line_under_the_field_and_one_line_naming_the_vault() => HeadlessSession.On(async () =>
    {
        using var fixture = new TempVault();
        fixture.RememberSelf();
        using var session = new AppVaultSession(CheapKeyDerivation.Policy, new ManualClock(AppClock.Start));
        using var model = new UnlockViewModel(session, fixture.Home, new FakeVaultFilePicker(), () => { });
        var window = Show(model);
        var password = Named<MaskedInput>(window, "Password");
        Named<UnlockForm>(window, "Form").ReducesMotion = true;

        model.Type('x');
        await model.UnlockAsync();
        WindowInput.Drain();

        var frame = password.GetVisualDescendants().OfType<Border>().Single(border => border.Name == "Frame");
        Assert.Equal(Application.Current!.FindResource(Application.Current!.ActualThemeVariant, "KpDangerLine"), frame.BoxShadow);
        var message = Named<TextBlock>(window, "PasswordMessage");
        Assert.Contains("error", message.Classes);
        Assert.Equal(ColorOf("KpDanger"), ((ISolidColorBrush)message.Foreground!).Color);
        Assert.Equal(0, password.MaskedLength);

        model.Type('y');
        WindowInput.Drain();
        Assert.DoesNotContain(":error", password.Classes);
    });

    [Fact]
    public Task The_password_field_has_a_hairline_under_it_and_takes_the_edit_line_while_it_has_the_keyboard() => HeadlessSession.On(() =>
    {
        using var fixture = new TempVault();
        fixture.RememberSelf();
        using var session = new AppVaultSession(CheapKeyDerivation.Policy, new ManualClock(AppClock.Start));
        using var model = new UnlockViewModel(session, fixture.Home, new FakeVaultFilePicker(), () => { });
        var window = Show(model);
        var password = Named<MaskedInput>(window, "Password");
        Assert.True(password.IsKeyboardFocusWithin);

        // Each line is an inset shadow over no border, since Avalonia draws no shadow on a Border whose sides differ in thickness.
        var frame = password.GetVisualDescendants().OfType<Border>().Single(border => border.Name == "Frame");
        Assert.Equal(default, frame.BorderThickness);
        Assert.Equal(Application.Current!.FindResource(Application.Current!.ActualThemeVariant, "KpEditLine"), frame.BoxShadow);

        Named<Button>(window, "UseAKey").Focus();
        WindowInput.Drain();
        Assert.Equal(Application.Current!.FindResource(Application.Current!.ActualThemeVariant, "KpLineUnder"), frame.BoxShadow);
    });

    [Fact]
    public Task Return_asks_Windows_Hello_only_with_nothing_typed_and_no_key_file_or_YubiKey_chosen() => HeadlessSession.On(async () =>
    {
        using var fixture = new TempVault();
        fixture.RememberSelf();
        var keys = new FakeQuickUnlockKeys();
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
        Eventually.Holds(() => { WindowInput.Drain(); return model.HasMessage; }, TimeSpan.FromSeconds(10), "Return with a key file did not try it");
        Assert.Equal(asked, keys.Asked);
    });

    private static string FootOf(Window window) =>
        string.Concat(Named<LinkRow>(window, "LockFoot").Children.Where(part => part.IsVisible).Select(part => part is Button link ? link.Content as string : ((TextBlock)part).Text));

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
