using System.Security.Cryptography;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.VisualTree;
using Keypaste.Core.Agents;
using Keypaste.Core.Browser;
using Keypaste.Core.Home;
using Keypaste.Core.Ownership;
using Keypaste.Core.Requests;
using Keypaste.Core.Tests;
using Keypaste.Desktop.Notifications;
using Keypaste.Desktop.Resources;
using Keypaste.Desktop.Session;
using Keypaste.Desktop.Tests.Platform;
using Keypaste.Desktop.Tests.Rendering;
using Keypaste.Desktop.ViewModels.Items;
using Keypaste.Desktop.ViewModels.Vaults;
using Keypaste.Desktop.Views.Items;
using Keypaste.Desktop.Views.Shell;
using Keypaste.Desktop.Views.Vaults;
using Xunit;

namespace Keypaste.Desktop.Tests.Session;

/// <summary>
/// What a paired browser asks of a locked vault is unlocked where every request's is: in keypaste's window while that is the one in use, on the
/// card over the browser otherwise, which gives the browser the keyboard back (THREATS.md T-7, T-69). New login needs the window, which
/// comes up over the browser without the keyboard.
/// </summary>
[Trait("Level", "UI")]
public sealed class BrowserUnlockCardTests
{
    private const int _browser = 7;

    /// <summary>Where keypaste's window is as the browser asks.</summary>
    public enum MainWindow
    {
        InUse,
        Behind,
        Hidden,
        NotStarted,
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData(MainWindow.InUse)]
    [InlineData(MainWindow.Behind)]
    [InlineData(MainWindow.Hidden)]
    [InlineData(MainWindow.NotStarted)]
    public Task A_browsers_request_is_unlocked_on_the_card_unless_the_window_is_in_use(MainWindow window) => With(window, async running =>
    {
        var token = await running.AskAsync();
        var card = running.App.UnlockCard;

        if (window == MainWindow.InUse)
        {
            Assert.Null(card);
            Assert.False(running.Form.IsAsleep);
            Assert.Equal(running.Vault, running.Form.SelectedPath);
            return;
        }

        Assert.NotNull(card);
        Assert.False(running.Main.IsActive, "the browser's request brought keypaste's window forward");
        Assert.Equal(window == MainWindow.Behind, running.Main.IsVisible);
        Assert.Contains("laptop asked to fill github.com.", Words(card));

        running.Clock.Advance(TimeSpan.FromSeconds(1));
        await Until(() => card.IsArmed);
        WindowInput.Type(card, TempVault.Password);
        WindowInput.Enter(card);
        await Until(() => running.Root is ShellView);

        Assert.Equal(UnlockWaitState.Unlocked, running.App.WaitingList!.StateOf(token));
        Assert.Null(running.App.UnlockCard);
        Assert.Equal(_browser, running.Keyboard.GivenTo);
        Assert.False(running.Main.IsActive);
        Assert.Equal(0, running.Hidden);
    });

    /// <summary>A window told it is active while the system keeps the keyboard elsewhere is not the one in use.</summary>
    [Fact]
    public Task A_window_without_the_keyboard_leaves_the_unlock_to_the_card() => With(MainWindow.InUse, async running =>
    {
        running.Keyboard.Gives = false;
        Assert.True(running.Main.IsActive);
        await running.AskAsync();
        Assert.NotNull(running.App.UnlockCard);
        running.App.UnlockCard.Close();
    });

    [Fact]
    public Task Closing_the_card_refuses_the_browsers_request() => With(MainWindow.Hidden, async running =>
    {
        var token = await running.AskAsync();
        running.App.UnlockCard!.Close();
        await Until(() => running.App.WaitingList!.StateOf(token) == UnlockWaitState.Gone);
        Assert.False(running.App.WaitingList!.HasWaiting);
    });

