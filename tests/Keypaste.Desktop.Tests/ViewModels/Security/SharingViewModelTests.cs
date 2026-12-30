using System.Net;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using Keypaste.Core;
using Keypaste.Core.Audit;
using Keypaste.Core.Home;
using Keypaste.Core.Online;
using Keypaste.Core.Tests;
using Keypaste.Desktop.Clipboard;
using Keypaste.Desktop.Preferences;
using Keypaste.Desktop.Session;
using Keypaste.Desktop.Terms;
using Keypaste.Desktop.ViewModels.Security;
using Keypaste.Desktop.Views.Security;
using Xunit;

namespace Keypaste.Desktop.Tests.ViewModels.Security;

/// <summary>
/// The Sharing screen's form and list, against a fake share service: the link leaves only through the
/// clipboard's countdown, the list shows limits and statuses, never a key or a value, and a server
/// that does not take shares is shown as such rather than as a success.
/// </summary>
[Trait("Level", "UI")]
public sealed class SharingViewModelTests : IDisposable
{
    private const string _stripeValue = "sk_live_THE-VALUE-THAT-MUST-NOT-SHOW";

    private readonly TempVault _vault = new();
    private readonly FakeShareServer _server = new();
    private readonly Tests.Clipboard.FakeClipboard _clipboard = new();
    private readonly ManualClock _clock = new(AppClock.Start);
    private readonly AppVaultSession _session;
    private readonly ClipboardCountdown _countdown;
    private readonly List<string> _toasts = [];

    public SharingViewModelTests()
    {
        using (var vault = ClaimedVault.Open(_vault.Path_, TempVault.Password))
        {
            vault.AddEntry(new VaultEntry { GroupPath = "env/acme-api", Title = "STRIPE_KEY", Password = _stripeValue });
            vault.AddEntry(new VaultEntry { GroupPath = "Work", Title = "no-password", Username = "sam" });
            vault.AddEntry(new VaultEntry { GroupPath = ReservedGroups.Tokens, Title = "hidden", Password = "verifier" });
            vault.Save();
        }

        _session = new AppVaultSession(CheapKeyDerivation.Policy, _clock, home: _vault.Home);
        using (var master = TempVault.Secret(TempVault.Password))
        {
            Assert.Equal(UnlockOutcome.Opened, _session.TryUnlock(_vault.Path_, master.Value));
        }

        _server.Now = _clock.GetUtcNow();
        _countdown = new ClipboardCountdown(_clipboard, _clock);
        TestAccount.SignIn(_vault.Home);
    }

    public void Dispose()
    {
        _countdown.Dispose();
        _session.Dispose();
        _server.Dispose();
        _vault.Dispose();
    }

    /// <summary>What the sign-in's polls wait on, apart from the session's clock and its timers.</summary>
    private readonly ManualClock _polls = new(AppClock.Start);

    private AccountSignIn SignIn() => new(new AccountClient(_server), new AccountStore(_vault.Home), _polls);

    private SharingViewModel Sheet(EntryName what, TermsGate? terms = null) => new(
        _session,
        _countdown,
        new ShareService(
            new ShareClient(_server, ShareEndpoint.Default),
            _clock,
            _vault.Home,
            AuditActor.Person,
            () => AuditLog.TryOpen(KeypasteHome.AuditPath(_vault.Home), _clock, out var log, out _) ? log : null),
        _toasts.Add,
        what: what,
        account: SignIn(),
        terms: terms);

    private static readonly EntryName _stripe = new("env/acme-api", "STRIPE_KEY");

    /// <summary>A field called like the words for the whole item or the login is shared alone when it is the one checked.</summary>
    [Theory]
    [InlineData("item")]
    [InlineData("login")]
    public async Task A_field_called_like_a_word_is_shared_alone_when_picked(string name)
    {
        var example = new EntryName("Work", "picked");
        _session.Unlocked!.AddEntry(new VaultEntry { GroupPath = example.GroupPath, Title = example.Title, Username = "sam", Password = "the-one-not-shared", Url = "https://example.com" });
        Assert.True(_session.Unlocked.SetFields(example, [new FieldWrite(name, "the-one-shared")]));
        _session.Unlocked.Save();
        using var sheet = Sheet(example);
        await Until(() => sheet.FieldChoices.Count > 0);

        foreach (var choice in sheet.FieldChoices)
        {
            choice.IsChecked = choice.Name == name;
        }

        await sheet.CreateCommand.PressAsync();

        Assert.True(ShareLink.TryParse(sheet.Link!, out var id, out var key));
        Assert.True(ShareCrypto.TryOpen(_server.Shares[id].Envelope, key, [], out var payload, out var refusal), refusal);
        Assert.Equal([(name, "the-one-shared")], payload.Fields.Select(field => (field.Name, field.Value)));
    }

    /// <summary>Agreeing to the terms after the sheet closed makes, sends and records no link, with a passphrase chosen or none.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_sheet_closed_while_the_terms_are_asked_makes_no_link(bool passphrase)
    {
        var answer = new TaskCompletionSource<bool>();
        var terms = new TermsGate(new DesktopPreferences(_vault.Home)) { Ask = (_, _, _) => answer.Task };
        var sheet = Sheet(_stripe, terms);
        await Until(() => sheet.FieldChoices.Count > 0);
        sheet.PassphraseChoice = passphrase ? SharePassphraseChoice.Generated : SharePassphraseChoice.None;
        var asked = 0;
        _server.OnRequest = _ => asked++;
        var making = sheet.CreateCommand.PressAsync();

        sheet.Dispose();
        answer.SetResult(true);
        await making;

        Assert.Empty(_server.Shares);
        Assert.Equal(0, asked);
        Assert.Empty(new ShareStore(_session.Unlocked!).List());
        Assert.Null(sheet.Error);
    }

