using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using Keypaste.Core;
using Keypaste.Core.Audit;
using Keypaste.Core.HardwareKeys;
using Keypaste.Core.Home;
using Keypaste.Core.Online;
using Keypaste.Core.Tests;
using Keypaste.Core.Tests.HardwareKeys;
using Keypaste.Desktop.Clipboard;
using Keypaste.Desktop.Controls;
using Keypaste.Desktop.Navigation;
using Keypaste.Desktop.Session;
using Keypaste.Desktop.Tests.Rendering;
using Keypaste.Desktop.Tests.Session;
using Keypaste.Desktop.Tests.ViewModels.Agents;
using Keypaste.Desktop.ViewModels.Agents;
using Keypaste.Desktop.ViewModels.Items;
using Keypaste.Desktop.ViewModels.Security;
using Keypaste.Desktop.ViewModels.Settings;
using Keypaste.Desktop.ViewModels.Shell;
using Keypaste.Desktop.ViewModels.Vaults;
using Keypaste.Desktop.Views.Agents;
using Keypaste.Desktop.Views.Security;
using Keypaste.Desktop.Views.Sheets;
using Keypaste.Desktop.Views.Shell;
using Keypaste.Desktop.Views.Vaults;
using Xunit;

namespace Keypaste.Desktop.Tests.Views.Shell;

/// <summary>Each toast's tone and time, each wait's moving indicator and label, and the next step of each error and empty list.</summary>
[Trait("Level", "UI")]
public sealed class SayWhatIsHappeningTests
{
    private readonly ManualClock _clock = new(AppClock.Start);

    [Theory]
    [InlineData(nameof(ToastTone.Success), "circle-check")]
    [InlineData(nameof(ToastTone.Information), "info")]
    [InlineData(nameof(ToastTone.Warning), "alert-triangle")]
    public Task A_toast_draws_its_tone(string tone, string icon) => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-toast-tone-");
        shell.Shell.ShowToast("Said.", Enum.Parse<ToastTone>(tone));
        RenderedShell.Drain();
        shell.Frame();

