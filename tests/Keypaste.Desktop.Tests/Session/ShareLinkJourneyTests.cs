using System.Buffers.Text;
using System.Security.Cryptography;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Controls.Presenters;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Keypaste.Core;
using Keypaste.Core.Home;
using Keypaste.Core.Online;
using Keypaste.Core.Tests;
using Keypaste.Desktop.Controls;
using Keypaste.Desktop.Preferences;
using Keypaste.Desktop.Presentation;
using Keypaste.Desktop.Session;
using Keypaste.Desktop.Tests.Controls;
using Keypaste.Desktop.Tests.Rendering;
using Keypaste.Desktop.Tests.ViewModels.Items;
using Keypaste.Desktop.ViewModels.Items;
using Keypaste.Desktop.ViewModels.Security;
using Keypaste.Desktop.ViewModels.Shell;
using Keypaste.Desktop.ViewModels.Vaults;
using Keypaste.Desktop.Views.Shell;
using Keypaste.Desktop.Views.Vaults;
using Xunit;
using static Keypaste.Desktop.Tests.Session.JourneyDriver;

namespace Keypaste.Desktop.Tests.Session;

/// <summary>
/// A person's path through share links in the window, against a fake share service: Share by the star makes a link of the
/// whole item in one step and keeps it on screen until the sheet closes, sealed with a passphrase only where one was generated or typed; a link handed to keypaste says how often it opens
/// before a view is spent, then opens in its sheet, each field copied by a press, added to a vault or to an item's field and
/// undone; closing, a lock or a quit asks first while the link will not open again; one made elsewhere asks first; and one
/// handed while every vault is locked waits for the unlock.
/// </summary>
[Collection(nameof(ProcessHomeAccount))]
[Trait("Level", "UI")]
public sealed class ShareLinkJourneyTests : IDisposable
{
    private static readonly EntryName _example = new(string.Empty, "example");

    private readonly TempVault _fixture = new();
    private readonly ManualClock _clock = new(AppClock.Start);
    private readonly FakeShareServer _server;
    private readonly AppVaultSession _session;
    private readonly Clipboard.FakeClipboard _clipboard = new();

    public ShareLinkJourneyTests()
    {
        _server = new FakeShareServer { Now = _clock.GetUtcNow() };
        _session = new AppVaultSession(CheapKeyDerivation.Policy, _clock, home: _fixture.Home);
        using var master = TempVault.Secret(TempVault.Password);
        Assert.Equal(UnlockOutcome.Opened, _session.TryUnlock(_fixture.Path_, master.Value));
        TestAccount.SignIn(_fixture.Home);
    }

    public void Dispose()
    {
        _session.Dispose();
        _server.Dispose();
        _fixture.Dispose();
    }

    private static readonly SharePayload _sam = new(
        "Sam's bank",
        [new ShareField("username", "sam@acme.dev", FieldType.Text), new ShareField("password", "the-shared-password", FieldType.Secret), new ShareField("Recovery codes", "1111 2222", FieldType.Secret)],
        AppClock.Start);