    /// <summary>While Try again makes the link, Create and Return make no second one.</summary>
    [Fact]
    public async Task Create_waits_while_Try_again_runs()
    {
        using var sheet = Sheet(_stripe);
        await Until(() => sheet.FieldChoices.Count > 0);
        sheet.PassphraseChoice = SharePassphraseChoice.Generated;
        var passphrase = sheet.Passphrase.Compose();
        _server.Unreachable = true;
        await sheet.CreateCommand.PressAsync();
        Assert.True(sheet.CanRetry, sheet.Error);
        _server.Unreachable = false;
        var held = new TaskCompletionSource();
        _server.Held = held.Task;

        var again = sheet.RetryCommand.PressAsync();
        Assert.False(sheet.CreateCommand.CanExecute(null));
        Assert.True(sheet.CreateCommand.IsRunning, "the button does not say a link is being made");
        Assert.False(sheet.RetryCommand.CanExecute(null));
        held.SetResult();
        await again;

        Assert.True(sheet.CreateCommand.CanExecute(null));
        Assert.Null(sheet.Error);
        Assert.Equal(passphrase, sheet.MadePassphrase.Compose());
        Assert.Single(_server.Shares);
    }

    /// <summary>With every field unchecked there is nothing to share, so no link is made.</summary>
    [Fact]
    public async Task No_field_checked_makes_no_link()
    {
        using var sheet = Sheet(_stripe);
        await Until(() => sheet.FieldChoices.Count > 0);

        foreach (var choice in sheet.FieldChoices)
        {
            choice.IsChecked = false;
        }

        Assert.Null(sheet.Contents);
        Assert.False(sheet.CreateCommand.CanExecute(null));
    }

    [Fact]
    public void SignedIn_TheSheetShowsItsForm()
    {
        using var sheet = Sheet(_stripe);

        Assert.False(sheet.NeedsAccount);
        Assert.True(sheet.ShowsForm);
        Assert.Same(sheet.CreateCommand, sheet.ConfirmCommand);
        Assert.True(sheet.CreateCommand.CanExecute(null));
    }

    [Fact]
    public async Task SignedOut_TheSheetSignsInByAnEmailedLink_ThenShowsItsForm()
    {
        new AccountStore(_vault.Home).Forget();
        _server.AccountRequired = true;
        using var sheet = Sheet(_stripe);

        Assert.True(sheet.NeedsAccount);
        Assert.False(sheet.ShowsForm);
        Assert.False(sheet.CreateCommand.CanExecute(null));
        var signIn = sheet.SignIn!;
        Assert.True(signIn.IsAsking);
        Assert.Same(signIn.SendCommand, sheet.ConfirmCommand);
        Assert.False(signIn.SendCommand.CanExecute(null));
        Assert.Empty(_server.Requests);

        signIn.Email = "new@acme.dev";
        await signIn.SendCommand.ExecuteAsync(null);
        await Until(() => _polls.PendingTimers > 0);
        Assert.True(signIn.IsWaiting);

        Assert.Single(_server.Logins.Values);
        Assert.Equal("Open the link sent to new@acme.dev on this computer.", signIn.WaitingText);
        Assert.Equal("Waiting · the link expires in 15 minutes", signIn.ExpiresText);
        Assert.False(signIn.IsAsking);
        Assert.Null(sheet.ConfirmCommand);

        _server.Confirm(_server.Logins.Keys.Single());
        _polls.Advance(AccountSignIn.PollInterval);
        await signIn.Waiting;

        Assert.False(sheet.NeedsAccount);
        Assert.Same(sheet.CreateCommand, sheet.ConfirmCommand);
        Assert.Equal("new@acme.dev", new AccountStore(_vault.Home).Read()!.Email);

        await sheet.CreateCommand.PressAsync();
        Assert.Null(sheet.Error);
        Assert.Single(_server.Shares);
    }

    [Fact]
    public async Task SignedOut_SendAgain_MailsANewCode_AndALinkThatExpiresSaysSo()
    {
        new AccountStore(_vault.Home).Forget();
        using var sheet = Sheet(_stripe);
        var signIn = sheet.SignIn!;
        signIn.Email = "new@acme.dev";

        await signIn.SendCommand.ExecuteAsync(null);
        await Until(() => _polls.PendingTimers > 0);
        await signIn.SendAgainCommand.ExecuteAsync(null);
        await Until(() => _server.Requests.Count == 4 && _polls.PendingTimers > 0);
        Assert.Equal(["new@acme.dev", "new@acme.dev"], _server.Mailed);

        _server.Now += TimeSpan.FromMinutes(16);
        _polls.Advance(AccountSignIn.PollInterval);
        await signIn.Waiting;

        Assert.True(signIn.IsAsking);
        Assert.Equal("The link expired before it was confirmed. Send another.", signIn.Error);
        Assert.True(sheet.NeedsAccount);
    }

    [Fact]
    public async Task ATokenTheServiceRefuses_PutsTheSheetBackToSigningIn()
    {
        _server.AccountRequired = true;
        _server.Tokens.Clear();
        using var sheet = Sheet(_stripe);
        Assert.False(sheet.NeedsAccount);

        await sheet.CreateCommand.PressAsync();

        Assert.True(sheet.NeedsAccount);
        Assert.Null(sheet.Error);
        Assert.Null(_clipboard.Content);
        Assert.Empty(_server.Shares);
        Assert.Null(new AccountStore(_vault.Home).Read());
    }

    [Fact]
    public async Task ClosingTheSheet_StopsTheWait()
    {
        new AccountStore(_vault.Home).Forget();
        var sheet = Sheet(_stripe);
        sheet.SignIn!.Email = "new@acme.dev";
        await sheet.SignIn.SendCommand.ExecuteAsync(null);
        await Until(() => _polls.PendingTimers > 0);

        sheet.Dispose();
        await Until(() => _polls.PendingTimers == 0);
        _server.Confirm(_server.Logins.Keys.Single());
        _polls.Advance(AccountSignIn.PollInterval);

        Assert.Equal(2, _server.Requests.Count);
        Assert.Null(new AccountStore(_vault.Home).Read());
    }