        var toast = shell.Window.GetVisualDescendants().OfType<ToastBox>().Single(box => box.DataContext is Toast);
        Assert.Equal(icon, toast.GetVisualDescendants().OfType<KpIcon>().Single(mark => mark.IsEffectivelyVisible && mark.Icon != "x").Icon);
    });

    [Fact]
    public void A_toast_lasts_four_seconds_and_longer_for_longer_text()
    {
        Assert.Equal(TimeSpan.FromSeconds(4), ToastStack.DurationOf("Saved."));
        Assert.True(ToastStack.DurationOf(new string('x', 200)) > TimeSpan.FromSeconds(10));
    }

    [Fact]
    public void A_toast_waits_while_held_then_has_its_whole_time_again()
    {
        using var stack = new ToastStack(_clock, action => action());
        stack.Show("Saved.", ToastTone.Success);
        var toast = Assert.Single(stack.Shown);

        toast.Hold();
        _clock.Advance(TimeSpan.FromMinutes(5));
        Assert.Single(stack.Shown);

        toast.Release();
        _clock.Advance(TimeSpan.FromSeconds(3));
        Assert.Single(stack.Shown);
        _clock.Advance(TimeSpan.FromSeconds(1));
        Assert.Empty(stack.Shown);
    }

    [Fact]
    public void A_later_toast_replaces_the_one_before_and_the_same_one_restarts()
    {
        using var stack = new ToastStack(_clock, action => action());

        stack.Show("Not saved. Try again.", ToastTone.Warning);
        stack.Show("Copied.", ToastTone.Success);
        Assert.Equal(["Copied."], stack.Shown.Select(toast => toast.Message));

        _clock.Advance(TimeSpan.FromSeconds(3));
        stack.Show("Copied.", ToastTone.Success);
        _clock.Advance(TimeSpan.FromSeconds(3));
        Assert.Single(stack.Shown);
    }

    [Fact]
    public void A_toast_said_while_a_dialog_is_up_waits_for_it_to_close()
    {
        using var stack = new ToastStack(_clock, action => action());

        stack.IsHeld = true;
        stack.Show("Imported 7 items.", ToastTone.Success);
        Assert.Empty(stack.Shown);

        stack.IsHeld = false;
        Assert.Equal(["Imported 7 items."], stack.Shown.Select(toast => toast.Message));
    }

    /// <summary>A toast at the window's foot lies where a dialog's answers are, so one showing as a dialog opens waits for it too (D.6).</summary>
    [Fact]
    public void A_toast_showing_as_a_dialog_opens_waits_for_it_to_close()
    {
        using var stack = new ToastStack(_clock, action => action());
        stack.Show("Moved to Work.", ToastTone.Success);

        stack.IsHeld = true;
        Assert.Empty(stack.Shown);

        stack.IsHeld = false;
        Assert.Equal(["Moved to Work."], stack.Shown.Select(toast => toast.Message));
    }

    /// <summary>Only a lost change waits for the window: any other report runs out and is replaced behind another app as in front of it.</summary>
    [Fact]
    public void A_toast_said_out_of_view_runs_out_and_is_replaced_as_ever()
    {
        using var stack = new ToastStack(_clock, action => action()) { IsInView = false };
        for (var saved = 1; saved <= 20; saved++)
        {
            stack.Show($"Saved keypaste set for item {saved}", ToastTone.Success);
        }

        Assert.Equal("Saved keypaste set for item 20", Assert.Single(stack.Shown).Message);
        _clock.Advance(TimeSpan.FromSeconds(4));
        Assert.Empty(stack.Shown);
    }

    /// <summary>Each lost change has its turn, and is told once its notice had its whole time in view or was answered, and not when the vault's next lock withdraws it.</summary>
    [Fact]
    public void Lost_changes_take_turns_and_are_told_only_once_read()
    {
        using var stack = new ToastStack(_clock, action => action()) { IsInView = false };
        var told = new List<string>();
        Say("one.csv", "first");
        Say("one.csv", "first");
        Say("two.csv", "second");
        Say("three.csv", "first");
        Say("four.csv", "first");
        AssertUp("one.csv");
        _clock.Advance(TimeSpan.FromMinutes(5));
        AssertUp("one.csv");

        // The vault that locks alone takes its own notice away, and the others keep their turn.
        stack.KeepReportsFrom(["first"]);
        AssertUp("one.csv");

        // Leaving the window, or a dialog over it, before the time is up leaves the notice to be read again.
        stack.IsInView = true;
        _clock.Advance(TimeSpan.FromSeconds(3));
        stack.IsInView = false;
        _clock.Advance(TimeSpan.FromMinutes(5));
        stack.IsInView = true;
        _clock.Advance(TimeSpan.FromSeconds(3));
        stack.Lost[0].Hold();
        stack.IsHeld = true;
        Assert.Empty(stack.Lost);
        _clock.Advance(TimeSpan.FromMinutes(5));
        stack.IsHeld = false;
        AssertUp("one.csv");
        Assert.Empty(told);

        // Other reports neither move it nor use up its time.
        stack.Show("Copied.", ToastTone.Success);
        _clock.Advance(TimeSpan.FromSeconds(4));
        AssertUp("three.csv");
        Assert.Equal(["one.csv"], told);
        stack.Lost[0].CloseCommand.Press();
        AssertUp("four.csv");
        stack.KeepReportsFrom([]);
        Assert.Empty(stack.Lost);
        Assert.Equal(["one.csv", "three.csv"], told);

        void Say(string file, string vault) => stack.ShowLost(new DroppedEdit(file, null, vault), file, null, () => told.Add(file));
        void AssertUp(string file) => Assert.Equal(file, Assert.Single(stack.Lost).Message);
    }

    [Fact]
    public Task Unlocking_moves_and_says_so() => HeadlessSession.On(async () =>
    {
        using var fixture = new TempVault();
        fixture.RememberSelf();
        using var key = new HeldKey(new SoftwareYubiKey(new byte[20]));
        using var session = new AppVaultSession(CheapKeyDerivation.Policy, _clock, hardwareKeys: key);
        using var model = new UnlockViewModel(session, fixture.Home, new FakeVaultFilePicker(), () => { });
        var window = new Window { Content = new UnlockView { DataContext = model } };
        window.Show();
        WindowInput.Drain();

        model.UseHardwareKeyCommand.Execute(null);
        Type(model, "not the password");
        var unlocking = model.UnlockAsync();

        AssertWaiting(window, "Unlocking…");
        Assert.False(unlocking.IsCompleted, "the unlock finished before the key answered, so the wait was never held");
        key.Answer();
        await unlocking;
    });

    [Fact]
    public Task Creating_a_vault_moves_and_says_so() => HeadlessSession.On(async () =>
    {
        using var home = new TempHome();
        using var key = new HeldKey(new SoftwareYubiKey(new byte[20]));
        using var session = new AppVaultSession(CheapKeyDerivation.Policy, _clock, hardwareKeys: key);
        var picker = new FakeVaultFilePicker { NewPath = home.FreeVaultPath };
        using var model = new UnlockViewModel(session, home.Path, picker, () => { });
        var window = new Window { Content = new UnlockView { DataContext = model } };
        window.Show();
        await model.StartCreateAsync();
        WindowInput.Drain();

        model.UseHardwareKeyCommand.Execute(null);
        foreach (var c in "a long new password")
        {
            model.TypeNew(c);
            model.TypeConfirm(c);
        }

        WindowInput.Drain();
        var creating = model.CreateAsync();

        AssertWaiting(window, "Creating vault…");
        Assert.False(creating.IsCompleted, "the vault was made before the key answered, so the wait was never held");
        key.Answer();
        await creating;
    });

    [Fact]
    public Task Changing_access_asks_in_place_of_the_form_and_waits_in_one_line_with_nothing_left_to_press() => HeadlessSession.On(async () =>
    {
        using var fixture = new TempVault();
        using var key = new HeldKey(new SoftwareYubiKey(new byte[20]));
        using var session = new AppVaultSession(CheapKeyDerivation.Policy, _clock, home: fixture.Home, hardwareKeys: key);
        using (var master = TempVault.Secret(TempVault.Password))
        {
            Assert.Equal(UnlockOutcome.Opened, session.TryUnlock(fixture.Path_, master.Value));
        }

        using var shell = new ShellViewModel(session, fixture.Home, null, clock: _clock);
        var window = new MainWindow { Width = 1280, Height = 900 };
        window.FindControl<ContentControl>("Root")!.Content = new ShellView { DataContext = shell };
        window.Show();
        try
        {
            shell.Current = Destinations.Of(DestinationKind.Settings);
            var settings = Assert.IsType<SettingsViewModel>(shell.Content);
            settings.Section = SettingsSectionChoice.ThisVault;
            var access = settings.Access;
            access.ChangeMethodCommand.Execute(UnlockMethod.HardwareKey);
            Type(access);
            access.ReviewCommand.Press();
            WindowInput.Drain();
            var confirm = window.GetVisualDescendants().OfType<Button>().Single(button => button.Name == "ConfirmAccessChange");
            var form = window.GetVisualDescendants().OfType<BoxedTable>().Single(box => box.Name == "AccessForm");
            var password = form.GetVisualDescendants().OfType<MaskedInput>().Single(field => field.Name == "CurrentPassword");
            WindowInput.Reveal(window, confirm);
            Assert.False(password.IsEffectivelyVisible);
            Assert.Equal("Add YubiKey", confirm.Content);

            // The keyboard is on Cancel, whose Escape gives the form back with no password left in it.
            Assert.Equal("CancelAccessChange", (window.FocusManager?.GetFocusedElement() as Control)?.Name);
            window.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
            WindowInput.Drain();
            Assert.False(access.IsConfirming);
            Assert.True(password.IsEffectivelyVisible);
            Assert.True(password.IsKeyboardFocusWithin);
            Assert.Equal(0, password.MaskedLength);

            access.AttachHardwareKey = true;
            Type(access);
            access.ReviewCommand.Press();
            WindowInput.Drain();
            var changing = access.ConfirmCommand.ExecuteAsync(null);
            try
            {
                await key.Asked.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
                WindowInput.Drain();
                AssertWaiting(window, "Changing…");
                Assert.True(access.Busy);
                Assert.False(form.IsEffectivelyVisible);
                Assert.False(access.ConfirmCommand.CanExecute(null));
                Assert.False(access.CancelCommand.CanExecute(null));
                Assert.False(changing.IsCompleted);
            }
            finally
            {
                key.Answer();
                await changing;
            }

            WindowInput.Drain();
            Assert.False(access.Busy);
            Assert.False(form.IsEffectivelyVisible);
        }
        finally
        {
            window.Close();
        }

        static void Type(VaultAccessViewModel access)
        {
            foreach (var c in TempVault.Password)
            {
                access.TypeCurrent(c);
            }
        }
    });

    [Fact]
    public Task Looking_for_tools_and_running_a_plan_move_and_say_so() => HeadlessSession.On(async () =>
    {
        using var fixture = new TempVault();
        using var authority = new AppAuthority(new AppVaultSession(CheapKeyDerivation.Policy, _clock, home: fixture.Home), null, () => new NobodyToAsk());
        using (var master = TempVault.Secret(TempVault.Password))
        {
            Assert.Equal(UnlockOutcome.Opened, authority.Session.TryUnlock(fixture.Path_, master.Value));
        }

        var tools = new FakeTools(Path.Combine(fixture.Home, "computer")).ClaudeCode(connected: false);
        List<Action> found = [];
        using var model = new AgentActivityViewModel(authority, fixture.Home, _clock, found.Add, tools.Connector());
        var window = new Window { Content = new AgentActivityView { DataContext = model } };
        window.Show();
        WindowInput.Drain();

        AssertWaiting(window, "Looking for AI tools on this computer…");
        await model.Looking;
        found.ForEach(each => each());
        WindowInput.Drain();

        var row = model.Rows.Single(row => row.Label == "claude-code");
        model.ConnectCommand.Press(row);
        await model.Opening;
        WindowInput.Drain();

        using var running = new ManualResetEventSlim();
        tools.Runner.HoldChanges = running;
        var run = model.Connection!.ConfirmCommand.ExecuteAsync(null);

        AssertWaiting(window, "Connecting…");
        running.Set();
        await run;
    });

    [Fact]
    public Task Making_a_link_and_checking_status_move_and_say_so() => HeadlessSession.On(async () =>
    {
        using var fixture = new TempVault();
        using (var vault = ClaimedVault.Open(fixture.Path_, TempVault.Password))
        {
            vault.AddEntry(new VaultEntry { GroupPath = "Work", Title = "github", Password = "a-value" });
            vault.Save();
        }

        using var session = new AppVaultSession(CheapKeyDerivation.Policy, _clock, home: fixture.Home);
        using (var master = TempVault.Secret(TempVault.Password))
        {
            Assert.Equal(UnlockOutcome.Opened, session.TryUnlock(fixture.Path_, master.Value));
        }

        using var clipboard = new ClipboardCountdown(new Tests.Clipboard.FakeClipboard(), _clock);
        using var server = new FakeShareServer { Now = _clock.GetUtcNow() };
        TestAccount.SignIn(fixture.Home);
        using var held = new HeldHandler(server);
        using var model = new SharingViewModel(session, clipboard, new ShareService(new ShareClient(held, ShareEndpoint.Default), _clock, fixture.Home, AuditActor.Person, () => AuditLog.TryOpen(KeypasteHome.AuditPath(fixture.Home), _clock, out var log, out _) ? log : null));
        var dialog = new Window { Content = new ShareDialogView { DataContext = model } };
        var list = new Window { Content = new StackPanel { DataContext = model, Children = { new CheckLinksButton(), new SharingView() } } };
        dialog.Show();
        list.Show();
        WindowInput.Drain();
        model.SelectedWhat = model.Candidates[0];

        held.Gate = new TaskCompletionSource();
        var button = dialog.GetVisualDescendants().OfType<Button>().Single(button => button.Name == "CreateLink");
        var width = button.Bounds.Width;
        Assert.True(width > 0);
        var creating = model.CreateCommand.ExecuteAsync(null);
        AssertWaiting(dialog, "Creating link…");
        Assert.Equal(width, button.Bounds.Width);
        held.Gate.SetResult();
        await creating;
        WindowInput.Drain();

        held.Gate = new TaskCompletionSource();
        var checking = model.RefreshCommand.ExecuteAsync(null);
        AssertWaiting(list, "Checking status…");
        held.Gate.SetResult();
        await checking;
    });

    [Fact]
    public async Task A_password_that_fails_says_so_in_one_line_naming_the_key_file_it_may_also_need()
    {
        using var fixture = new TempVault();
        fixture.RememberSelf();
        using var session = new AppVaultSession(CheapKeyDerivation.Policy, _clock, home: fixture.Home, hardwareKeys: new SoftwareYubiKey(new byte[20]));
        using var model = new UnlockViewModel(session, fixture.Home, new FakeVaultFilePicker(), () => { });

        Type(model, "not the password");
        await model.UnlockAsync();

        Assert.Equal("Wrong password or key file.", model.Message);
        Assert.True(model.UseHardwareKeyCommand.CanExecute(null));
    }

    [Fact]
    public async Task A_locked_vault_says_to_unlock_it()
    {
        using var fixture = new TempVault();
        using var session = new AppVaultSession(CheapKeyDerivation.Policy, _clock, home: fixture.Home);
        using var clipboard = new ClipboardCountdown(new Tests.Clipboard.FakeClipboard(), _clock);
        using var server = new FakeShareServer();
        using var model = new SharingViewModel(session, clipboard, new ShareService(new ShareClient(server, ShareEndpoint.Default), _clock, fixture.Home, AuditActor.Person, () => null));

        await model.CreateCommand.ExecuteAsync(null);

        Assert.Equal("The vault is locked. Unlock it, then try again.", model.Error);
    }

    [Fact]
    public Task A_search_with_no_match_offers_Clear_search() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-empty-search-");
        var entries = Assert.IsType<EntriesViewModel>(shell.Shell.Content);
        shell.Shell.Search = "nothing is called this";
        RenderedShell.Drain();
        shell.Frame();

        var buttons = shell.Window.GetVisualDescendants().OfType<Button>().Where(button => button.IsEffectivelyVisible).ToList();
        var clear = buttons.Single(button => button.Name == "ClearSearch");

        clear.Command!.Execute(null);
        Assert.Empty(shell.Shell.Search);
        Assert.Empty(entries.Search);
    });

    [Fact]
    public void An_empty_log_filter_offers_Show_all()
    {
        using var home = new TempAuditHome();
        home.Append("env/dev/STRIPE_KEY");
        var model = new LogViewModel(home.Home);
        model.Show(LogFilter.Denied);

        Assert.True(model.OffersShowAll);

        model.ShowWholeLogCommand.Press();

        Assert.Equal(LogFilter.All, model.Event.Filter);
        Assert.False(model.OffersShowAll);
        Assert.False(model.FilterEmpty);
    }

    private static void Type(UnlockViewModel model, string password)
    {
        foreach (var c in password)
        {
            model.Type(c);
        }
    }

    private static void AssertWaiting(Window window, string label)
    {
        // A control shown since the last layout pass has no template, so no label or icon, until a pass applies it, and a drain may run none.
        window.UpdateLayout();
        Assert.Contains(label, window.GetVisualDescendants().OfType<TextBlock>().Where(block => block.IsEffectivelyVisible).Select(block => block.Text));
        Assert.Contains(window.GetVisualDescendants().OfType<Control>(), mark => mark.IsEffectivelyVisible && (mark is Keypaste.Desktop.Controls.Spinner || mark is KpIcon && mark.Classes.Contains("spinning")));
    }

    /// <summary>A key that answers only once the test lets it, without asking for a touch, so a cheap unlock or create can't finish before its wait is seen (#75).</summary>
    private sealed class HeldKey(SoftwareYubiKey inner) : IChallengeResponseDevice, IDisposable
    {
        private readonly ManualResetEventSlim _answer = new();
        private readonly TaskCompletionSource _asked = new(TaskCreationOptions.RunContinuationsAsynchronously);

        internal Task Asked => _asked.Task;

        internal void Answer() => _answer.Set();

        public IReadOnlyList<HardwareKeyInfo> Find() => inner.Find();

        public byte[] Respond(int slot, byte[] challenge, Action touchNeeded, CancellationToken cancellationToken)
        {
            _asked.TrySetResult();
            Assert.True(_answer.Wait(TimeSpan.FromSeconds(30), cancellationToken), "the test never let the key answer");
            return inner.Respond(slot, challenge, touchNeeded, cancellationToken);
        }

        public void Dispose() => _answer.Dispose();
    }

    private sealed class HeldHandler(HttpMessageHandler inner) : DelegatingHandler(inner)
    {
        internal TaskCompletionSource? Gate { get; set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (Gate is { } gate)
            {
                await gate.Task.ConfigureAwait(false);
            }

            return await base.SendAsync(request, cancellationToken).ConfigureAwait(false);
        }
    }
}