    /// <summary>The request was the person's own click in their paired browser, so nothing more is pressed; their no to the system is a no to it.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public Task Touch_ID_asks_at_once_on_the_card_and_its_cancel_refuses_the_request(bool allowed) => With(MainWindow.Hidden, async running =>
    {
        await Running.UnlockAsync(running.Form);
        await Until(() => running.Root is ShellView);
        await running.App.Vaults!.LockAllAsync(VaultLockReason.Manual);
        await Until(() => running.Root is UnlockView);
        using var prompt = new HeldPrompt(running.Keys);

        var token = await running.AskAsync();
        await Until(() => prompt.IsUp);
        Assert.NotNull(running.App.UnlockCard);
        prompt.Answer(allowed ? KeyOutcome.Released : KeyOutcome.Cancelled);

        await Until(() => running.App.WaitingList!.StateOf(token) == (allowed ? UnlockWaitState.Unlocked : UnlockWaitState.Gone));
        await Until(() => running.App.UnlockCard is null);
        Assert.Equal(allowed, running.App.Vaults.InView.Session.IsUnlocked);
    }, quickUnlock: true);

    /// <summary>Unlock… in the page's list names no request, so the card says which browser asked and for what, and goes with the unlock.</summary>
    [Theory]
    [InlineData(MainWindow.InUse)]
    [InlineData(MainWindow.Behind)]
    [InlineData(MainWindow.Hidden)]
    public Task Unlock_in_the_pages_list_follows_the_same_rule(MainWindow window) => With(window, async running =>
    {
        var acme = await running.AddLockedAsync();
        Assert.True(running.App.Vaults!.Pairings.Show(BrowserShow.Unlock, "acme", NewLoginPage.None, "Chrome"));
        WindowInput.Drain();

        if (window == MainWindow.InUse)
        {
            Assert.Null(running.App.UnlockCard);
            Assert.IsType<LockedVaultViewModel>(running.Shell.Content);
            return;
        }

        var card = running.App.UnlockCard!;
        Assert.Contains("Chrome asked to unlock acme.", Words(card));
        await Running.UnlockAsync(Assert.IsType<UnlockViewModel>(card.DataContext));
        await Until(() => running.App.UnlockCard is null);
        Assert.True(acme.Session.IsUnlocked);
        Assert.False(running.Main.IsActive);
        Assert.False(running.App.WaitingList!.HasWaiting);
    });

    /// <summary>New login over the browser says to click first, in the kind's own line, until the window has had the keyboard once.</summary>
    [Theory]
    [InlineData(MainWindow.Behind)]
    [InlineData(MainWindow.Hidden)]
    public Task New_login_comes_up_over_the_browser_and_asks_for_a_click(MainWindow window) => With(window, async running =>
    {
        await Running.UnlockAsync(running.Form);
        await Until(() => running.Root is ShellView);
        Assert.True(running.App.Vaults!.Pairings.Show(BrowserShow.NewLogin, "test", NewLoginPage.Of("https://github.com/login"), "Chrome"));
        await Until(() => running.Main.GetVisualDescendants().OfType<NewItemSheet>().Any(sheet => sheet.IsEffectivelyVisible));

        Assert.True(running.Main.IsVisible);
        Assert.False(running.Main.IsActive, "New login took the keyboard from the browser");
        Assert.Equal(1, running.Raised);
        var line = running.Main.GetVisualDescendants().OfType<TextBlock>().Single(text => text.Name == "NewItemClickFirst");
        DrawnFrame.AssertDrawn(running.Main);
        Assert.True(line.IsEffectivelyVisible);
        Assert.Equal(Strings.ClickHereThenType, line.Text);
        var rows = running.Main.GetVisualDescendants().OfType<ScrollViewer>().Single(part => part.Name == "NewItemRows");
        var top = rows.Bounds;

        // A press on the words themselves, as they ask, leaves the name taking what is typed.
        WindowInput.Press(running.Main, line);
        running.Main.Activate();
        WindowInput.Release(running.Main, line);
        DrawnFrame.AssertDrawn(running.Main);
        Assert.False(line.IsVisible);
        Assert.Equal(top, rows.Bounds);
        WindowInput.Type(running.Main, "typed");
        Assert.Equal("typed", Assert.IsType<EntriesViewModel>(running.Shell.Content).NewItem!.Title);

        WindowInput.Deactivate(running.Main);
        Assert.False(line.IsVisible, "the line came back as the person looked something up in another app");
    });

    [Fact]
    public Task New_login_in_a_locked_vault_goes_on_once_the_card_opens_it() => With(MainWindow.Behind, async running =>
    {
        await running.AddLockedAsync();
        Assert.True(running.App.Vaults!.Pairings.Show(BrowserShow.NewLogin, "acme", NewLoginPage.Of("https://github.com/login"), "Chrome"));
        WindowInput.Drain();
        var card = running.App.UnlockCard!;
        Assert.Contains("Chrome asked to add a login.", Words(card));
        Assert.Equal(0, running.Raised);

        await Running.UnlockAsync(Assert.IsType<UnlockViewModel>(card.DataContext));
        await Until(() => running.Shell.Content is EntriesViewModel { NewItem.AwaitsClick: true });
        Assert.Equal("https://github.com", Assert.IsType<EntriesViewModel>(running.Shell.Content).NewItem!.Url);
        Assert.Equal(1, running.Raised);
    });

    private static List<string> Words(Window card) =>
        [.. card.GetVisualDescendants().OfType<TextBlock>().Where(text => text.IsEffectivelyVisible).Select(text => text.Inlines is { Count: > 0 } runs ? runs.Text! : text.Text ?? string.Empty)];

    private static Task Until(Func<bool> condition) => ClosingTheMainWindowTests.Until(condition);

    private static Task With(MainWindow window, Func<Running, Task> test, bool quickUnlock = false) => HeadlessSession.On(async () =>
    {
        using var fixture = new TempVault();
        Assert.True(AppClaim.TryAcquire(fixture.Home, out var claim));
        using var held = claim;
        using var lifetime = new ClassicDesktopStyleApplicationLifetime();
        ClosingTheMainWindowTests.Attach(lifetime);
        var running = new Running(fixture);
        using var app = new App
        {
            KeyDerivation = CheapKeyDerivation.Policy,
            Preferences = ClosingTheMainWindowTests.Tray(fixture, stays: true),
            Claim = claim,
            Notifications = new NoSystemNotifications(),
            QuickUnlockKeys = () => quickUnlock ? running.Keys : null,
            HideApp = () => running.Hidden++,
            RaiseWithoutFocus = _ => running.Raised++,
            WindowKeyboard = running.Keyboard,
            Clock = running.Clock,
            HandedPath = window == MainWindow.NotStarted ? fixture.Path_ : null,
        };
        running.App = app;
        app.Launch(lifetime, background: window == MainWindow.Hidden, forRequest: window == MainWindow.NotStarted);
        lifetime.ShutdownRequested += (_, e) => e.Cancel = true;

        if (window is MainWindow.InUse or MainWindow.Behind)
        {
            running.Main.Show();
            running.Main.Activate();
        }

        WindowInput.Drain();

        if (window == MainWindow.Behind)
        {
            WindowInput.Deactivate(running.Main);
        }

        WindowInput.Drain();
        Assert.True(running.Form.Offer(fixture.Path_));
        await test(running);
        running.Main.Close();
    });

    private sealed class Running(TempVault fixture)
    {
        internal App App { get; set; } = null!;

        internal FakeWindowKeyboard Keyboard { get; } = new() { App = _browser };

        internal FakeQuickUnlockKeys Keys { get; } = new(MachineQuickUnlock.TouchIdName);

        internal ManualClock Clock { get; } = new();

        internal int Hidden { get; set; }

        internal int Raised { get; set; }

        internal string Vault => fixture.Path_;

        internal Window Main => App.Main!;

        internal object? Root => Main.FindControl<ContentControl>("Root")!.Content;

        internal UnlockViewModel Form => Assert.IsType<UnlockViewModel>(Assert.IsType<UnlockView>(Root).DataContext);

        internal Keypaste.Desktop.ViewModels.Shell.ShellViewModel Shell => Assert.IsType<Keypaste.Desktop.ViewModels.Shell.ShellViewModel>(Assert.IsType<ShellView>(Root).DataContext);

        /// <summary>Asks as the browser's relay does, under a pairing this home lists, and returns the token it is held under.</summary>
        internal async Task<string> AskAsync()
        {
            var home = App.Vaults!.Home;
            var key = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));

            using (var vault = ClaimedVault.Create(Path.Combine(fixture.Home, "pairs.kdbx"), TempVault.Password))
            {
                vault.Save();
                var pairings = App.Vaults.Pairings.File;
                Assert.True(pairings.TryAdd([new PairingVault(vault, edit => { edit(vault); vault.Save(); return AgentSave.Saved; })], "laptop", BrowserIdentity.ChromeWebStore, key, Clock.GetUtcNow(), out var problem), problem);
            }

            var name = BrowserUnlockEndpoint.NameFor(VaultIdentity.Of(home, Vault));
            var ask = new BrowserUnlockAsk(BrowserIdentity.ChromeWebStore.Caller, "laptop", key, "https://github.com/login", "get-logins");
            (string? Token, string Refusal) reply = default;
            await Eventually.HoldsAsync(
                async () =>
                {
                    WindowInput.Drain();
                    reply = await BrowserUnlockEndpoint.AskAsync(name, ask, Token);
                    return reply.Token is not null || reply.Refusal.Length > 0;
                },
                TimeSpan.FromSeconds(10),
                "the locked app never answered the browser");
            Assert.True(reply.Token is not null, reply.Refusal);
            WindowInput.Drain();
            return reply.Token;
        }

        /// <summary>Opens the vault in the window and lists a second one beside it, locked.</summary>
        internal async Task<OpenVault> AddLockedAsync()
        {
            var path = Path.Combine(fixture.Home, "acme.kdbx");
            File.Copy(fixture.Path_, path);
            await UnlockAsync(Form);
            await Until(() => Root is ShellView);
            return App.Vaults!.Add(path);
        }

        internal static async Task UnlockAsync(UnlockViewModel form)
        {
            foreach (var c in TempVault.Password)
            {
                form.Type(c);
            }

            await form.UnlockAsync();
            WindowInput.Drain();
        }
    }
}