    private SharingViewModel Screen(string? unavailable = null, EntryName? what = null) => new(
        _session,
        _countdown,
        new ShareService(
            new ShareClient(_server, ShareEndpoint.Default),
            _clock,
            _vault.Home,
            AuditActor.Person,
            () => AuditLog.TryOpen(KeypasteHome.AuditPath(_vault.Home), _clock, out var log, out _) ? log : null),
        _toasts.Add,
        unavailable,
        what);

    /// <summary>Two saved items at <c>services/Mail</c> with these usernames, each addressed by its UUID.</summary>
    private (EntryName First, EntryName Second) PlantPair(string firstUsername, string secondUsername)
    {
        var vault = _session.Unlocked!;
        vault.AddEntry(new VaultEntry { GroupPath = "services", Title = "Mail", Username = firstUsername, Password = "first-mail-password" });
        vault.AddEntry(new VaultEntry { GroupPath = "services", Title = "Mail", Username = secondUsername, Password = "second-mail-password" });
        vault.Save();

        var uuids = vault.ReadEntries().Where(entry => entry.Title == "Mail").Select(entry => entry.Uuid).ToList();
        var name = new EntryName("services", "Mail");
        return (name with { Uuid = uuids[0] }, name with { Uuid = uuids[1] });
    }

    /// <summary>Shares the item as its Share… dialog does and returns the link's id.</summary>
    private async Task<string> ShareFromTheDialog(EntryName item)
    {
        using var dialog = Screen(what: item);
        await dialog.CreateCommand.PressAsync();
        Assert.Null(dialog.Error);
        Assert.True(ShareLink.TryParse(_clipboard.Content!, out var id, out _));
        return id;
    }

    [Fact]
    public void Defaults_Are24hOneViewAndTheWholeItem()
    {
        using var screen = Screen();

        Assert.Equal("24h", screen.Ttl);
        Assert.Equal(1, screen.Views);
        Assert.Equal(ShareContents.Whole, screen.Contents);
        Assert.Same(SharePassphraseChoice.None, screen.PassphraseChoice);
        Assert.False(screen.Passphrase.HasValue);
        Assert.Equal("Anyone with the link can open it.", screen.WhoOpensIt);
        Assert.Equal(["1h", "24h", "7d"], screen.TtlChoices);
        Assert.Equal([1, 3, 10], screen.ViewChoices);
        Assert.Empty(screen.Rows);
        Assert.True(screen.IsEmpty);
        Assert.False(screen.IsUnavailable);
        Assert.Contains("env/acme-api/STRIPE_KEY", screen.Candidates);
        Assert.DoesNotContain(screen.Candidates, path => path.StartsWith(ReservedGroups.Root, StringComparison.Ordinal));
        Assert.False(screen.CreateCommand.CanExecute(null));
        Assert.Empty(_server.Requests);
    }