    /// <summary>A share someone else made, held by the fake service as the real one holds it, and its link.</summary>
    /// <param name="payload">What it holds.</param>
    /// <param name="views">How many times it opens.</param>
    /// <param name="sender">The id of the account that made it, which the service names, or null for one made without an account.</param>
    /// <param name="passphrase">The passphrase required to open the link, empty for none.</param>
    private string Plant(SharePayload payload, int views = 1, string? sender = null, ReadOnlySpan<char> passphrase = default)
    {
        var sealedShare = ShareCrypto.Seal(payload, passphrase);
        var id = Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(16));
        _server.Shares[id] = new FakeShareServer.Share(sealedShare.Envelope, views, _server.Now.AddDays(1), new string('0', 64), sender);
        return ShareLink.Format(ShareEndpoint.Default, id, sealedShare.Key);
    }

    private static HandedLink Handed(string link)
    {
        Assert.True(HandedLink.TryParse("keypaste://share?link=" + Uri.EscapeDataString(link), out var handed));
        return handed;
    }

    private (ShellViewModel Shell, Window Window) Open() => Open(new Window(), (window, view) => window.Content = view);

    private (ShellViewModel Shell, Window Window) Open(Window window, Action<Window, ShellView> hold)
    {
        var shell = new ShellViewModel(_session, _fixture.Home, authority: null, clipboard: _clipboard, clock: _clock) { ShareTransport = _server };
        (window.Width, window.Height) = (1280, 800);
        hold(window, new ShellView { DataContext = shell });
        window.Show();
        WindowInput.Drain();
        return (shell, window);
    }

    private static bool Shows(Window window, string name) =>
        window.GetVisualDescendants().OfType<Control>().Any(control => control.Name == name && control.IsEffectivelyVisible);

    private static T Visible<T>(Window window, string name)
        where T : Control =>
        window.GetVisualDescendants().OfType<T>().First(control => control.Name == name && control.IsEffectivelyVisible);

    private VaultEntry? Find(string title) => _session.Unlocked!.ReadEntries().FirstOrDefault(entry => entry.GroupPath.Length == 0 && entry.Title == title);

    [Fact]
    public Task Share_by_the_star_makes_a_link_of_the_whole_item_in_one_step() => HeadlessSession.On(async () =>
    {
        var (shell, window) = Open();
        using var _ = shell;
        shell.Current = Navigation.Destinations.Of(Navigation.DestinationKind.Entries);
        WindowInput.Drain();
        var entries = Assert.IsType<EntriesViewModel>(shell.Content);
        entries.Selected = entries.Rows.Single(row => row.Title == "example");
        WindowInput.Drain();

        Press(window, Visible<Button>(window, "ShareItem"));
        await Until(() => Shows(window, "CreateLink"));

        Assert.True(Visible<RadioButton>(window, "ShareWholeItem").IsChecked);
        Press(window, Visible<Button>(window, "CreateLink"));
        await Until(() => Shows(window, "SharedLink"));

        // The link alone opens it, and the sheet says so and offers nothing of a passphrase.
        Assert.False(Shows(window, "SharedPassphrase"));
        Assert.False(Shows(window, "CopySharedPassphrase"));
        Assert.Equal("Anyone with the link can open it. Copy it now, keypaste can't show it again.", Visible<TextBlock>(window, "WhoOpensIt").Text);
        Assert.Contains(File.ReadAllLines(KeypasteHome.AuditPath(_fixture.Home)), line => line.Contains("\"method\":\"share-created\"", StringComparison.Ordinal) && line.Contains("\"actor\":\"person\"", StringComparison.Ordinal));
        Assert.True(ShareAddress.TryRead(_clipboard.Content!, out var address));
        var opened = await new ShareOpener(new ShareClient(_server, ShareEndpoint.Default)).OpenAsync(address, ReadOnlyMemory<char>.Empty, null, CancellationToken.None);
        Assert.Contains(opened.Payload!.Fields, field => field is { Name: "password", Value: TempVault.ExamplePassword, Protected: true });
        window.Close();
    });

    /// <summary>
    /// 201: the sheet offers the whole item or one field, chosen from its menu, under one line on who can open it. Choosing a field
    /// chooses One field, and the link then carries that field and nothing else of the item.
    /// </summary>
    [Fact]
    public Task Share_offers_the_whole_item_or_one_field_and_a_field_s_link_carries_only_it() => HeadlessSession.On(async () =>
    {
        _session.Unlocked!.AddEntry(new VaultEntry { Title = "two fields", Username = "maya", Password = "the-one-not-shared" });
        _session.Unlocked.Save();
        var (shell, window) = Open();
        using var _ = shell;
        shell.Current = Navigation.Destinations.Of(Navigation.DestinationKind.Entries);
        WindowInput.Drain();
        var entries = Assert.IsType<EntriesViewModel>(shell.Content);
        entries.Selected = entries.Rows.Single(row => row.Title == "two fields");
        WindowInput.Drain();
        Press(window, Visible<Button>(window, "ShareItem"));
        await Until(() => Shows(window, "CreateLink"));

        var words = Visible<Keypaste.Desktop.Controls.SheetBox>(window, "ShareDialog").GetVisualDescendants().OfType<TextBlock>().Where(text => text.IsEffectivelyVisible).Select(text => text.Text).ToList();
        Assert.Contains("Anyone with the link can open it.", words);
        var whole = Visible<RadioButton>(window, "ShareWholeItem");
        var one = Visible<RadioButton>(window, "ShareOneField");
        Assert.Equal(new[] { true, false }, new[] { whole.IsChecked == true, one.IsChecked == true });

        // The one field it would carry shows before it is chosen, and showing it chooses nothing.
        var field = Visible<ComboBox>(window, "ShareField");
        Assert.Equal("password", Assert.IsType<ShareFieldChoice>(field.SelectedItem).Name);
        Assert.True(shell.Share!.IsWholeItem);
        field.SelectedItem = field.Items.OfType<ShareFieldChoice>().Single(choice => choice.Name == "username");
        WindowInput.Drain();
        Assert.Equal(new[] { false, true }, new[] { whole.IsChecked == true, one.IsChecked == true });

        Press(window, Visible<Button>(window, "CreateLink"));
        await Until(() => Shows(window, "SharedLink"));
        Assert.True(ShareLink.TryParse(_clipboard.Content!, out var id, out var key));
        Assert.True(ShareCrypto.TryOpen(_server.Shares[id].Envelope, key, [], out var payload, out var _));
        Assert.Equal("username", Assert.Single(payload.Fields).Name);
        window.Close();
    });

    /// <summary>
    /// A passphrase is generated or typed on the form, hidden there until its eye is pressed. The link then opens with it and not
    /// without it, and the passphrase is in no log, notice, request or automation text, and gone once the sheet closes.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public Task A_passphrase_chosen_on_the_form_seals_the_link_and_shows_nowhere_unasked(bool typed) => HeadlessSession.On(async () =>
    {
        const string own = "my own passphrase, twenty-odd";
        var (shell, window) = Open();
        using var _ = shell;
        shell.OpenShare(_example);
        await Until(() => Shows(window, "CreateLink"));
        var share = shell.Share!;
        var choice = Visible<ComboBox>(window, "PassphraseChoice");
        Assert.Equal(["None", "Generate one", "Type your own…"], choice.Items.OfType<SharePassphraseChoice>().Select(offered => offered.Words));
        Assert.Same(SharePassphraseChoice.None, choice.SelectedItem);
        Assert.False(Shows(window, "GeneratedPassphrase") || Shows(window, "TypedPassphrase"));

        // From the keyboard: down to Generate one, and once more to Type your own.
        choice.Focus(NavigationMethod.Tab);
        WindowInput.Drain();
        Key(window, PhysicalKey.ArrowDown, RawInputModifiers.None);
        Assert.True(share.GeneratesPassphrase);
        Assert.Equal("Anyone with the link and the passphrase can open it.", Visible<TextBlock>(window, "WhoOpensIt").Text);

        if (typed)
        {
            Key(window, PhysicalKey.ArrowDown, RawInputModifiers.None);
            WindowInput.Drain();
            Assert.Equal(0, share.Passphrase.MaskedLength);
            Assert.True(Visible<MaskedInput>(window, "TypedPassphrase").IsKeyboardFocusWithin);
            WindowInput.Type(window, own[..19]);
            Assert.Equal("Use at least 20 characters.", Visible<TextBlock>(window, "PassphraseRule").Text);
            Assert.False(Visible<Button>(window, "CreateLink").IsEffectivelyEnabled);
            WindowInput.Enter(window);
            Assert.Empty(_server.Shares);
            WindowInput.Type(window, own[19..]);
            Assert.False(Shows(window, "PassphraseRule"));
        }
        else
        {
            Assert.False(Visible<RevealedValue>(window, "GeneratedPassphrase").IsRevealed);
            Press(window, Visible<RevealButton>(window, "RevealGeneratedPassphrase"));
            Assert.True(Visible<RevealedValue>(window, "GeneratedPassphrase").IsRevealed);
        }

        var passphrase = share.Passphrase.Compose();
        Assert.Equal(typed ? own : passphrase, passphrase);
        Assert.True(typed || passphrase.Split('.').Length == 6);
        Unsaid();

        Press(window, Visible<Button>(window, "CreateLink"));
        await Until(() => Shows(window, "SharedLink"));
        var link = _clipboard.Content!;
        Assert.Equal("Anyone with the link and the passphrase can open it. Copy both now, keypaste can't show them again.", Visible<TextBlock>(window, "WhoOpensIt").Text);
        Assert.False(Visible<RevealedValue>(window, "SharedPassphrase").IsRevealed);
        Assert.Equal(passphrase, share.MadePassphrase.Compose());
        Unsaid();
        Assert.DoesNotContain(passphrase, link, StringComparison.Ordinal);
        Press(window, Visible<Button>(window, "CopySharedPassphrase"));
        await Until(() => _clipboard.Content == passphrase);
        Unsaid();

        // Another choice on a form left open is wiped with it too.
        share.PassphraseChoice = SharePassphraseChoice.Generated;

        WindowInput.Escape(window);
        Assert.False(shell.HasShare);
        Assert.True(share.Passphrase.IsZeroed && share.MadePassphrase.IsZeroed, "a passphrase outlived the sheet");

        // Opened as whoever got it does: the link alone and a wrong passphrase open nothing, and the right one does, for the one view.
        Assert.True(ShareLink.TryParse(link, out var id, out var key));
        var envelope = _server.Shares[id].Envelope;
        Assert.False(ShareCrypto.TryOpen(envelope, key, [], out var unsealed, out var refusal));
        Assert.Null(unsealed);
        Assert.Contains("passphrase", refusal, StringComparison.Ordinal);
        Assert.False(ShareCrypto.TryOpen(envelope, key, passphrase[..^1] + "?", out unsealed, out string _));
        Assert.Null(unsealed);
        Assert.True(ShareAddress.TryRead(link, out var address));
        var opened = await new ShareOpener(new ShareClient(_server, ShareEndpoint.Default)).OpenAsync(address, passphrase.ToCharArray(), null, CancellationToken.None);
        Assert.Contains(opened.Payload!.Fields, field => field is { Name: "password", Value: TempVault.ExamplePassword });
        window.Close();

        void Unsaid()
        {
            WindowInput.Drain();
            AutomationSurface.AssertNothingExposes(window, passphrase);
            Assert.DoesNotContain(AutomationNames(window), name => name.Contains(passphrase, StringComparison.Ordinal));
            Assert.DoesNotContain(window.GetVisualDescendants().OfType<TextBlock>(), text => text.Text?.Contains(passphrase, StringComparison.Ordinal) == true);
            Assert.DoesNotContain(shell.Toasts.Shown, toast => toast.Message.Contains(passphrase, StringComparison.Ordinal));
            Assert.DoesNotContain(passphrase, _server.Transcript, StringComparison.Ordinal);
            var log = KeypasteHome.AuditPath(_fixture.Home);
            Assert.DoesNotContain(File.Exists(log) ? File.ReadAllLines(log) : [], line => line.Contains(passphrase, StringComparison.Ordinal));
        }
    });

    /// <summary>
    /// A made link opens the item by itself, so it is kept as the passphrase beside it is: a screen reader is told its name and never the link,
    /// and a selection of it goes on the clipboard that clears itself. It stays in the clear while the passphrase shows and another window is in front.
    /// </summary>
    [Fact]
    public Task The_made_link_is_copied_and_announced_as_a_secret() => HeadlessSession.On(async () =>
    {
        // The app's own window, whose hidden live text is what a screen reader is told.
        var (shell, window) = Open(new MainWindow(), (window, view) => window.FindControl<ContentControl>("Root")!.Content = view);
        using var _ = shell;
        shell.OpenShare(_example);
        await Until(() => Shows(window, "CreateLink"));
        shell.Share!.PassphraseChoice = SharePassphraseChoice.Generated;
        WindowInput.Drain();
        Press(window, Visible<Button>(window, "CreateLink"));
        await Until(() => Shows(window, "SharedLink"));
        var link = _clipboard.Content!;
        Assert.True(ShareLink.TryParse(link, out var id, out var key));
        var drawn = Visible<Control>(window, "SharedLink");
        Unsaid();
        var frame = DrawnFrame.Capture(window);
        Assert.True(frame.Shows("https://share.keypaste.com/", TextStyle.Of(Assert.IsAssignableFrom<RevealedValue>(drawn)), frame.Of(drawn, window)), "the link is not drawn");
        Assert.Equal("Share link", ControlAutomationPeer.CreatePeerForElement(drawn).GetName());

        Press(window, Visible<RevealButton>(window, "RevealSharedPassphrase"));
        Assert.True(Visible<RevealedValue>(window, "SharedPassphrase").IsRevealed);
        WindowInput.Deactivate(window);
        WindowInput.Drain();
        Assert.False(Visible<RevealedValue>(window, "SharedPassphrase").IsRevealed);
        Assert.Equal(link, Assert.IsType<SelectableReveal>(drawn).Rendered);

        // By the keyboard once the link is pressed, all of it and then its first four characters.
        var command = OperatingSystem.IsMacOS() ? RawInputModifiers.Meta : RawInputModifiers.Control;
        WindowInput.Tap(window, drawn);
        Key(window, PhysicalKey.A, command);
        await Copies(link);
        Key(window, PhysicalKey.Home, command);
        for (var i = 0; i < 4; i++)
        {
            Key(window, PhysicalKey.ArrowRight, RawInputModifiers.Shift);
        }

        await Copies(link[..4]);
        Assert.Null(await window.Clipboard!.TryGetTextAsync());

        // Copy link answers in words a screen reader is told.
        Assert.Equal("Copy link", ControlAutomationPeer.CreatePeerForElement(Visible<Button>(window, "CopySharedLink")).GetName());
        var said = new List<string?>();
        var live = window.GetVisualDescendants().OfType<TextBlock>().Single(text => AutomationProperties.GetLiveSetting(text) != AutomationLiveSetting.Off);
        ControlAutomationPeer.CreatePeerForElement(live).PropertyChanged += (_, e) => said.Add(e.NewValue as string);
        Press(window, Visible<Button>(window, "CopySharedLink"));
        await Until(() => _clipboard.Content == link);
        WindowInput.Drain();
        Assert.Contains("Share link copied", said);
        Unsaid();

        WindowInput.Escape(window);
        Assert.DoesNotContain(window.GetVisualDescendants().OfType<SelectableReveal>(), value => value.Rendered == link);
        window.Close();

        async Task Copies(string expected)
        {
            _clipboard.Plant("something else");
            Key(window, PhysicalKey.C, command);
            await Until(() => _clipboard.Content == expected);
            Assert.True(_clipboard.ContentWasSetAsASecret);
        }

        void Unsaid()
        {
            AutomationSurface.AssertNothingExposes(window, key);
            AutomationSurface.AssertNothingExposes(window, id);
        }
    });

    /// <summary>The wheel over the closed Passphrase menu, which has the keyboard after a pick, keeps the choice and the passphrase it made.</summary>
    [Theory]
    [InlineData(1)]
    [InlineData(-1)]
    public Task The_wheel_over_the_Passphrase_menu_keeps_the_passphrase(int notch) => HeadlessSession.On(async () =>
    {
        var (shell, window) = Open();
        using var _ = shell;
        shell.OpenShare(_example);
        await Until(() => Shows(window, "CreateLink"));
        var share = shell.Share!;
        var menu = Visible<ComboBox>(window, "PassphraseChoice");
        WindowInput.Tap(window, menu);
        var row = menu.ContainerFromIndex(1)!;
        WindowInput.Tap(TopLevel.GetTopLevel(row)!, row);
        WindowInput.Drain();
        Assert.Same(SharePassphraseChoice.Generated, share.PassphraseChoice);
        Assert.True(menu.IsFocused && !menu.IsDropDownOpen);
        var passphrase = share.Passphrase.Compose();

        window.MouseWheel(menu.TranslatePoint(new Point(menu.Bounds.Width / 2, menu.Bounds.Height / 2), window)!.Value, new Vector(0, notch));
        WindowInput.Drain();

        Assert.Same(SharePassphraseChoice.Generated, share.PassphraseChoice);
        Assert.Equal(passphrase, share.Passphrase.Compose());
        window.Close();
    });

    /// <summary>Locking the vault wipes the passphrase beside a made link, and the one chosen for the next.</summary>
    [Fact]
    public Task A_lock_wipes_the_share_sheets_passphrases() => HeadlessSession.On(async () =>
    {
        using var server = new FakeShareServer();
        using var shell = new RenderedShell(shareTransport: server);
        server.Now = shell.Clock.GetUtcNow();
        TestAccount.SignIn(Path.GetDirectoryName(shell.Session.VaultPath!)!);
        shell.Shell.OpenShare(new EntryName(string.Empty, "github"));
        shell.Settle();
        var share = shell.Shell.Share!;
        share.PassphraseChoice = SharePassphraseChoice.Generated;
        await share.CreateCommand.PressAsync();
        Assert.True(share.IsMade, share.Error);
        share.PassphraseChoice = SharePassphraseChoice.Generated;
        Assert.True(share.MadePassphrase.HasValue && share.Passphrase.HasValue);

        shell.PressLock();

        Assert.True(share.MadePassphrase.IsZeroed && share.Passphrase.IsZeroed, "a passphrase outlived the lock");
    });

    /// <summary>A press outside the sheet loses neither what was chosen on its form nor a made link's passphrase nobody copied; its Close closes it.</summary>
    [Fact]
    public Task A_press_outside_leaves_the_sheet_and_Close_closes_it() => HeadlessSession.On(async () =>
    {
        var (shell, window) = Open();
        using var _ = shell;
        shell.OpenShare(_example);
        await Until(() => Shows(window, "CreateLink"));
        var share = shell.Share!;
        share.PassphraseChoice = SharePassphraseChoice.Generated;
        WindowInput.Drain();
        Assert.False(Shows(window, "CloseShare"));

        PressOutside(window);
        Assert.True(shell.HasShare && share.Passphrase.HasValue);

        Press(window, Visible<Button>(window, "CreateLink"));
        await Until(() => Shows(window, "SharedLink"));
        PressOutside(window);
        Assert.True(shell.HasShare && share.MadePassphrase.HasValue);

        Press(window, Visible<Button>(window, "CloseShare"));
        Assert.False(shell.HasShare);
        Assert.True(share.MadePassphrase.IsZeroed, "the passphrase outlived the sheet");
        window.Close();
    });

    private static void PressOutside(Window window)
    {
        var outside = new Point(8, window.Bounds.Height - 8);
        window.MouseDown(outside, MouseButton.Left);
        window.MouseUp(outside, MouseButton.Left);
        WindowInput.Drain();
    }

    /// <summary>After Create the link stays in the sheet as a value to copy, with what it carries, its limits and no countdown, until the sheet closes.</summary>
    [Fact]
    public Task After_Create_the_sheet_shows_the_link_until_it_closes() => HeadlessSession.On(async () =>
    {
        var (shell, window) = Open();
        using var _ = shell;
        shell.OpenShare(_example);
        await Until(() => Shows(window, "CreateLink"));

        Press(window, Visible<Button>(window, "CreateLink"));
        await Until(() => Shows(window, "SharedLink"));

        var link = _clipboard.Content!;
        Assert.Equal(link, Visible<SelectableReveal>(window, "SharedLink").Rendered);
        Assert.StartsWith("Whole item · ", Visible<TextBlock>(window, "SharedWhat").Text, StringComparison.Ordinal);
        Assert.Equal("24 hours", Visible<TextBlock>(window, "SharedExpires").Text);
        Assert.Equal("1", Visible<TextBlock>(window, "SharedViews").Text);
        Assert.False(Shows(window, "CreateLink"));
        Assert.Empty(shell.Toasts.Shown);

        // Copy puts it back on the clipboard by the rules every copy follows.
        _clipboard.Plant("something else");
        Press(window, Visible<Button>(window, "CopySharedLink"));
        await Until(() => _clipboard.Content == link);

        // Return copies it again, as the primary button does, and Escape closes the sheet, which keeps the link working.
        _clipboard.Plant("something else");
        WindowInput.Enter(window);
        await Until(() => _clipboard.Content == link);
        WindowInput.Escape(window);
        Assert.False(shell.HasShare);
        Assert.True(ShareAddress.TryRead(link, out var address));
        Assert.True(_server.Shares.ContainsKey(address.Id));
        window.Close();
    });

    [Fact]
    public Task The_made_link_is_revoked_from_Shared_links_not_the_sheet() => HeadlessSession.On(async () =>
    {
        var (shell, window) = Open();
        using var _ = shell;
        shell.OpenShare(_example);
        await Until(() => Shows(window, "CreateLink"));
        Press(window, Visible<Button>(window, "CreateLink"));
        await Until(() => Shows(window, "SharedLink"));
        Assert.True(ShareAddress.TryRead(_clipboard.Content!, out var address));

        // 201 shows the made link with Close, its copies and no Revoke; Security › Shared links revokes it (202).
        Assert.False(Shows(window, "RevokeSharedLink"));
        Press(window, Visible<Button>(window, "CloseShare"));
        Assert.False(shell.HasShare);
        Assert.True(_server.Shares.ContainsKey(address.Id));

        shell.OpenSection(SecuritySectionChoice.SharedLinks);
        await Until(() => Shows(window, "RevokeRow"));
        Press(window, Visible<Button>(window, "RevokeRow"));
        await Until(() => Shows(window, "ConfirmRevoke"));
        Press(window, Visible<Button>(window, "ConfirmRevoke"));
        await Until(() => !_server.Shares.ContainsKey(address.Id));

        var opened = await new ShareOpener(new ShareClient(_server, ShareEndpoint.Default)).OpenAsync(address, ReadOnlyMemory<char>.Empty, null, CancellationToken.None);
        Assert.Equal(ShareOpenEnd.Gone, opened.End);
        Assert.Null(opened.Payload);
        window.Close();
    });

    /// <summary>An added item's Undo that finds the item already gone says so, since the sheet that offered it has closed (D.6).</summary>
    [Fact]
    public Task An_added_items_Undo_that_cannot_put_it_back_says_so() => HeadlessSession.On(async () =>
    {
        var (shell, window) = Open();
        using var _ = shell;

        await OpenReadyAsync(shell, window, Plant(_sam));
        Press(window, Visible<Button>(window, "AddReceivedToVault"));
        await Until(() => !shell.HasReceived);
        var toast = Assert.Single(shell.Toasts.Shown, shown => shown.Message.StartsWith("Added Sam's bank to ", StringComparison.Ordinal));
        var made = Find("Sam's bank")!;
        Assert.Equal(WriteOutcome.Saved, _session.Write(vault => vault.RemoveEntry(EntryName.Of(made)) != DeletionOutcome.NothingMatched, removed => removed).Outcome);

        toast.ActCommand.Execute(null);
        WindowInput.Drain();

        Assert.Contains(shell.Toasts.Shown, shown => shown.Tone == ToastTone.Warning && shown.Message.StartsWith("That could not be undone", StringComparison.Ordinal));
        window.Close();
    });

    [Fact]
    public Task A_handed_link_opens_in_its_sheet_copies_a_field_and_adds_the_item_which_Undo_takes_back() => HeadlessSession.On(async () =>
    {
        var (shell, window) = Open();
        using var _ = shell;

        await OpenReadyAsync(shell, window, Plant(_sam));

        Assert.True(Shows(window, "ReceivedFields"));
        Assert.Equal("Sam's bank", Visible<TextBlock>(window, "ReceivedTitle").Text);
        Assert.Equal("Opened from a keypaste link. This was its last view.", Visible<TextBlock>(window, "ReceivedViewsLeft").Text);
        Assert.Equal(1, Assert.Single(_server.Opened.Values));

        // The password is masked and copied by its copy icon, as an item's is.
        var copies = window.GetVisualDescendants().OfType<Keypaste.Desktop.Controls.CopyableValue>().Where(value => value.Name == "CopyReceived").ToList();
        Assert.Equal(3, copies.Count);
        Press(window, copies[1].CopyButton!);
        await Until(() => _clipboard.Content == "the-shared-password");

        Assert.Equal("Sam's bank", shell.Received!.SharedTitle);
        Press(window, Visible<Button>(window, "AddReceivedToVault"));
        await Until(() => !shell.HasReceived);

        var made = Find("Sam's bank")!;
        Assert.Equal(("sam@acme.dev", "the-shared-password"), (made.Username, made.Password));
        Assert.Equal("1111 2222", _session.Unlocked!.ReadField(EntryName.Of(made), "Recovery codes"));

        var toast = Assert.Single(shell.Toasts.Shown, shown => shown.Message.StartsWith("Added Sam's bank to ", StringComparison.Ordinal));
        toast.ActCommand.Execute(null);
        WindowInput.Drain();
        Assert.Null(Find("Sam's bank"));
        window.Close();
    });

    /// <summary>
    /// A share is added by the Save of a sheet already open, over a link that may never open again, so Save stays on while the vault's file is
    /// read-only: it says why in the sheet, the item stays there, and it is added once the file can be written.
    /// </summary>
    [Fact]
    public Task An_opened_share_stays_in_its_sheet_while_the_vault_cant_be_written_and_is_saved_after() => HeadlessSession.On(async () =>
    {
        var (shell, window) = Open();
        using var _ = shell;
        await OpenReadyAsync(shell, window, Plant(_sam));

        using (ReadOnlyMark.Put(ReadOnlyMark.File, _session.VaultPath!))
        {
            _clock.Advance(Core.Ownership.VaultFileWatch.Poll);
            WindowInput.Drain();
            Assert.False(_session.Changes.Allowed);
            Press(window, Visible<Button>(window, "AddReceivedToVault"));
            await Until(() => Shows(window, "ReceiveError"));

            Assert.Contains("the vault file is read-only", Visible<TextBlock>(window, "ReceiveError").Text, StringComparison.Ordinal);
            Assert.DoesNotContain(_fixture.Home, Visible<TextBlock>(window, "ReceiveError").Text, StringComparison.Ordinal);
            Assert.True(shell.HasReceived);
            Assert.True(Shows(window, "ReceivedFields"));
            Assert.Equal("Sam's bank", Visible<TextBlock>(window, "ReceivedTitle").Text);
            Assert.True(Visible<Button>(window, "AddReceivedToVault").IsEffectivelyEnabled);
            Assert.Null(Find("Sam's bank"));
        }

        Press(window, Visible<Button>(window, "AddReceivedToVault"));
        await Until(() => !shell.HasReceived);

        var made = Find("Sam's bank")!;
        Assert.Equal(("sam@acme.dev", "the-shared-password"), (made.Username, made.Password));
        Assert.Equal("1111 2222", _session.Unlocked!.ReadField(EntryName.Of(made), "Recovery codes"));
        window.Close();
    });

    /// <summary>Reads the handed link, which spends nothing, then presses Open on the sheet's warning.</summary>
    private static async Task OpenReadyAsync(ShellViewModel shell, Window window, string link)
    {
        shell.TakeLink(Handed(link));
        await shell.ReceivedOpening;
        WindowInput.Drain();
        Assert.True(Shows(window, "ReceiveOpensOnce"));
        Press(window, Visible<Button>(window, "OpenReceived"));
        await Until(() => Shows(window, "ReceivedFields"));
    }

    private const string _aliceId = "a11ce000-0000-4000-8000-000000000001";

    private void Alice() => _server.Accounts[_aliceId] = new FakeShareServer.Account("alice@example.com", AppClock.Start);

    private IEnumerable<FakeShareServer.Seen> OpensSent => _server.Requests.Where(seen => seen.Method == HttpMethod.Post && seen.Uri.AbsolutePath.EndsWith("/open", StringComparison.Ordinal));

    /// <summary>
    /// Signed in, the sheet says the open names this account, which it then sends; the sender, whom the service names only
    /// with the open, is named once it opened, and the item it adds is marked as shared.
    /// </summary>
    [Fact]
    public Task Signed_in_the_sheet_says_the_open_names_you_and_names_the_sender_once_open() => HeadlessSession.On(async () =>
    {
        Alice();
        var (shell, window) = Open();
        using var _ = shell;
        shell.TakeLink(Handed(Plant(_sam, sender: _aliceId)));
        await shell.ReceivedOpening;
        WindowInput.Drain();

        Assert.False(Shows(window, "ReceiveSender"));
        Assert.Empty(shell.Received!.SenderText);
        Assert.Equal($"Opening tells them you received it as {TestAccount.Email}.", Visible<TextBlock>(window, "ReceivePrivacy").Text);

        Press(window, Visible<Button>(window, "OpenReceived"));
        await Until(() => Shows(window, "ReceivedFields"));
        Assert.Contains($"Authorization: Bearer {TestAccount.Token}", Assert.Single(OpensSent).Headers, StringComparison.Ordinal);
        Assert.Equal("From alice@example.com. This was its last view.", Visible<TextBlock>(window, "ReceivedViewsLeft").Text);

        Press(window, Visible<Button>(window, "AddReceivedToVault"));
        await Until(() => !shell.HasReceived);
        var made = Find("Sam's bank")!;
        Assert.Contains(ShareReceipt.SharedTag, _session.Unlocked!.Tags(EntryName.Of(made))!);
        Assert.StartsWith("Shared by alice@example.com on ", made.Notes, StringComparison.Ordinal);
        await Until(() => shell.SidebarRows.OfType<PlaceRow>().Any(row => row is { IsTop: true, Place: ItemPlace.Shared, Count: "1" }));
        window.Close();
    });

    /// <summary>Signed out, the sheet says the sender learns only that it was opened, and the open carries no token.</summary>
    [Fact]
    public Task Signed_out_the_sheet_says_the_sender_learns_only_that_it_was_opened() => HeadlessSession.On(async () =>
    {
        new Core.Online.AccountStore(_fixture.Home).Forget();
        var (shell, window) = Open();
        using var _ = shell;

        await OpenReadyAsync(shell, window, Plant(_sam));

        Assert.DoesNotContain("Authorization", Assert.Single(OpensSent).Headers, StringComparison.Ordinal);
        Assert.Equal(Resources.Strings.ShareOpeningTellsThemItWasOpened, shell.Received!.PrivacyText);
        window.Close();
    });

    /// <summary>A sign-in the service no longer takes opens nothing: the sheet says so and offers the sign-in, never an open without it.</summary>
    [Fact]
    public Task An_expired_sign_in_opens_nothing_and_offers_to_sign_in_again() => HeadlessSession.On(async () =>
    {
        var (shell, window) = Open();
        using var _ = shell;
        var link = Plant(_sam);
        shell.TakeLink(Handed(link));
        await shell.ReceivedOpening;
        WindowInput.Drain();
        _server.Tokens.Remove(TestAccount.Token);

        Press(window, Visible<Button>(window, "OpenReceived"));
        await Until(() => Shows(window, "ReceiveSendSignInLink"));

        Assert.Equal(Resources.Strings.ShareSignInExpired, Visible<TextBlock>(window, "ReceiveStatus").Text);
        Assert.False(Shows(window, "OpenReceived"));
        Assert.Equal(TestAccount.Email, Visible<TextBox>(window, "SignInEmail").Text);
        Assert.False(shell.Received!.OpenCommand.CanExecute(null));
        Assert.Same(shell.Received.SignIn!.SendCommand, shell.Received.ConfirmCommand);
        Assert.Single(OpensSent);
        Assert.Empty(_server.Opened);
        Assert.True(ShareAddress.TryRead(link, out var address));
        Assert.Equal(1, _server.Shares[address.Id].ViewsLeft);
        window.Close();
    });

    /// <summary>A service that names no sender leaves the sender's line out, and the link opens as before.</summary>
    [Fact]
    public Task A_service_that_names_no_sender_leaves_the_line_out() => HeadlessSession.On(async () =>
    {
        _server.BeforeIdentities = true;
        var (shell, window) = Open();
        using var _ = shell;

        await OpenReadyAsync(shell, window, Plant(_sam));

        Assert.Equal("Opened from a keypaste link. This was its last view.", Visible<TextBlock>(window, "ReceivedViewsLeft").Text);
        Assert.Empty(shell.Received!.SenderText);
        Press(window, Visible<Button>(window, "AddReceivedToVault"));
        await Until(() => !shell.HasReceived);
        Assert.StartsWith("Shared on ", Find("Sam's bank")!.Notes, StringComparison.Ordinal);
        window.Close();
    });

    [Fact]
    public Task A_handed_link_says_it_opens_once_before_anything_is_spent() => HeadlessSession.On(async () =>
    {
        var (shell, window) = Open();
        using var _ = shell;
        var link = Plant(_sam);

        shell.TakeLink(Handed(link));
        await shell.ReceivedOpening;
        WindowInput.Drain();

        Assert.Equal("This opens once.", Visible<TextBlock>(window, "ReceiveOpensOnce").Text);
        Assert.Equal("Expires in 24 hours.", Visible<TextBlock>(window, "ReceiveExpires").Text);
        Assert.Equal(Resources.Strings.Open, Visible<Button>(window, "OpenReceived").Content);
        Assert.Empty(_server.Opened);

        // Nothing was spent, so closing here asks nothing, and the link still opens.
        Press(window, Visible<Button>(window, "CloseReceive"));
        Assert.False(shell.HasReceived);
        Assert.True(ShareAddress.TryRead(link, out var address));
        Assert.Equal(1, _server.Shares[address.Id].ViewsLeft);
        window.Close();
    });

    [Fact]
    public Task A_link_that_opens_several_times_says_how_many_and_closes_without_asking() => HeadlessSession.On(async () =>
    {
        var (shell, window) = Open();
        using var _ = shell;

        shell.TakeLink(Handed(Plant(_sam, views: 3)));
        await shell.ReceivedOpening;
        WindowInput.Drain();
        Assert.Equal("This opens 3 more times. Opening it here uses one.", Visible<TextBlock>(window, "ReceiveOpensOnce").Text);

        Press(window, Visible<Button>(window, "OpenReceived"));
        await Until(() => Shows(window, "ReceivedFields"));
        Assert.Equal("Opened from a keypaste link. It opens 2 more times. Copy what you need or add it to a vault.", Visible<TextBlock>(window, "ReceivedViewsLeft").Text);
        Assert.False(Shows(window, "ReceivedUsedUp"));

        Press(window, Visible<Button>(window, "CloseReceived"));
        Assert.False(shell.HasReceived);
        window.Close();
    });

    /// <summary>A spent link's share says what closing loses, below the fields however many there are, until Close asks the same.</summary>
    [Theory]
    [InlineData("password", FieldType.Secret, "The link is used up. Close without saving and this login is gone.")]
    [InlineData("API_KEY", FieldType.Secret, "The link is used up. Close without saving and this item is gone.")]
    public Task A_spent_links_share_says_that_closing_without_saving_loses_it(string field, FieldType type, string warning) => HeadlessSession.On(async () =>
    {
        var (shell, window) = Open();
        using var _ = shell;
        var many = Enumerable.Range(1, 40).Select(number => new ShareField($"Field {number}", "value", FieldType.Text));
        await OpenReadyAsync(shell, window, Plant(new SharePayload("Shared", [new ShareField(field, "the-shared-value", type), .. many], AppClock.Start)));

        var said = Visible<TextBlock>(window, "ReceivedUsedUp");
        Assert.Equal(warning, said.Text);
        Assert.Null(said.FindAncestorOfType<ScrollViewer>());
        Assert.True(said.TranslatePoint(new Point(0, said.Bounds.Height), window)!.Value.Y < Visible<Button>(window, "CloseReceived").TranslatePoint(default, window)!.Value.Y);

        Press(window, Visible<Button>(window, "CloseReceived"));
        Assert.True(Shows(window, "ReceiveLeaveQuestion"));
        Assert.False(Shows(window, "ReceivedUsedUp"));

        Press(window, Visible<Button>(window, "KeepReceived"));
        Assert.True(Shows(window, "ReceivedUsedUp"));
        window.Close();
    });

    /// <summary>The ✕, Escape and Close each ask before dropping a share that will not open again; Cancel keeps it on screen.</summary>
    [Fact]
    public Task Closing_an_opened_share_asks_first() => HeadlessSession.On(async () =>
    {
        var (shell, window) = Open();
        using var _ = shell;
        await OpenReadyAsync(shell, window, Plant(_sam));

        Press(window, Visible<Button>(window, "CloseReceived"));
        Assert.True(shell.HasReceived);
        Assert.Equal("This link won't open again. Close anyway?", Visible<TextBlock>(window, "ReceiveLeaveQuestion").Text);
        Assert.Null(shell.Received!.ConfirmCommand);
        await Until(() => Visible<Button>(window, "KeepReceived").IsFocused);
        Press(window, Visible<Button>(window, "KeepReceived"));
        Assert.True(Shows(window, "ReceivedFields"));
        Assert.False(Shows(window, "ReceiveLeaveQuestion"));

        WindowInput.Escape(window);
        Assert.True(Shows(window, "ReceiveLeaveQuestion"));
        WindowInput.Escape(window);
        Assert.False(Shows(window, "ReceiveLeaveQuestion"));
        Assert.True(shell.HasReceived);

        Press(window, Visible<Button>(window, "CloseReceived"));
        Press(window, Visible<Button>(window, "LeaveReceived"));
        Assert.False(shell.HasReceived);
        window.Close();
    });

    [Fact]
    public Task A_share_added_to_the_vault_closes_without_asking() => HeadlessSession.On(async () =>
    {
        var (shell, window) = Open();
        using var _ = shell;
        await OpenReadyAsync(shell, window, Plant(_sam));

        Press(window, Visible<Button>(window, "AddReceivedToVault"));
        await Until(() => !shell.HasReceived);
        Assert.NotNull(Find("Sam's bank"));
        window.Close();
    });

    [Fact]
    public Task A_lock_while_a_share_is_open_asks_first_and_Lock_then_locks() => HeadlessSession.On(async () =>
    {
        var (shell, window) = Open();
        using var _ = shell;
        await OpenReadyAsync(shell, window, Plant(_sam));

        await shell.LockCommand.ExecuteAsync(null);
        WindowInput.Drain();
        Assert.True(_session.IsUnlocked);
        Assert.Equal("This link won't open again. Lock anyway?", Visible<TextBlock>(window, "ReceiveLeaveQuestion").Text);
        Assert.Equal(Resources.Strings.LockLabel, Visible<Button>(window, "LeaveReceived").Content);

        Press(window, Visible<Button>(window, "LeaveReceived"));
        await Until(() => !_session.IsUnlocked);
        Assert.False(shell.DropsShare);
        window.Close();
    });

    /// <summary>The link was checked, so only an envelope changed on the service gets this far; the sheet says the view went.</summary>
    [Fact]
    public Task A_share_that_will_not_decrypt_after_opening_says_its_view_was_used() => HeadlessSession.On(async () =>
    {
        var (shell, window) = Open();
        using var _ = shell;
        var link = Plant(_sam);
        Assert.True(ShareAddress.TryRead(link, out var address));
        var id = address.Id;
        var held = _server.Shares[id];
        var envelope = System.Text.Json.Nodes.JsonNode.Parse(held.Envelope)!.AsObject();
        var ct = envelope["ct"]!.GetValue<string>();
        envelope["ct"] = (ct[0] == 'A' ? "B" : "A") + ct[1..];
        _server.Shares[id] = held with { Envelope = envelope.ToJsonString() };

        shell.TakeLink(Handed(link));
        await shell.ReceivedOpening;
        WindowInput.Drain();
        Press(window, Visible<Button>(window, "OpenReceived"));
        await Until(() => shell.Received!.IsError);

        var said = Visible<TextBlock>(window, "ReceiveStatus").Text!;
        Assert.StartsWith("The share could not be decrypted", said, StringComparison.Ordinal);
        Assert.Contains("opening it used its last view, so the link won't open again", said, StringComparison.Ordinal);
        Assert.EndsWith(Resources.Strings.AskWhoeverSentItForANewLink, said, StringComparison.Ordinal);
        Assert.False(Shows(window, "OpenReceived"));

        // Nothing is on screen to lose, so closing asks nothing.
        Press(window, Visible<Button>(window, "CloseReceive"));
        Assert.False(shell.HasReceived);
        window.Close();
    });

    [Fact]
    public Task Offline_the_sheet_says_no_view_was_used_and_Try_again_reads_the_link_again() => HeadlessSession.On(async () =>
    {
        var (shell, window) = Open();
        using var _ = shell;
        _server.Unreachable = true;

        shell.TakeLink(Handed(Plant(_sam)));
        await shell.ReceivedOpening;
        WindowInput.Drain();
        Assert.Contains("could not be reached", Visible<TextBlock>(window, "ReceiveStatus").Text, StringComparison.Ordinal);
        Assert.Equal(Resources.Strings.TryAgain, Visible<Button>(window, "OpenReceived").Content);
        Assert.Empty(_server.Opened);

        _server.Unreachable = false;
        Press(window, Visible<Button>(window, "OpenReceived"));
        await Until(() => Shows(window, "ReceiveOpensOnce"));
        Assert.Empty(_server.Opened);
        window.Close();
    });

    /// <summary>A received field reads as an item's does: its label, its value, then a protected one's Reveal at the row's end, mirrored right to left; it shows once Reveal is pressed, never for the pointer resting on it.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task A_received_fields_label_comes_first_then_its_value_then_its_Reveal(bool rightToLeft) => HeadlessSession.On(async () =>
    {
        using var mirrored = rightToLeft ? PseudoLocale.RightToLeft() : null;
        var (shell, window) = Open();
        using var _ = shell;
        await OpenReadyAsync(shell, window, Plant(_sam));

        // Both corners, since a mirrored control's own origin is its right edge.
        Rect At(Visual control)
        {
            var origin = control.TranslatePoint(default, window)!.Value;
            var corner = control.TranslatePoint(new Point(control.Bounds.Width, control.Bounds.Height), window)!.Value;
            return new Rect(new Point(Math.Min(origin.X, corner.X), Math.Min(origin.Y, corner.Y)), new Point(Math.Max(origin.X, corner.X), Math.Max(origin.Y, corner.Y)));
        }

        var rows = Visible<ItemsControl>(window, "ReceivedFields").GetVisualDescendants().OfType<FieldRow>().ToList();
        Assert.Equal(3, rows.Count);

        foreach (var row in rows)
        {
            var label = At(row.GetVisualDescendants().OfType<TextBlock>().First(block => block.Name == "Label"));
            var value = At(row.GetVisualDescendants().OfType<CopyableValue>().Single());
            var columns = At(row.GetVisualDescendants().OfType<Grid>().First(grid => grid.Name == "Columns"));
            var actions = row.GetVisualDescendants().OfType<ContentPresenter>().Single(presenter => presenter.Name == "Actions")
                .GetVisualDescendants().OfType<RevealButton>().Where(reveal => reveal.IsEffectivelyVisible).Select(At).ToList();

            // Reading order runs from the label: rightward, or leftward under right to left.
            double Ahead(Rect rect) => rightToLeft ? -rect.Right : rect.Left;
            double Behind(Rect rect) => rightToLeft ? -rect.Left : rect.Right;
            Assert.True(Behind(label) <= Ahead(value) + 0.5, $"{row.Label}'s value at {value} starts before its label ends");

            foreach (var action in actions)
            {
                Assert.True(Behind(value) <= Ahead(action) + 0.5, $"{row.Label}'s Reveal at {action} starts before its value ends");
                Assert.Equal(rightToLeft ? columns.Left : columns.Right, rightToLeft ? action.Left : action.Right, 0.5);
            }
        }

        RevealButton Reveal(FieldRow row) => row.GetVisualDescendants().OfType<RevealButton>().Single(button => button.Name == "RevealReceived");
        Assert.Equal([false, true, true], rows.Select(row => Reveal(row).IsEffectivelyVisible));
        Assert.Equal("Reveal Password", AutomationProperties.GetName(Reveal(rows[1])));

        // A protected value shows by its Reveal, not by the pointer resting on it, and stays until Hide.
        var secret = rows[1].GetVisualDescendants().OfType<RevealedValue>().Single(cell => cell.IsEffectivelyVisible);
        var received = rows[1].GetVisualDescendants().OfType<CopyableValue>().Single();
        window.Activate();
        WindowInput.Hover(window, received);
        Assert.False(secret.IsRevealed, "the pointer resting on a protected row showed it");
        WindowInput.Tap(window, Reveal(rows[1]));
        Assert.True(secret.IsRevealed, "Reveal did not show the protected value");
        WindowInput.Leave(window);
        Assert.True(secret.IsRevealed, "the pointer leaving hid what Reveal showed");
        WindowInput.Tap(window, Reveal(rows[1]));
        Assert.False(secret.IsRevealed);
        window.Close();
    });

    [Fact]
    public Task A_second_link_does_not_replace_a_share_on_screen() => HeadlessSession.On(async () =>
    {
        var (shell, window) = Open();
        using var _ = shell;
        await OpenReadyAsync(shell, window, Plant(_sam));
        var second = Plant(_sam);

        shell.TakeLink(Handed(second));
        WindowInput.Drain();

        Assert.Equal("Sam's bank", Visible<TextBlock>(window, "ReceivedTitle").Text);
        Assert.Equal(Resources.Strings.CloseTheOpenShareFirst, Visible<TextBlock>(window, "ReceiveError").Text);
        Assert.True(ShareAddress.TryRead(second, out var address));
        Assert.DoesNotContain(_server.Requests, request => request.Uri.AbsolutePath.Contains(address.Id, StringComparison.Ordinal));
        window.Close();
    });

    /// <summary>Once open, the sheet offers what 203 draws: Close, and Save, named for the vault it saves to.</summary>
    [Fact]
    public Task An_opened_share_offers_Close_and_Save_to_its_vault() => HeadlessSession.On(async () =>
    {
        var (shell, window) = Open();
        using var _ = shell;
        await OpenReadyAsync(shell, window, Plant(_sam));

        Assert.True(Shows(window, "CloseReceived"));
        Assert.Equal(shell.Received!.SaveLabel, Visible<Button>(window, "AddReceivedToVault").Content);
        Assert.EndsWith(shell.Received.SaveIn!.Vault, shell.Received.SaveLabel, StringComparison.Ordinal);

        // Closing what won't open again still asks.
        Press(window, Visible<Button>(window, "CloseReceived"));
        Assert.True(Shows(window, "ReceiveLeaveQuestion"));
        Press(window, Visible<Button>(window, "LeaveReceived"));
        Assert.False(shell.HasReceived);
        window.Close();
    });

    // A link checked before the sheet was built left focus on Close (#307).
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task A_protected_link_focuses_the_passphrase_on_first_open(bool readyBeforeAttachment) => HeadlessSession.On(async () =>
    {
        var (shell, window) = Open();
        using var _ = shell;
        try
        {
            var content = window.Content;
            if (readyBeforeAttachment)
            {
                window.Content = null;
            }

            shell.TakeLink(Handed(Plant(_sam, passphrase: "correct horse battery staple now")));
            await shell.ReceivedOpening;
            var received = shell.Received;
            Assert.NotNull(received);
            Assert.True(received.IsReady);
            Assert.True(received.NeedsPassphrase);

            if (readyBeforeAttachment)
            {
                window.Content = content;
            }

            WindowInput.Drain();
            Assert.True(Shows(window, "ReceivePassphrase"));
            Assert.True(Visible<MaskedInput>(window, "ReceivePassphrase").IsKeyboardFocusWithin);
            WindowInput.Type(window, "a");
            Assert.Equal(1, received.Passphrase.MaskedLength);
        }
        finally
        {
            window.Close();
        }
    });

    /// <summary>A passphrase link keypaste 1.0.0 made still has its check in the free check, so it asks first and a wrong passphrase spends no view.</summary>
    [Fact]
    public Task A_passphrase_link_1_0_0_made_asks_for_it_before_Open_and_a_wrong_one_spends_no_view() => HeadlessSession.On(async () =>
    {
        var (shell, window) = Open();
        using var _ = shell;
        var sealedShare = ShareCrypto.Seal(_sam, "correct horse battery staple now");
        var id = Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(16));
        _server.Shares[id] = new FakeShareServer.Share(sealedShare.Envelope, 1, _server.Now.AddDays(1), new string('0', 64));

        shell.TakeLink(Handed(ShareLink.Format(ShareEndpoint.Default, id, sealedShare.Key)));
        await shell.ReceivedOpening;
        WindowInput.Drain();
        Assert.True(Shows(window, "ReceivePassphrase"));
        var received = shell.Received!;
        Assert.Equal(Resources.Strings.ThisLinkNeedsItsPassphrase, received.Status);

        foreach (var c in "wrong horse battery staple now")
        {
            ((ISecretSink)received.Passphrase).Type(c);
        }

        Press(window, Visible<Button>(window, "OpenReceived"));
        await Until(() => received.IsError);
        Assert.False(_server.Opened.ContainsKey(id));
        Assert.Empty(OpensSent);

        foreach (var c in "correct horse battery staple now")
        {
            ((ISecretSink)received.Passphrase).Type(c);
        }

        Press(window, Visible<Button>(window, "OpenReceived"));
        await Until(() => Shows(window, "ReceivedFields"));
        Assert.Equal(1, _server.Opened[id]);
        window.Close();
    });

    /// <summary>The passphrase is asked for once Open fetched the envelope, and a wrong one is tried again from it, spending no second view.</summary>
    [Fact]
    public Task A_link_with_a_passphrase_asks_for_it_after_Open_and_a_wrong_one_is_retried_without_a_second_view() => HeadlessSession.On(async () =>
    {
        var (shell, window) = Open();
        using var _ = shell;
        var sealedShare = ShareCrypto.Seal(_sam, "correct horse battery staple now");
        var id = Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(16));
        _server.Shares[id] = new FakeShareServer.Share(sealedShare.Envelope, 1, _server.Now.AddDays(1), new string('0', 64), ChecksAfterOpen: true);

        shell.TakeLink(Handed(ShareLink.Format(ShareEndpoint.Default, id, sealedShare.Key)));
        await shell.ReceivedOpening;
        WindowInput.Drain();
        Assert.False(Shows(window, "ReceivePassphrase"));
        Assert.True(Shows(window, "ReceiveOpensOnce"));

        var received = shell.Received!;
        Press(window, Visible<Button>(window, "OpenReceived"));
        await Until(() => Shows(window, "ReceivePassphrase"));
        Assert.Equal(1, _server.Opened[id]);
        Assert.Equal(Resources.Strings.ThisLinkNeedsItsPassphraseAfterOpen, received.Status);
        Assert.True(received.LosesOnClose, "closing now would lose the envelope the spent view fetched");

        foreach (var c in "wrong horse battery staple now")
        {
            ((ISecretSink)received.Passphrase).Type(c);
        }

        Press(window, Visible<Button>(window, "OpenReceived"));
        await Until(() => received.IsError);
        Assert.False(received.IsOpened);

        foreach (var c in "correct horse battery staple now")
        {
            ((ISecretSink)received.Passphrase).Type(c);
        }

        Press(window, Visible<Button>(window, "OpenReceived"));
        await Until(() => Shows(window, "ReceivedFields"));
        Assert.Equal(1, _server.Opened[id]);
        Assert.Single(OpensSent);
        window.Close();
    });

    [Fact]
    public Task A_link_made_elsewhere_asks_first_and_fetches_nothing_until_Open() => HeadlessSession.On(async () =>
    {
        var (shell, window) = Open();
        using var _ = shell;
        Assert.True(ShareLink.TryParse(Plant(_sam), out var id, out var key));
        var elsewhere = $"https://share.example.org/#{id}.{key}";

        shell.TakeLink(Handed(elsewhere));
        await shell.ReceivedOpening;
        WindowInput.Drain();

        Assert.StartsWith("This link was made on share.example.org, not keypaste.com, and keypaste fetches it from there.", Visible<TextBlock>(window, "ReceiveStatus").Text, StringComparison.Ordinal);
        Assert.DoesNotContain(_server.Requests, request => request.Uri.Host == "share.example.org");

        Press(window, Visible<Button>(window, "OpenReceived"));
        await Until(() => _server.Requests.Any(request => request.Uri.Host == "share.example.org"));
        window.Close();
    });

    /// <summary>The page hands over whatever link it was opened with, so one a newer keypaste made says what to do instead of nothing happening.</summary>
    [Fact]
    public Task A_handed_link_of_a_newer_keypaste_says_to_update_and_asks_no_service() => HeadlessSession.On(() =>
    {
        var (shell, window) = Open();
        using var _ = shell;
        Assert.True(HandedLink.TryParse(HandedLink.SharePrefix + Uri.EscapeDataString(Plant(_sam) + ".3"), out var handed));

        shell.TakeLink(handed);
        WindowInput.Drain();

        Assert.Equal("This link was made by a newer keypaste; update keypaste to open it.", Visible<TextBlock>(window, "ReceiveStatus").Text);
        Assert.Empty(_server.Requests);
        window.Close();
    });

    [Fact]
    public Task File_Open_share_link_takes_a_pasted_link() => HeadlessSession.On(async () =>
    {
        var (shell, window) = Open();
        using var _ = shell;
        var link = Plant(_sam);

        shell.OpenShareLinkCommand.Execute(null);
        WindowInput.Drain();
        Assert.True(Shows(window, "ReceiveLink"));
        Assert.Empty(_server.Requests);

        Press(window, Visible<TextBox>(window, "ReceiveLink"));
        WindowInput.Type(window, "not a link");
        Press(window, Visible<Button>(window, "OpenReceived"));
        WindowInput.Drain();
        Assert.Equal(Resources.Strings.ThatIsNotAShareLink, Visible<TextBlock>(window, "ReceiveStatus").Text);

        // One only a newer keypaste opens says so as it lands, and no service hears of it.
        Visible<TextBox>(window, "ReceiveLink").Text = link + ".3";
        WindowInput.Drain();
        Assert.Equal("This link was made by a newer keypaste; update keypaste to open it.", Visible<TextBlock>(window, "ReceiveStatus").Text);
        Assert.Empty(_server.Requests);

        // A whole link is read as it lands, which spends nothing; Open then spends the view.
        Visible<TextBox>(window, "ReceiveLink").Text = link;
        await shell.Received!.Peeking;
        await Until(() => Shows(window, "ReceiveOpensOnce"));
        Assert.Empty(_server.Opened);
        Press(window, Visible<Button>(window, "OpenReceived"));
        await Until(() => Shows(window, "ReceivedFields"));
        window.Close();
    });

    /// <summary>The link arrives while every vault is locked: the unlock screen says it waits, and the first unlock opens it.</summary>
    [Fact]
    public Task A_link_handed_while_locked_waits_for_the_unlock_then_opens() => HeadlessSession.On(async () =>
    {
        _session.Dispose();
        using var account = AppsHomeAccount.SignedIn();
        var link = Plant(_sam);
        using var lifetime = new ClassicDesktopStyleApplicationLifetime();
        ClosingTheMainWindowTests.Attach(lifetime);
        using var app = new App { KeyDerivation = CheapKeyDerivation.Policy, Preferences = new DesktopPreferences(_fixture.Home), QuickUnlockKeys = () => null, ShareTransport = _server, HandedLink = Handed(link) };
        app.Launch(lifetime);
        var main = lifetime.MainWindow!;
        main.Show();
        WindowInput.Drain();

        var unlock = Assert.IsType<UnlockViewModel>(Assert.IsType<UnlockView>(main.FindControl<ContentControl>("Root")!.Content).DataContext);
        Assert.Equal(Resources.Strings.UnlockToOpenTheShareLink, unlock.Message);
        Assert.NotNull(app.HeldLink);
        Assert.Empty(_server.Requests);

        Assert.True(unlock.Offer(_fixture.Path_));
        foreach (var c in TempVault.Password)
        {
            unlock.Type(c);
        }

        await unlock.UnlockAsync();
        await ClosingTheMainWindowTests.Until(() => main.FindControl<ContentControl>("Root")!.Content is ShellView);
        await ClosingTheMainWindowTests.Until(() => Shows(main, "ReceiveOpensOnce"));
        Assert.Null(app.HeldLink);
        Assert.Empty(_server.Opened);
    });

    /// <summary>
    /// In the app, the menus' Lock and Quit ask in the sheet first; a lock that cannot ask, such as the idle lock, drops the
    /// share and the unlock screen says so.
    /// </summary>
    [Fact]
    public Task The_menus_Lock_and_Quit_ask_first_and_a_lock_that_cannot_ask_says_the_share_is_gone() => HeadlessSession.On(async () =>
    {
        _session.Dispose();
        using var account = AppsHomeAccount.SignedIn();
        var link = Plant(_sam);
        using var lifetime = new ClassicDesktopStyleApplicationLifetime();
        ClosingTheMainWindowTests.Attach(lifetime);
        var quits = 0;
        var came = 0;
        lifetime.ShutdownRequested += (_, e) =>
        {
            quits++;
            e.Cancel = true;
        };
        using var app = new App { KeyDerivation = CheapKeyDerivation.Policy, Preferences = new DesktopPreferences(_fixture.Home), QuickUnlockKeys = () => null, ShareTransport = _server, HandedLink = Handed(link), OpenAgain = _ => { came++; return true; } };
        app.Launch(lifetime);
        var main = lifetime.MainWindow!;
        main.Show();
        WindowInput.Drain();
        var unlocking = Assert.IsType<UnlockViewModel>(Assert.IsType<UnlockView>(main.FindControl<ContentControl>("Root")!.Content).DataContext);
        Assert.True(unlocking.Offer(_fixture.Path_));
        foreach (var c in TempVault.Password)
        {
            unlocking.Type(c);
        }

        await unlocking.UnlockAsync();
        await ClosingTheMainWindowTests.Until(() => Shows(main, "ReceiveOpensOnce"));
        Press(main, Visible<Button>(main, "OpenReceived"));
        await ClosingTheMainWindowTests.Until(() => Shows(main, "ReceivedFields"));

        app.Menus!.All.Single(command => command.Header == Resources.Strings.LockLabel).Run();
        WindowInput.Drain();
        Assert.Equal("This link won't open again. Lock anyway?", Visible<TextBlock>(main, "ReceiveLeaveQuestion").Text);
        Assert.True(app.Authority!.Session.IsUnlocked);
        Press(main, Visible<Button>(main, "KeepReceived"));

        app.Menus.All.Single(command => command.Header == Resources.Strings.QuitKeypaste).Run();
        WindowInput.Drain();
        Assert.Equal("This link won't open again. Quit anyway?", Visible<TextBlock>(main, "ReceiveLeaveQuestion").Text);
        Assert.Equal(0, quits);
        Press(main, Visible<Button>(main, "KeepReceived"));

        // The icon's Lock is pressed over another app, so its question comes in front of that.
        main.Hide();
        came = 0;
        ClosingTheMainWindowTests.Item(app, AppTray.LockHeader).Command!.Press();
        WindowInput.Drain();
        Assert.True(main.IsVisible);
        Assert.Equal("This link won't open again. Lock anyway?", Visible<TextBlock>(main, "ReceiveLeaveQuestion").Text);
        Assert.Equal(1, came);
        Press(main, Visible<Button>(main, "KeepReceived"));

        await app.Vaults!.LockAllAsync(VaultLockReason.Idle);
        await ClosingTheMainWindowTests.Until(() => main.FindControl<ContentControl>("Root")!.Content is UnlockView);
        var unlock = Assert.IsType<UnlockViewModel>(Assert.IsType<UnlockView>(main.FindControl<ContentControl>("Root")!.Content).DataContext);
        Assert.Contains(Resources.Strings.ShareClosedByTheLock, unlock.Message, StringComparison.Ordinal);
    });

    /// <summary>A share opened while a quit waits for an item's save won't open again either, so the quit asks about it before it goes on.</summary>
    [Fact]
    public Task A_share_opened_while_Quit_waits_for_a_save_is_asked_about() => HeadlessSession.On(async () =>
    {
        _session.Dispose();
        using var account = AppsHomeAccount.SignedIn();
        var link = Plant(_sam);
        using var lifetime = new ClassicDesktopStyleApplicationLifetime();
        ClosingTheMainWindowTests.Attach(lifetime);
        var quits = 0;
        lifetime.ShutdownRequested += (_, e) =>
        {
            quits++;
            e.Cancel = true;
        };
        using var app = new App { KeyDerivation = CheapKeyDerivation.Policy, Preferences = new DesktopPreferences(_fixture.Home), QuickUnlockKeys = () => null, ShareTransport = _server, HandedLink = Handed(link) };
        app.Launch(lifetime);
        var main = lifetime.MainWindow!;
        main.Show();
        WindowInput.Drain();
        var unlocking = Assert.IsType<UnlockViewModel>(Assert.IsType<UnlockView>(main.FindControl<ContentControl>("Root")!.Content).DataContext);
        Assert.True(unlocking.Offer(_fixture.Path_));
        foreach (var c in TempVault.Password)
        {
            unlocking.Type(c);
        }

        await unlocking.UnlockAsync();
        await ClosingTheMainWindowTests.Until(() => Shows(main, "ReceiveOpensOnce"));
        var entries = Assert.IsType<ShellViewModel>(Assert.IsType<ShellView>(main.FindControl<ContentControl>("Root")!.Content).DataContext).EntriesInView!;
        NewItemForm.Open(entries, "typed-title");
        using var release = new ManualResetEventSlim();
        var holding = app.Authority!.Session.WritingAsync(() => release.Wait(TimeSpan.FromSeconds(30), CancellationToken.None));
        var saving = entries.ConfirmAddCommand.ExecuteAsync(null);

        app.Menus!.All.Single(command => command.Header == Resources.Strings.QuitKeypaste).Run();
        Assert.Equal(0, quits);
        Visible<Button>(main, "OpenReceived").Command!.Press();
        await Eventually.HoldsAsync(() => { Dispatcher.UIThread.RunJobs(); return Shows(main, "ReceivedFields"); }, TimeSpan.FromSeconds(10), "the share never opened");
        release.Set();
        Assert.True(await holding);
        await saving;

        await ClosingTheMainWindowTests.Until(() => Shows(main, "ReceiveLeaveQuestion") || quits > 0);
        Assert.Equal(0, quits);
        Assert.Equal("This link won't open again. Quit anyway?", Visible<TextBlock>(main, "ReceiveLeaveQuestion").Text);
    });

    /// <summary>Update now asks about a share that will not open again, as Quit does; Keep leaves the update ready, finished in nothing.</summary>
    [Fact]
    public Task Update_now_asks_about_an_open_share_first_and_keeping_it_leaves_the_update_ready() => HeadlessSession.On(async () =>
    {
        _session.Dispose();
        using var account = AppsHomeAccount.SignedIn();
        var link = Plant(_sam);
        using var lifetime = new ClassicDesktopStyleApplicationLifetime();
        ClosingTheMainWindowTests.Attach(lifetime);
        var quits = 0;
        lifetime.ShutdownRequested += (_, e) =>
        {
            quits++;
            e.Cancel = true;
        };
        using var updater = new QuitIntoUpdateTests.ReadyUpdater();
        using var app = new App { KeyDerivation = CheapKeyDerivation.Policy, Preferences = new DesktopPreferences(_fixture.Home), QuickUnlockKeys = () => null, ShareTransport = _server, HandedLink = Handed(link), UpdaterFor = (_, _) => updater };
        app.Launch(lifetime);
        var main = lifetime.MainWindow!;
        main.Show();
        WindowInput.Drain();
        var unlocking = Assert.IsType<UnlockViewModel>(Assert.IsType<UnlockView>(main.FindControl<ContentControl>("Root")!.Content).DataContext);
        Assert.True(unlocking.Offer(_fixture.Path_));
        foreach (var c in TempVault.Password)
        {
            unlocking.Type(c);
        }

        await unlocking.UnlockAsync();
        await ClosingTheMainWindowTests.Until(() => Shows(main, "ReceiveOpensOnce"));
        Press(main, Visible<Button>(main, "OpenReceived"));
        await ClosingTheMainWindowTests.Until(() => Shows(main, "ReceivedFields"));
        await app.Updates!.CheckNowCommand.ExecuteAsync(null);
        Assert.True(app.Updates.IsReady);

        await app.Updates.UpdateCommand.ExecuteAsync(null);
        WindowInput.Drain();
        Assert.Equal("This link won't open again. Quit anyway?", Visible<TextBlock>(main, "ReceiveLeaveQuestion").Text);
        Press(main, Visible<Button>(main, "KeepReceived"));

        Assert.Equal(UpdateState.Ready, app.Updates.State);
        Assert.Empty(updater.Finished);
        Assert.Equal(0, quits);
    });
}
