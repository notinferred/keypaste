using System.Collections.Concurrent;
using System.Security.Cryptography;
using Keypaste.Core;
using Keypaste.Core.Approval;
using Keypaste.Core.Browser;
using Keypaste.Core.Tests;
using Keypaste.Desktop.Platform;
using Keypaste.Desktop.Session;
using Keypaste.Desktop.ViewModels.Cards;
using Keypaste.Desktop.ViewModels.Items;
using Keypaste.Desktop.ViewModels.Shell;
using Keypaste.Messages.Ipc;
using Keypaste.Messages.Requests;
using Xunit;

namespace Keypaste.Desktop.Tests.Session;

/// <summary>
/// A login a browser saves, and a field an agent saves, reach the list and the item open in the window, so the browser's Edit opens the login it
/// named; an edit under way stays as typed, and a list of another vault isn't read again.
/// </summary>
[Trait("Level", "Integration")]
public sealed class ChangeFromOutsideTests : IDisposable
{
    private static readonly TimeSpan _wait = TimeSpan.FromSeconds(10);
    private static readonly string _key = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));

    private readonly TempVault _fixture = new();
    private readonly ConcurrentQueue<Action> _window = new();
    private readonly OpenVaults _vaults;
    private readonly OpenVault _personal;
    private readonly OpenVault _acme;
    private readonly ShellViewModel _shell;

    public ChangeFromOutsideTests()
    {
        using (var acme = ClaimedVault.Create(AcmePath, TempVault.Password))
        {
            acme.AddEntry(new VaultEntry { Title = "at work", Password = "acme-secret" });
            acme.Save();
        }

        var clock = new ManualClock(AppClock.Start);
#pragma warning disable CA2000 // The open vaults own every session and authority made here.
        _vaults = new OpenVaults(
            new AppVaultSession(CheapKeyDerivation.Policy, clock, home: _fixture.Home),
            () => new AppVaultSession(CheapKeyDerivation.Policy, clock, home: _fixture.Home),
            (vaults, session) => new AppAuthority(session, approverOverride: null, () => new Pairs(), turns: vaults.Turns, otherKeys: () => vaults.KeysBesides(session), pairings: vaults.Pairings));
#pragma warning restore CA2000
        _personal = _vaults.InView;
        _acme = _vaults.Add();
        Unlock(_personal, _fixture.Path_);
        Unlock(_acme, AcmePath);
        _shell = new ShellViewModel(_personal.Session, _fixture.Home, _personal.Authority, clock: clock, post: _window.Enqueue) { Vaults = _vaults };
        RunWindow();
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private string AcmePath => Path.Combine(_fixture.Home, "acme.kdbx");

    private EntriesViewModel Items => Assert.IsType<EntriesViewModel>(_shell.Content);

    public void Dispose()
    {
        _shell.Dispose();
        _vaults.Dispose();
        _fixture.Dispose();
    }

    [Fact]
    public async Task A_login_the_browser_saved_is_in_the_open_list_and_its_Edit_opens_it()
    {
        var chosen = Items.Rows.Single(row => row.Title == "example");
        Items.Selected = chosen;
        var pane = Items.Detail;

        var saved = await SaveAsync(_personal, _fixture.Path_);

        Assert.Contains(Items.Rows, row => row.IsSameItem(RowOf(saved)));
        Assert.Equal("example", Items.Selected?.Title);
        Assert.Same(pane, Items.Detail);
        Assert.True(_shell.OpenEntry(saved, _personal.Session), "the login the browser saved did not open");
        Assert.Equal(saved.Uuid, Items.Selected?.Uuid);

        EntryRow RowOf(EntryName name) => new(name.Title, name.GroupPath) { Uuid = name.Uuid!, Vault = _personal.Session };
    }

    /// <summary>A large vault's list takes longer to read than another login may wait, which needs only the save before it to have ended.</summary>
    [Fact]
    public async Task Another_login_is_saved_while_the_list_is_read_for_one_whose_reply_waits_for_it()
    {
        // Pairs the browser, which is a write too.
        _ = await SaveAsync(_personal, _fixture.Path_, "paired.example");
        using ManualResetEventSlim reading = new();
        using ManualResetEventSlim goOn = new();
        _personal.Session.WriteEnded += (_, saved) =>
        {
            if (saved && !reading.IsSet)
            {
                reading.Set();
                goOn.Wait(_wait);
            }
        };

        // Off the test's thread, which goes on while the first one's list is read.
        var first = Task.Run(() => SaveAsync(_personal, _fixture.Path_), Token);

        try
        {
            Assert.True(reading.Wait(_wait, Token));
            _ = await SaveAsync(_personal, _fixture.Path_, "second.example");
            Assert.False(first.IsCompleted, "the first reply did not wait for its list");
        }
        finally
        {
            goOn.Set();
        }

        _ = await first;
    }

    [Fact]
    public async Task An_edit_under_way_stays_as_typed_and_the_login_is_listed_once_it_closes()
    {
        Items.Selected = Items.Rows.Single(row => row.Title == "example");
        var pane = Items.Detail!;
        pane.EditCommand.Press();
        pane.DraftUsername = "half typed";

        var saved = await SaveAsync(_personal, _fixture.Path_);

        Assert.Same(pane, Items.Detail);
        Assert.True(pane.IsEditing);
        Assert.Equal("half typed", pane.DraftUsername);

        pane.CancelCommand.Press();
        RunWindow();
        Assert.Contains(Items.Rows, row => row.Uuid == saved.Uuid);
    }

    [Fact]
    public async Task Edit_in_the_browser_opens_the_saved_login_over_an_edit_with_nothing_typed()
    {
        Items.Selected = Items.Rows.Single(row => row.Title == "example");
        Items.Detail!.EditCommand.Press();

        var saved = await SaveAsync(_personal, _fixture.Path_);

        Assert.True(_shell.OpenEntry(saved, _personal.Session), "the login the browser saved did not open");
        Assert.Contains(Items.Rows, row => row.Uuid == saved.Uuid);
    }

    [Fact]
    public async Task Only_a_list_of_the_vault_that_changed_is_read_again()
    {
        var rows = Items.Rows;

        await SaveAsync(_acme, AcmePath);
        Assert.Same(rows, Items.Rows);

        var saved = await SaveAsync(_personal, _fixture.Path_, "second.example");
        Assert.Contains(Items.Rows, row => row.Uuid == saved.Uuid);
    }

    [Fact]
    public Task A_field_an_agent_saved_reaches_the_open_item() => HeadlessSession.On(async () =>
    {
        await using var app = await PromptedApp.StartAsync();
        using var shell = new ShellViewModel(app.Authority.Session, app.Home, app.Authority, clock: app.Clock, post: UiThread.Post);
        var items = Assert.IsType<EntriesViewModel>(shell.Content);
        items.Selected = items.Rows.Single(row => row.Title == "Stripe");
        Assert.DoesNotContain(items.Detail!.Fields, field => field.Name == "WEBHOOK_SECRET");

        var asked = app.AskSave();
        var card = await app.PromptAsync();
        ((AgentCardViewModel)card.DataContext!).Value!.Type('x');
        await app.ArmAsync();
        DesktopApprovalTests.Click(card, "AllowOnce");
        await asked.WaitAsync(_wait, Token);

        await PromptedApp.UntilAsync(() => items.Detail!.Fields.Any(field => field.Name == "WEBHOOK_SECRET"));
    });

    /// <summary>Pairs a browser through one vault, saves a login there with nobody asked, and runs what the window was given.</summary>
    private async Task<EntryName> SaveAsync(OpenVault vault, string path, string site = "shop.example")
    {
        var endpoint = Assert.IsType<AuthorityStatus.Serving>(vault.Authority.Status).Endpoint;
        await using var link = await BrowserLink.TryConnectAsync(endpoint, _wait, Token);
        Assert.NotNull(link);
        var session = (await link.AttachAsync(new AttachRequest(path) { Browser = BrowserIdentity.ChromeWebStore.Caller }, Token))!.Session!;

        if (vault.Authority.Pairings().Count == 0)
        {
            Assert.Equal("laptop", (await link.PairAsync(new BrowserPairRequest(_key) { Vault = path, Session = session }, Token))?.Pairing);
        }

        Assert.Equal(BrowserOutcome.Done, (await link.CheckAsync(new BrowserCheckRequest("laptop", _key) { Vault = path, Session = session }, Token))?.Outcome);
        var reply = await link.SaveLoginAsync(new BrowserSaveRequest("laptop", _key, $"https://{site}/login", BrowserWrite.Automatic) { Username = "dana", Password = "pw-one", Vault = path, Session = session }, Token);
        Assert.Equal((BrowserOutcome.Done, BrowserWritten.Saved), (reply?.Outcome, reply?.Written));
        RunWindow();
        return vault.Session.Unlocked!.ReadEntries().Where(entry => string.Equals(entry.Uuid, reply!.Uuid, StringComparison.OrdinalIgnoreCase)).Select(entry => EntryName.Of(entry) with { Uuid = entry.Uuid }).Single();
    }

    private void RunWindow()
    {
        while (_window.TryDequeue(out var action))
        {
            action();
        }
    }

    private static void Unlock(OpenVault vault, string path)
    {
        using var master = TempVault.Secret(TempVault.Password);
        Assert.Equal(UnlockOutcome.Opened, vault.Session.TryUnlock(path, master.Value));
    }

    /// <summary>A person who pairs the browser and allows nothing else.</summary>
    private sealed class Pairs : IApprovalChannel
    {
        public ValueTask<CardAnswer> AskAsync(AgentQuestion question, CancellationToken cancellationToken) => ValueTask.FromResult(new CardAnswer(ApprovalAnswer.Denied));

        public ValueTask<PairingAnswer> AskAsync(PairingPrompt prompt, CancellationToken cancellationToken) => ValueTask.FromResult(new PairingAnswer(ApprovalAnswer.ApprovedOnce, "laptop"));
    }
}