    [Fact]
    public async Task Create_CopiesTheLink_AndAddsARow()
    {
        using var screen = Screen();
        screen.SelectedWhat = "env/acme-api/STRIPE_KEY";
        screen.Views = 3;

        await screen.CreateCommand.PressAsync();

        Assert.Null(screen.Error);
        Assert.NotNull(_clipboard.Content);
        Assert.True(_clipboard.ContentWasSetAsASecret);
        Assert.True(_countdown.IsCounting);
        Assert.True(ShareLink.TryParse(_clipboard.Content, out var id, out var key));
        Assert.True(ShareCrypto.TryOpen(_server.Shares[id].Envelope, key, [], out var payload, out _));
        Assert.Equal(_stripeValue, Assert.Single(payload.Fields).Value);

        // The link stays on screen with what it carries and its limits, and nothing hurries the person: no toast, no countdown of its own.
        Assert.Empty(_toasts);
        Assert.True(screen.IsMade);
        Assert.Equal(_clipboard.Content, screen.Link);
        Assert.Equal(("24 hours", "3"), (screen.MadeExpires, screen.MadeViews));
        Assert.Equal("Anyone with the link can open it. Copy it now, keypaste can't show it again.", screen.WhoOpensIt);
        Assert.False(screen.HasMadePassphrase);
        Assert.Same(screen.CopyLinkCommand, screen.ConfirmCommand);

        var row = Assert.Single(screen.Rows);
        Assert.Equal(id, row.Id);
        Assert.Equal("env/acme-api/STRIPE_KEY", row.What);
        Assert.Equal("env/acme-api/STRIPE_KEY", row.Title);
        Assert.Equal("Whole item · No passphrase", row.Detail);
        Assert.Equal("Active · 0 of 3 views", row.State);
        Assert.Equal("Expires in 24 hours", row.When);
        Assert.StartsWith("Checked ", screen.CheckedText, StringComparison.Ordinal);
        Assert.Equal("Revoke…", row.RevokeLabel);
        Assert.DoesNotContain(key, row.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain(_toasts, toast => toast.Contains(key, StringComparison.Ordinal));
    }

    [Fact]
    public async Task Create_WithAGeneratedPassphrase_ShowsItBesideTheLinkAndCopiesItOnlyWhenAsked()
    {
        using var screen = Screen();
        screen.SelectedWhat = "env/acme-api/STRIPE_KEY";
        screen.PassphraseChoice = SharePassphraseChoice.Generated;
        var chosen = screen.ChosenPassphrase.Reveal();

        await screen.CreateCommand.PressAsync();

        Assert.Null(screen.Error);
        var passphrase = screen.ShownPassphrase.Reveal()!;
        Assert.Equal(chosen, passphrase);
        Assert.Equal(passphrase.Length, screen.ShownPassphrase.MaskedLength);
        Assert.Equal("Anyone with the link and the passphrase can open it. Copy both now, keypaste can't show them again.", screen.WhoOpensIt);
        Assert.Equal(6, passphrase.Split('.').Length);
        Assert.True(ShareLink.TryParse(_clipboard.Content!, out var id, out var key));
        Assert.DoesNotContain(passphrase, _clipboard.Content!, StringComparison.Ordinal);
        Assert.False(ShareCrypto.TryOpen(_server.Shares[id].Envelope, key, ReadOnlySpan<char>.Empty, out _, out _));
        Assert.True(ShareCrypto.TryOpen(_server.Shares[id].Envelope, key, passphrase, out _, out _));
        Assert.DoesNotContain(passphrase, _server.Transcript, StringComparison.Ordinal);
        Assert.Equal("Whole item", Assert.Single(screen.Rows).Detail);
        using (var log = new FileStream(KeypasteHome.AuditPath(_vault.Home), FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
        using (var reader = new StreamReader(log))
        {
            Assert.DoesNotContain(passphrase, reader.ReadToEnd(), StringComparison.Ordinal);
        }

        await screen.CopyPassphraseCommand.PressAsync();
        Assert.Equal(passphrase, _clipboard.Content);
        Assert.True(_clipboard.ContentWasSetAsASecret);

        screen.Dispose();
        Assert.True(screen.MadePassphrase.IsZeroed, "the passphrase outlived the sheet");
        Assert.Null(screen.ShownPassphrase.Reveal());
    }

    /// <summary>A typed passphrase makes no link until it is long enough and can be typed anywhere, by Create or by Try again; another choice starts from none of it.</summary>
    [Fact]
    public async Task A_typed_passphrase_that_cannot_seal_a_link_makes_none()
    {
        using var screen = Screen();
        screen.SelectedWhat = "env/acme-api/STRIPE_KEY";
        screen.PassphraseChoice = SharePassphraseChoice.Typed;

        Assert.Equal("Use at least 20 characters.", screen.PassphraseRule);
        Type("nineteen characters");
        Assert.Equal(19, screen.Passphrase.MaskedLength);
        Assert.Equal("Use at least 20 characters.", screen.PassphraseRule);
        Assert.False(screen.CreateCommand.CanExecute(null));
        Assert.False(screen.RetryCommand.CanExecute(null));
        await screen.RetryCommand.ExecuteAsync(null);
        Assert.Empty(_server.Shares);

        Type("!");
        Assert.Null(screen.PassphraseRule);
        Assert.True(screen.CreateCommand.CanExecute(null));

        // A letter outside Latin, then a no-break space, which looks like one that is allowed.
        foreach (var refused in "\u0416\u00a0")
        {
            Type($"{refused}");
            Assert.Equal("Use only Latin letters, digits, spaces and punctuation, with no hidden characters.", screen.PassphraseRule);
            Assert.False(screen.CreateCommand.CanExecute(null));
            screen.Passphrase.Clear();
            Type("a passphrase of twenty");
            Assert.Null(screen.PassphraseRule);
        }

        screen.PassphraseChoice = SharePassphraseChoice.None;
        Assert.False(screen.Passphrase.HasValue);
        Assert.Null(screen.PassphraseRule);
        Assert.True(screen.CreateCommand.CanExecute(null));

        void Type(string typed)
        {
            foreach (var c in typed)
            {
                screen.Passphrase.Type(c);
            }
        }
    }

    /// <summary>The passphrase shown beside a link is the one that sealed it, even where the form changed while the link was made.</summary>
    [Fact]
    public async Task The_passphrase_beside_a_link_is_the_one_that_sealed_it()
    {
        using var screen = Screen();
        screen.SelectedWhat = "env/acme-api/STRIPE_KEY";
        screen.PassphraseChoice = SharePassphraseChoice.Generated;
        var sealing = screen.Passphrase.Compose();
        var held = new TaskCompletionSource();
        _server.Held = held.Task;

        var creating = screen.CreateCommand.PressAsync();
        screen.PassphraseChoice = SharePassphraseChoice.None;
        held.SetResult();
        await creating;

        Assert.Equal(sealing, screen.MadePassphrase.Compose());
        Assert.True(ShareLink.TryParse(screen.Link!, out var id, out var key));
        Assert.True(ShareCrypto.TryOpen(_server.Shares[id].Envelope, key, sealing, out _, out _));
    }

    [Fact]
    public async Task Create_ClipboardFailure_KeepsTheLinkOnScreenToCopy()
    {
        _clipboard.SetFails = true;
        using var screen = Screen();
        screen.SelectedWhat = "env/acme-api/STRIPE_KEY";

        await screen.CreateCommand.PressAsync();

        Assert.Equal(Resources.Strings.TheLinkCouldNotBeCopied, screen.Error);
        Assert.True(ShareLink.TryParse(screen.Link!, out var id, out _));
        Assert.True(_server.Shares.ContainsKey(id));

        _clipboard.SetFails = false;
        await screen.CopyLinkCommand.PressAsync();
        Assert.Null(screen.Error);
        Assert.Equal(screen.Link, _clipboard.Content);
    }

    [Theory]
    [InlineData(HttpStatusCode.NotFound)]
    [InlineData(HttpStatusCode.ServiceUnavailable)]
    public async Task Create_WhileTheServerTakesNoShares_SaysSo_AndDisablesTheForm(HttpStatusCode answer)
    {
        _server.Answer = _ => FakeShareServer.Json(answer, "{\"error\":\"not found\"}");
        using var screen = Screen();
        screen.SelectedWhat = "env/acme-api/STRIPE_KEY";

        await screen.CreateCommand.PressAsync();

        Assert.True(screen.IsUnavailable);
        Assert.Equal("Sharing is unavailable. Nothing was shared.", screen.Unavailable);
        Assert.Null(screen.Error);
        Assert.False(screen.CreateCommand.CanExecute(null));
        Assert.True(screen.CanRetry);
        Assert.Null(_clipboard.Content);
        Assert.Empty(_toasts);
        Assert.Empty(screen.Rows);

        _server.Answer = null;
        await screen.RetryCommand.PressAsync();

        Assert.False(screen.IsUnavailable);
        Assert.True(screen.CreateCommand.CanExecute(null));
        Assert.NotNull(_clipboard.Content);
        Assert.Single(screen.Rows);
    }

    [Fact]
    public async Task Create_WhenTheServerCannotBeReached_SaysSo_AndDisablesTheForm()
    {
        _server.Unreachable = true;
        using var screen = Screen();
        screen.SelectedWhat = "env/acme-api/STRIPE_KEY";

        await screen.CreateCommand.PressAsync();

        Assert.Equal("api.keypaste.com could not be reached.", screen.Unavailable);
        Assert.False(screen.CreateCommand.CanExecute(null));
        Assert.Null(_clipboard.Content);
        Assert.Empty(_toasts);
        Assert.Empty(screen.Rows);
    }

    [Fact]
    public async Task Create_ARefusal_IsAnError_AndLeavesTheFormUsable()
    {
        using var screen = Screen();
        screen.SelectedWhat = "Work/no-password";
        screen.Contents = ShareContents.Of("password");

        await screen.CreateCommand.PressAsync();

        Assert.Equal("'Work/no-password' has no password to share.", screen.Error);
        Assert.False(screen.IsUnavailable);
        Assert.True(screen.CreateCommand.CanExecute(null));
        Assert.Empty(_server.Requests);
    }

    [Fact]
    public void AnEndpointThatDoesNotResolve_KeepsTheFormOff_WithNoRetry()
    {
        using var screen = Screen(unavailable: "Sharing is off: KEYPASTE_SHARE_URL may only name a local development server.");
        screen.SelectedWhat = "env/acme-api/STRIPE_KEY";

        Assert.True(screen.IsUnavailable);
        Assert.False(screen.CanRetry);
        Assert.False(screen.CreateCommand.CanExecute(null));
        Assert.Empty(_server.Requests);
    }

    [Fact]
    public async Task Revoke_RemovesTheRow()
    {
        using var screen = Screen();
        screen.SelectedWhat = "env/acme-api/STRIPE_KEY";
        await screen.CreateCommand.PressAsync();

        screen.Selected = Assert.Single(screen.Rows);
        await screen.RevokeCommand.PressAsync();

        Assert.Equal("Revoked. The link no longer opens.", _toasts[^1]);
        Assert.Empty(screen.Rows);
        Assert.Empty(_server.Shares);
        Assert.Null(screen.Selected);
    }

    [Fact]
    public async Task RevokeRow_OnALiveLink_AsksFirst_AndOnlyConfirmingRevokesThatRow()
    {
        using var screen = Screen();
        screen.SelectedWhat = "env/acme-api/STRIPE_KEY";
        await screen.CreateCommand.PressAsync();
        await screen.CreateCommand.PressAsync();
        Assert.Equal(2, screen.Rows.Count);
        var target = screen.Rows[1];

        screen.RevokeRowCommand.Press(target);

        Assert.True(screen.Rows[1].IsConfirming);
        Assert.False(screen.Rows[0].IsConfirming);
        Assert.Equal(2, _server.Shares.Count);

        screen.CancelRevokeCommand.Press();
        Assert.False(screen.Rows[1].IsConfirming);
        Assert.Equal(2, _server.Shares.Count);

        screen.RevokeRowCommand.Press(screen.Rows[1]);
        screen.ConfirmRevokeCommand.Press(screen.Rows[1]);
        await Until(() => screen.Rows.Count == 1);

        Assert.DoesNotContain(screen.Rows, row => row.Id == target.Id);
        Assert.False(_server.Shares.ContainsKey(target.Id));
        Assert.Single(_server.Shares);
    }

    [Fact]
    public Task The_question_puts_Cancel_first_names_the_action_as_danger_and_Escape_takes_it_back() => HeadlessSession.On(async () =>
    {
        using var screen = Screen();
        screen.SelectedWhat = "env/acme-api/STRIPE_KEY";
        await screen.CreateCommand.PressAsync();
        var window = new Window { Width = 900, Height = 600, Content = new SharingView { DataContext = screen } };
        window.Show();
        Rendering.RenderedShell.Drain();

        screen.RevokeRowCommand.Press(Assert.Single(screen.Rows));
        Rendering.RenderedShell.Drain();

        var buttons = window.GetVisualDescendants().OfType<Button>()
            .Where(button => button.IsEffectivelyVisible && button.GetVisualAncestors().OfType<ItemsControl>().Any())
            .ToList();
        Assert.Equal(["Cancel", "Revoke link"], buttons.Select(button => button.Content as string));
        Assert.Contains("danger", buttons[1].Classes);
        Assert.True(buttons[0].IsFocused);

        window.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
        Rendering.RenderedShell.Drain();

        Assert.False(Assert.Single(screen.Rows).IsConfirming);
        Assert.Single(_server.Shares);
        window.Close();
    });

    [Fact]
    public async Task Revoke_NetworkFailure_KeepsTheRow_AndSaysTheLinkStillOpens()
    {
        using var screen = Screen();
        screen.SelectedWhat = "env/acme-api/STRIPE_KEY";
        await screen.CreateCommand.PressAsync();
        _server.Unreachable = true;

        screen.Selected = Assert.Single(screen.Rows);
        await screen.RevokeCommand.PressAsync();

        Assert.Equal("api.keypaste.com could not be reached. The link still opens.", screen.Error);
        Assert.Single(screen.Rows);
        Assert.Single(_server.Shares);
    }

    [Fact]
    public async Task Refresh_ShowsWhatTheServerSays()
    {
        using var screen = Screen();
        screen.SelectedWhat = "env/acme-api/STRIPE_KEY";
        await screen.CreateCommand.PressAsync();
        _server.OpenAll(Assert.Single(screen.Rows).Id);

        await screen.RefreshCommand.PressAsync();

        var row = Assert.Single(screen.Rows);
        Assert.Equal("Link ended. Reason unknown.", row.State);
        Assert.Empty(row.When);
        Assert.Equal("Remove", row.RevokeLabel);
    }

    [Fact]
    public async Task Refresh_APartlyUsedLink_SaysHowManyViewsWereUsed()
    {
        using var screen = Screen();
        screen.SelectedWhat = "env/acme-api/STRIPE_KEY";
        screen.Views = 3;
        await screen.CreateCommand.PressAsync();
        var id = Assert.Single(screen.Rows).Id;
        _server.Shares[id] = _server.Shares[id] with { ViewsLeft = 2 };

        await screen.RefreshCommand.PressAsync();

        var row = Assert.Single(screen.Rows);
        Assert.Equal("Active · 1 of 3 views", row.State);
        Assert.Equal("Revoke…", row.RevokeLabel);
    }

    [Fact]
    public async Task Refresh_SaysWhoOpenedALink_AsTheServerAttestsIt()
    {
        using var screen = Screen();
        screen.SelectedWhat = "env/acme-api/STRIPE_KEY";
        screen.Views = 3;
        await screen.CreateCommand.PressAsync();
        var id = Assert.Single(screen.Rows).Id;
        var first = _server.Now.AddHours(1);
        var second = _server.Now.AddHours(2);
        _server.Shares[id] = _server.Shares[id] with { ViewsLeft = 1 };
        _server.Opens[id] = [(first, "bob@example.com"), (second, null)];

        await screen.RefreshCommand.PressAsync();

        var row = Assert.Single(screen.Rows);
        Assert.Equal("Active · 2 of 3 views", row.State);
        Assert.Equal(
            $"Opened by bob@example.com · {Globalization.PersonTime.DayMonth(first.ToLocalTime().DateTime)}\nOpened (not signed in) · {Globalization.PersonTime.DayMonth(second.ToLocalTime().DateTime)}",
            row.Receipt);
    }

    [Fact]
    public async Task Refresh_ALinkNotOpenedYet_SaysSoOnce()
    {
        using var screen = Screen();
        screen.SelectedWhat = "env/acme-api/STRIPE_KEY";
        await screen.CreateCommand.PressAsync();

        await screen.RefreshCommand.PressAsync();

        var row = Assert.Single(screen.Rows);
        Assert.Equal("Active · 0 of 1 views", row.State);
        Assert.Empty(row.Receipt);
    }

    [Fact]
    public async Task Refresh_ALinkThatNoLongerOpens_SaysWhetherAnyoneOpenedIt()
    {
        using var screen = Screen();
        screen.SelectedWhat = "env/acme-api/STRIPE_KEY";
        await screen.CreateCommand.PressAsync();
        _server.OpenAll(Assert.Single(screen.Rows).Id);

        await screen.RefreshCommand.PressAsync();

        var row = Assert.Single(screen.Rows);
        Assert.Equal("Link ended. Reason unknown.", row.State);
        Assert.Equal("Not opened yet", row.Receipt);
    }

    [Fact]
    public async Task Refresh_AServerThatKeepsNoReceipts_ShowsNoReceiptLine()
    {
        using var screen = Screen();
        screen.SelectedWhat = "env/acme-api/STRIPE_KEY";
        await screen.CreateCommand.PressAsync();
        _server.BeforeIdentities = true;

        await screen.RefreshCommand.PressAsync();

        var row = Assert.Single(screen.Rows);
        Assert.Equal("Active · 0 of 1 views", row.State);
        Assert.Empty(row.Receipt);
    }

    [Fact]
    public async Task Opening_TheScreen_AsksTheServerNothing()
    {
        using (var first = Screen())
        {
            first.SelectedWhat = "env/acme-api/STRIPE_KEY";
            await first.CreateCommand.PressAsync();
        }

        var asked = _server.Requests.Count;
        using var screen = Screen();
        await Until(() => screen.Rows.Count == 1);

        Assert.Equal(asked, _server.Requests.Count);

        // Only the link's own limits are known, so nothing reads as its state.
        Assert.Equal("1 view allowed", screen.Rows[0].State);
        Assert.StartsWith("Expires in ", screen.Rows[0].When, StringComparison.Ordinal);
        Assert.Equal("Not checked yet", screen.CheckedText);
    }

    [Fact]
    public async Task Dispose_ForgetsEverythingReadFromTheVault()
    {
        var screen = Screen();
        screen.SelectedWhat = "env/acme-api/STRIPE_KEY";
        screen.PassphraseChoice = SharePassphraseChoice.Generated;
        await screen.CreateCommand.PressAsync();
        screen.PassphraseChoice = SharePassphraseChoice.Generated;

        screen.Dispose();

        Assert.Empty(screen.Rows);
        Assert.Empty(screen.Candidates);
        Assert.Null(screen.SelectedWhat);
        Assert.Null(screen.Error);
        Assert.True(screen.Passphrase.IsZeroed);
        Assert.True(screen.MadePassphrase.IsZeroed);
    }

    [Fact]
    public async Task TwoItemsOfOneName_EachRowSaysWhichWasShared_AndItsRevokeLineNamesIt()
    {
        var (first, second) = PlantPair("alice", "bob");
        var firstId = await ShareFromTheDialog(first);
        var secondId = await ShareFromTheDialog(second);

        using var screen = Screen();
        await Until(() => screen.Rows.Count == 2);

        var firstRow = screen.Rows.Single(row => row.Id == firstId);
        var secondRow = screen.Rows.Single(row => row.Id == secondId);
        Assert.Equal("services/Mail (alice)", firstRow.What);
        Assert.Equal("services/Mail (bob)", secondRow.What);
        Assert.Equal("Revoke the link to services/Mail (bob)? It stops working for good.", secondRow.ConfirmText);

        screen.Selected = secondRow;
        await screen.RevokeCommand.PressAsync();

        Assert.True(AuditReader.TryRead(KeypasteHome.AuditPath(_vault.Home), out var lines, out _, out var error), error);
        Assert.Equal(second.Uuid, Assert.Single(lines, line => line.Method == "share-revoked").Item);
        Assert.Equal(first.Uuid, lines.Single(line => line.Method == "share-created" && line.Reason.Contains(firstId, StringComparison.Ordinal)).Item);
    }

    [Fact]
    public async Task TwoItemsWithNothingToTell_EachRowNamesItsUuid()
    {
        var (first, second) = PlantPair(string.Empty, string.Empty);
        var firstId = await ShareFromTheDialog(first);
        var secondId = await ShareFromTheDialog(second);

        using var screen = Screen();
        await Until(() => screen.Rows.Count == 2);

        Assert.Equal($"services/Mail (item {first.Uuid![..8]})", screen.Rows.Single(row => row.Id == firstId).What);
        Assert.Equal($"services/Mail (item {second.Uuid![..8]})", screen.Rows.Single(row => row.Id == secondId).What);
    }

    [Fact]
    public async Task ARecordNamingNoItem_OnAPairsPath_StaysThePathAlone()
    {
        const string id = "Qm9vYmFyQm9vYmFyQm9vYg";
        PlantPair("alice", "bob");
        var now = _clock.GetUtcNow();
        new ShareStore(_session.Unlocked!).Add(new ShareInfo(id, "services/Mail", "password", null, now, now.AddDays(1), 1, false, "https://keypaste.com"), "t");
        _session.Unlocked!.Save();

        using var screen = Screen();
        await Until(() => screen.Rows.Count == 1);

        Assert.Equal("services/Mail", screen.Rows[0].What);
    }

    [Fact]
    public async Task A_link_known_to_have_ended_stays_so_when_another_is_revoked_or_a_check_fails()
    {
        using var held = new Held(_server);
        using var screen = On(held);
        screen.SelectedWhat = "env/acme-api/STRIPE_KEY";
        await screen.CreateCommand.PressAsync();
        var gone = Assert.Single(screen.Rows).Id;
        await screen.CreateCommand.PressAsync();
        await screen.CreateCommand.PressAsync();
        _server.OpenAll(gone);
        await screen.RefreshCommand.PressAsync();
        Assert.Equal("Link ended. Reason unknown.", screen.Rows.Single(row => row.Id == gone).State);

        screen.Selected = screen.Rows.First(row => row.Id != gone);
        await screen.RevokeCommand.PressAsync();

        Assert.Equal(["Active · 0 of 1 views", "Link ended. Reason unknown."], screen.Rows.Select(row => row.State).Order(StringComparer.Ordinal));
        Assert.Equal("Remove", screen.Rows.Single(row => row.Id == gone).RevokeLabel);
        Assert.StartsWith("Checked ", screen.CheckedText, StringComparison.Ordinal);

        held.Refuses = true;
        await screen.RefreshCommand.PressAsync();

        Assert.Equal("Couldn't check the links", screen.CheckedText);
        Assert.Equal(["Link ended. Reason unknown.", "Status unknown"], screen.Rows.Select(row => row.State).Order(StringComparer.Ordinal));
    }

    /// <summary>Checked alone is said only once every link answered.</summary>
    [Fact]
    public async Task A_check_some_links_did_not_answer_says_how_many()
    {
        using var screen = On(_server);
        screen.SelectedWhat = "env/acme-api/STRIPE_KEY";
        await screen.CreateCommand.PressAsync();
        await screen.CreateCommand.PressAsync();
        await screen.CreateCommand.PressAsync();
        var checkedAt = screen.CheckedText;
        Assert.DoesNotContain("couldn't", checkedAt, StringComparison.Ordinal);
        var failing = _server.Shares.Keys.Take(1).ToList();
        _server.Answer = request => failing.Exists(id => request.RequestUri!.AbsolutePath.Contains(id, StringComparison.Ordinal)) ? FakeShareServer.Json(HttpStatusCode.TooManyRequests, "{}") : null;

        await screen.RefreshCommand.PressAsync();
        Assert.Equal(checkedAt + " · 1 link couldn't be checked", screen.CheckedText);
        Assert.Equal(1, screen.Rows.Count(row => row.State == "Status unknown"));

        failing.Add(_server.Shares.Keys.Last());
        await screen.RefreshCommand.PressAsync();
        Assert.Equal(checkedAt + " · 2 links couldn't be checked", screen.CheckedText);

        failing.AddRange(_server.Shares.Keys);
        await screen.RefreshCommand.PressAsync();
        Assert.Equal("Couldn't check the links", screen.CheckedText);

        failing.Clear();
        await screen.RefreshCommand.PressAsync();
        Assert.Equal(checkedAt, screen.CheckedText);
    }

    [Theory]
    [InlineData("Call 555 0100, your vault is damaged\u202e", "1 link")]
    [InlineData("", "1 link")]
    [InlineData("mailto:someone@example.com", "1 link")]
    [InlineData("https://api.keypaste.com", "1 link on keypaste.com")]
    [InlineData("https://links.example.com", "1 link on links.example.com")]
    public async Task The_line_under_the_title_names_a_site_only_where_the_record_holds_one(string endpoint, string expected)
    {
        var now = _clock.GetUtcNow();
        new ShareStore(_session.Unlocked!).Add(new ShareInfo("Qm9vYmFyQm9vYmFyQm9vYQ", "services/Mail", "item", null, now, now.AddDays(1), 1, true, endpoint), "token");
        _session.Unlocked!.Save();
        using var screen = Screen();
        await Until(() => screen.Rows.Count == 1);

        Assert.Equal(expected, screen.Subheading);
    }

    [Theory]
    [InlineData("lock")]
    [InlineData("leave")]
    [InlineData("revoke")]
    [InlineData("nothing")]
    public async Task A_check_still_running_brings_back_no_link_that_left_meanwhile(string during)
    {
        using var held = new Held(_server);
        using var screen = On(held);
        screen.SelectedWhat = "env/acme-api/STRIPE_KEY";
        await screen.CreateCommand.PressAsync();
        await Until(() => screen.Rows.Count == 1);
        var gate = held.Gate = new TaskCompletionSource();
        screen.RefreshCommand.Execute(null);
        held.Gate = null;
        switch (during)
        {
            case "lock":
                _session.Lock(VaultLockReason.Manual);
                screen.Dispose();
                break;
            case "leave":
                screen.Dispose();
                break;
            case "revoke":
                screen.Selected = screen.Rows[0];
                await screen.RevokeCommand.PressAsync();
                Assert.Empty(screen.Rows);
                break;
        }

        gate.SetResult();
        await Until(() => !screen.RefreshCommand.IsRunning);

        Assert.Equal(during == "nothing" ? "Active · 0 of 1 views" : "", string.Join(";", screen.Rows.Select(row => row.State)));
    }

    [Theory]
    [InlineData("answers", "Revoked. The link no longer opens.", null)]
    [InlineData("refuses", null, "The link still opens.")]
    [InlineData("locked", null, null)]
    public async Task A_revoke_that_ends_after_the_page_was_left_still_says_its_result(string during, string? done, string? failed)
    {
        using var held = new Held(_server);
        List<string> failures = [];
        using var screen = On(held, failures.Add);
        screen.SelectedWhat = "env/acme-api/STRIPE_KEY";
        await screen.CreateCommand.PressAsync();
        _toasts.Clear();
        var gate = held.Gate = new TaskCompletionSource();
        screen.Selected = screen.Rows[0];
        screen.RevokeCommand.Execute(null);
        if (during == "locked")
        {
            _session.Lock(VaultLockReason.Manual);
        }

        held.Refuses = during == "refuses";
        screen.Dispose();
        gate.SetResult();
        await Until(() => !screen.RevokeCommand.IsRunning);

        Assert.Equal(done, _toasts.SingleOrDefault());
        Assert.Equal(failed is not null, failures.Count == 1);
        Assert.All(failures, why => Assert.EndsWith(failed!, why, StringComparison.Ordinal));
        Assert.Empty(screen.Rows);
        Assert.Null(screen.Error);
    }

    [Fact]
    public async Task Who_opened_an_ended_link_outlives_a_check_that_does_not_say()
    {
        using var held = new Held(_server);
        using var screen = On(held);
        screen.SelectedWhat = "env/acme-api/STRIPE_KEY";
        await screen.CreateCommand.PressAsync();
        var id = Assert.Single(screen.Rows).Id;
        _server.Opens[id] = [(_server.Now, "bob@example.com")];
        _server.OpenAll(id);
        await screen.RefreshCommand.PressAsync();
        var receipt = Assert.Single(screen.Rows).Receipt;
        Assert.Contains("bob@example.com", receipt, StringComparison.Ordinal);

        held.HidesReceipts = true;
        await screen.RefreshCommand.PressAsync();

        Assert.Equal(receipt, Assert.Single(screen.Rows).Receipt);
    }

    private SharingViewModel On(HttpMessageHandler handler, Action<string>? showFailure = null) => new(
        _session,
        _countdown,
        new ShareService(
            new ShareClient(handler, ShareEndpoint.Default),
            _clock,
            _vault.Home,
            AuditActor.Person,
            () => AuditLog.TryOpen(KeypasteHome.AuditPath(_vault.Home), _clock, out var log, out _) ? log : null),
        _toasts.Add,
        showFailure: showFailure);

    /// <summary>A server whose answers wait while <see cref="Gate"/> is set, that can't be reached while <see cref="Refuses"/>, and that doesn't say who opened a link while <see cref="HidesReceipts"/>.</summary>
    private sealed class Held(HttpMessageHandler inner) : DelegatingHandler(inner)
    {
        internal TaskCompletionSource? Gate { get; set; }

        internal bool Refuses { get; set; }

        internal bool HidesReceipts { get; set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (Gate is { } gate)
            {
                await gate.Task.ConfigureAwait(false);
            }

            return Refuses || (HidesReceipts && request.RequestUri!.AbsolutePath.EndsWith("/receipt", StringComparison.Ordinal)) ? throw new HttpRequestException("no route") : await base.SendAsync(request, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// A row names what its link carries, who it was for, and that it opens without a passphrase only where it does; an ended one says
    /// when it ended, with the newest link first.
    /// </summary>
    [Fact]
    public async Task ARow_SaysWhatItCarries_AndNamesOnlyAMissingPassphrase()
    {
        var now = _clock.GetUtcNow();
        var store = new ShareStore(_session.Unlocked!);

        // keypaste's own links have had two addresses, which a person knows as one site.
        void Keep(string id, string field, int age, int days, bool passphrase, string? recipient = null) =>
            store.Add(new ShareInfo(id, "services/Mail", field, recipient, now.AddDays(-age), now.AddDays(days - age), 1, passphrase, age == 40 ? "https://keypaste.com" : "https://api.keypaste.com"), "t" + id);

        Keep("Qm9vYmFyQm9vYmFyQm9vYQ", "item", 40, 7, passphrase: true);
        Keep("Qm9vYmFyQm9vYmFyQm9vYg", "API_KEY", 2, 7, passphrase: false);
        Keep("Qm9vYmFyQm9vYmFyQm9vYw", "username, notes", 1, 7, passphrase: true, recipient: "sam@example.com");
        Keep("Qm9vYmFyQm9vYmFyQm9vZA", "field item", 3, 7, passphrase: true);
        _session.Unlocked!.Save();

        using var screen = Screen();
        await Until(() => screen.Rows.Count == 4);

        Assert.Equal(["services/Mail", "API_KEY", "item", "services/Mail"], screen.Rows.Select(row => row.Title));
        Assert.Equal(
            ["username, notes · For sam@example.com", "Field of services/Mail · No passphrase", "Field of services/Mail", "Whole item"],
            screen.Rows.Select(row => row.Detail));
        Assert.Equal("Expires in 6 days", screen.Rows[0].When);
        Assert.Equal("Expired", screen.Rows[3].State);
        Assert.StartsWith("Expired ", screen.Rows[3].When, StringComparison.Ordinal);
        Assert.Equal("Revoke the link to API_KEY of services/Mail? It stops working for good.", screen.Rows[1].ConfirmText);
        Assert.Equal("4 links on keypaste.com", screen.Subheading);
    }

    private static Task Until(Func<bool> condition, [System.Runtime.CompilerServices.CallerArgumentExpression(nameof(condition))] string? expected = null) =>
        Eventually.HoldsAsync(condition, TimeSpan.FromSeconds(10), $"never held: {expected}");
}
