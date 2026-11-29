using System.Buffers.Text;
using System.Security.Cryptography;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.VisualTree;
using Keypaste.App.Session;
using Keypaste.App.Tests.Rendering;
using Keypaste.App.ViewModels;
using Keypaste.App.Views;
using Keypaste.Core;
using Keypaste.Core.Ownership;
using Keypaste.Core.Sharing;
using Keypaste.Core.Tests;
using Xunit;
using static Keypaste.App.Tests.Session.JourneyDriver;

namespace Keypaste.App.Tests.Session;

/// <summary>
/// A person's path through share links in the window, against a fake share service: Share by the star makes a link of the
/// whole item in one step; a link handed to keypaste opens in its sheet, each field copied by a press, added to a vault or
/// to an item's field and undone; one made elsewhere asks first; and one handed while every vault is locked waits for the unlock.
/// </summary>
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
        _session = new AppVaultSession(_clock, home: _fixture.Home);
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
        [new ShareField("username", "sam@acme.dev"), new ShareField("password", "the-shared-password", Protected: true), new ShareField("Recovery codes", "1111 2222", Protected: true)],
        AppClock.Start);

    /// <summary>A share someone else made, held by the fake service as the real one holds it, and its link.</summary>
    private string Plant(SharePayload payload, int views = 1)
    {
        var sealedShare = ShareCrypto.Seal(payload, ReadOnlySpan<char>.Empty);
        var id = Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(16));
        _server.Shares[id] = new FakeShareServer.Share(sealedShare.Envelope, views, _server.Now.AddDays(1), new string('0', 64));
        return ShareLink.Format(ShareEndpoint.Default, id, sealedShare.Key);
    }

    private static HandedLink Handed(string link)
    {
        Assert.True(HandedLink.TryParse("keypaste://share?link=" + Uri.EscapeDataString(link), out var handed));
        return handed;
    }

    private (ShellViewModel Shell, Window Window) Open()
    {
        var shell = new ShellViewModel(_session, _fixture.Home, authority: null, clipboard: _clipboard, clock: _clock) { ShareTransport = _server };
        var window = new Window { Width = 1280, Height = 800, Content = new ShellView { DataContext = shell } };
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

        Assert.True(Visible<CheckBox>(window, "ShareWholeItem").IsChecked);
        Press(window, Visible<Button>(window, "CreateLink"));
        await Until(() => !shell.HasShare);

        Assert.True(ShareAddress.TryRead(_clipboard.Content!, out var address));
        var opened = await new ShareOpener(new ShareClient(_server, ShareEndpoint.Default)).OpenAsync(address, ReadOnlyMemory<char>.Empty, CancellationToken.None);
        Assert.Contains(opened.Payload!.Fields, field => field is { Name: "password", Value: TempVault.ExamplePassword, Protected: true });
        window.Close();
    });

    [Fact]
    public Task A_handed_link_opens_in_its_sheet_copies_a_field_and_adds_the_item_which_Undo_takes_back() => HeadlessSession.On(async () =>
    {
        var (shell, window) = Open();
        using var _ = shell;

        shell.TakeLink(Handed(Plant(_sam)));
        await shell.ReceivedOpening;
        WindowInput.Drain();

        Assert.True(Shows(window, "ReceivedFields"));
        Assert.Equal("Sam's bank", Visible<TextBlock>(window, "ReceivedTitle").Text);
        Assert.Equal("It no longer opens: this was its last view.", Visible<TextBlock>(window, "ReceivedViewsLeft").Text);
        Assert.Equal(1, Assert.Single(_server.Opened.Values));

        // The password is masked and copied by a press, as an item's is.
        var copies = window.GetVisualDescendants().OfType<Keypaste.App.Controls.PressToCopy>().Where(press => press.Name == "CopyReceived").ToList();
        Assert.Equal(3, copies.Count);
        Press(window, copies[1]);
        await Until(() => _clipboard.Content == "the-shared-password");

        Assert.Equal("Sam's bank", Visible<TextBox>(window, "ReceivedItemTitle").Text);
        Press(window, Visible<Button>(window, "AddReceivedToVault"));
        await Until(() => !shell.HasReceived);

        var made = Find("Sam's bank")!;
        Assert.Equal(("sam@acme.dev", "the-shared-password"), (made.Username, made.Password));
        Assert.Equal("1111 2222", _session.Unlocked!.ReadField(EntryName.Of(made), "Recovery codes"));

        var toast = Assert.Single(shell.Toasts.Shown, shown => shown.Message.StartsWith("Added Sam's bank to ", StringComparison.Ordinal));
        toast.Offer!.Run();
        Assert.Null(Find("Sam's bank"));
        window.Close();
    });

    [Fact]
    public Task Add_to_an_items_field_replaces_it_and_Undo_puts_the_old_value_back() => HeadlessSession.On(async () =>
    {
        var (shell, window) = Open();
        using var _ = shell;

        shell.TakeLink(Handed(Plant(_sam)));
        await shell.ReceivedOpening;
        WindowInput.Drain();

        Press(window, Visible<Button>(window, "BeginAddToItem"));
        WindowInput.Drain();
        var received = shell.Received!;
        received.TargetField = received.Fields.Single(field => field.Name == "password");
        received.TargetItem = "example";
        WindowInput.Drain();
        Assert.Equal("Replaces its password. The old value stays in the item's history.", Visible<TextBlock>(window, "ReceiveReplaces").Text);

        Press(window, Visible<Button>(window, "AddReceivedToItem"));
        await Until(() => !shell.HasReceived);
        Assert.Equal("the-shared-password", Find("example")!.Password);

        Assert.Single(shell.Toasts.Shown, shown => shown.Message == "Added the password to example.").Offer!.Run();
        Assert.Equal(TempVault.ExamplePassword, Find("example")!.Password);
        window.Close();
    });

    [Fact]
    public Task A_link_with_a_passphrase_asks_for_it_and_a_wrong_one_spends_no_view() => HeadlessSession.On(async () =>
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
        foreach (var c in "wrong horse battery staple now")
        {
            ((ISecretSink)received.Passphrase).Type(c);
        }

        Press(window, Visible<Button>(window, "OpenReceived"));
        await Until(() => received.IsError);
        Assert.False(_server.Opened.ContainsKey(id));

        foreach (var c in "correct horse battery staple now")
        {
            ((ISecretSink)received.Passphrase).Type(c);
        }

        Press(window, Visible<Button>(window, "OpenReceived"));
        await Until(() => Shows(window, "ReceivedFields"));
        Assert.Equal(1, _server.Opened[id]);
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

        Assert.StartsWith("This link was made on share.example.org, not keypaste.com.", Visible<TextBlock>(window, "ReceiveStatus").Text, StringComparison.Ordinal);
        Assert.DoesNotContain(_server.Requests, request => request.Uri.Host == "share.example.org");

        Press(window, Visible<Button>(window, "OpenReceived"));
        await Until(() => _server.Requests.Any(request => request.Uri.Host == "share.example.org"));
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

        Visible<TextBox>(window, "ReceiveLink").Text = link;
        Press(window, Visible<Button>(window, "OpenReceived"));
        await Until(() => Shows(window, "ReceivedFields"));
        window.Close();
    });

    /// <summary>The link arrives while every vault is locked: the unlock screen says it waits, and the first unlock opens it.</summary>
    [Fact]
    public Task A_link_handed_while_locked_waits_for_the_unlock_then_opens() => HeadlessSession.On(async () =>
    {
        _session.Dispose();
        var link = Plant(_sam);
        using var lifetime = new ClassicDesktopStyleApplicationLifetime();
        ClosingTheMainWindowTests.Attach(lifetime);
        using var app = new App { Preferences = new DesktopPreferences(_fixture.Home), QuickUnlockKeys = () => null, ShareTransport = _server, HandedLink = Handed(link) };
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
        await ClosingTheMainWindowTests.Until(() => Shows(main, "ReceivedFields"));
        Assert.Null(app.HeldLink);
    });
}
