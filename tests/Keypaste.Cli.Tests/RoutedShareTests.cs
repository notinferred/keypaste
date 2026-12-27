using System.IO.Pipes;
using System.Security.Cryptography;
using System.Text.Json;
using Keypaste.Core;
using Keypaste.Core.Approval;
using Keypaste.Core.Audit;
using Keypaste.Core.Home;
using Keypaste.Core.Ipc;
using Keypaste.Core.Online;
using Keypaste.Core.Ownership;
using Keypaste.Core.Requests;
using Keypaste.Core.Tests;
using Keypaste.Infrastructure;
using Xunit;

namespace Keypaste.Cli.Tests;

/// <summary>
/// While the app has the vault open, <c>share open --add</c> opens the link here and sends what it held to the app as a new
/// item, once the app has answered so a vault nothing answers for spends no view, and <c>share revoke</c> has the app end the
/// link with the record the vault keeps; each is asked about in the app, naming names and never a value, and recorded.
/// </summary>
[Trait("Level", "Integration")]
public sealed class RoutedShareTests : IDisposable
{
    private const string _master = "routed-share-master";
    private const string _value = "gh-routed-value-THAT-MUST-NOT-SHOW";

    private static readonly TimeSpan _ownerWait = TimeSpan.FromSeconds(20);

    private readonly CliHarness _harness = new();
    private readonly FakeShareServer _server = new();
    private readonly string _pipe = "keypaste-tests-" + Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(8));

    public RoutedShareTests()
    {
        _harness.Environment[KeypasteHome.EnvironmentVariable] = _harness.Directory;
        _harness.SeedVault(_master, ("Work/github", _value));
        _harness.Environment[ApproverEndpoint.EnvironmentVariable] = _pipe;
        TestAccount.SignIn(_harness.Directory);
        TestAccount.AgreeToTerms(_harness.Directory);
        _harness.Prompt.PromptsSeen.Clear();
    }

    public void Dispose()
    {
        _server.Dispose();
        _harness.Dispose();
    }

    private UnlockedOwner Owner(ApprovalAnswer answer) => UnlockedOwner.Start(_harness, _pipe, _master, answer, shareTransport: _server);

    private VaultClaim HoldAsApp()
    {
        var home = KeypasteHome.Resolve(_harness.Environment[KeypasteHome.EnvironmentVariable]);
        Assert.True(VaultClaim.TryAcquire(home, _harness.VaultPath, OwnerKind.DesktopApp, out var claim, out var refusal), refusal);
        return claim;
    }

    /// <summary>Runs <c>keypaste share</c> with the vault held as the app holds it.</summary>
    private int Held(params string[] args)
    {
        using (HoldAsApp())
        {
            return CliApp.Run(["share", .. args, "--vault", _harness.VaultPath], _harness.NewContext(shareTransport: _server));
        }
    }

    /// <summary>A link made from this vault while nothing holds it, with its id.</summary>
    private (string Link, string Id) Made()
    {
        _harness.Prompt.Enqueue(_master);
        _harness.AssertExit(ExitCode.Success, CliApp.Run(["share", "Work/github", "--reveal", "--no-passphrase", "--vault", _harness.VaultPath], _harness.NewContext(shareTransport: _server)));
        var link = _harness.Out.Trim();
        Assert.True(ShareLink.TryParse(link, out var id, out _));
        _harness.Stdout.GetStringBuilder().Clear();
        _harness.Stderr.GetStringBuilder().Clear();
        return (link, id);
    }

    private List<ShareInfo> Recorded()
    {
        using var vault = ClaimedVault.Open(_harness.VaultPath, _master);
        return [.. new ShareStore(vault).List()];
    }

    private VaultEntry? Added(string title)
    {
        using var vault = ClaimedVault.Open(_harness.VaultPath, _master);
        return vault.Find(new EntryName(string.Empty, title));
    }

    private int Opens(string id) => _server.Opened.GetValueOrDefault(id);

    /// <summary>
    /// At a terminal <c>item</c> and <c>login</c> are words for more than one field, so an item holding a field of that name is refused
    /// before a link is made, whichever process holds the vault, and by the app once the person lets the terminal be told, and the refusal says what the word means.
    /// </summary>
    [Theory]
    [InlineData("item", "the whole item", true)]
    [InlineData("item", "the whole item", false)]
    [InlineData("login", "the username, password and URL", true)]
    [InlineData("login", "the username, password and URL", false)]
    public async Task A_word_the_item_holds_a_field_by_is_refused(string word, string means, bool held)
    {
        using (var vault = ClaimedVault.Open(_harness.VaultPath, _master))
        {
            Assert.True(vault.SetFields(new EntryName("Work", "github"), [new FieldWrite(word, "SENTINEL-NAMED-FIELD")]));
            vault.Save();
        }

        string[] args = ["Work/github", "--field", word, "--reveal", "--no-passphrase"];

        if (held)
        {
            await using var owner = Owner(ApprovalAnswer.ApprovedOnce);
            _harness.AssertExit(ExitCode.UsageError, Held(args));
            Assert.Equal(1, owner.Channel.EditsAsked);
            Assert.StartsWith("Nothing changes.", owner.Channel.LastEdit!.Changes[^1], StringComparison.Ordinal);
            Assert.DoesNotContain(owner.Channel.LastEdit.Changes, said => said.Contains("SENTINEL-NAMED-FIELD", StringComparison.Ordinal));
        }
        else
        {
            _harness.Prompt.Enqueue(_master);
            _harness.AssertExit(ExitCode.UsageError, CliApp.Run(["share", .. args, "--vault", _harness.VaultPath], _harness.NewContext(shareTransport: _server)));
        }

        Assert.Contains($"'Work/github' has a field called {word}, and here {word} means {means}", _harness.Err, StringComparison.Ordinal);
        Assert.Empty(_server.Shares);
        Assert.Empty(Recorded());
    }

    [Fact]
    public async Task Open_add_sends_the_item_to_the_app_which_names_it_and_its_sender_and_never_a_value()
    {
        var (link, id) = Made();
        await using var owner = Owner(ApprovalAnswer.ApprovedOnce);

        var exit = Held("open", link, "--add", "--yes");

        _harness.AssertExit(ExitCode.Success, exit);
        Assert.Equal(1, Opens(id));
        var prompt = owner.Channel.LastEdit!;
        Assert.Equal("keypaste share open --add", prompt.Command);
        Assert.Equal("github", prompt.Item);
        Assert.Contains($"Creates github from a share link {TestAccount.Email} sent, holding its password.", prompt.Changes);
        Assert.DoesNotContain(_value, string.Join("\n", prompt.Changes), StringComparison.Ordinal);
        Assert.Empty(_harness.Out);
        Assert.DoesNotContain(_value, _harness.Err, StringComparison.Ordinal);
        Assert.Contains("added as github", _harness.Err, StringComparison.Ordinal);

        var added = Added("github")!;
        Assert.Equal(_value, added.Password);
        Assert.Contains($"Shared by {TestAccount.Email}", added.Notes, StringComparison.Ordinal);
        Assert.Contains(owner.AuditLines(), line => line.Contains("keypaste share open --add adds an item from a share link", StringComparison.Ordinal)
            && line.Contains("\"decision\":\"granted\"", StringComparison.Ordinal));
        Assert.DoesNotContain(_value, string.Join("\n", owner.AuditLines()), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Open_add_with_reveal_and_json_prints_what_the_link_held_once_the_app_added_it()
    {
        var (link, _) = Made();
        await using var owner = Owner(ApprovalAnswer.ApprovedOnce);

        _harness.AssertExit(ExitCode.Success, Held("open", link, "--add", "--reveal", "--json", "--yes", "--title", "From Sam"));

        using var json = JsonDocument.Parse(_harness.Out);
        Assert.Equal(_value, Assert.Single(json.RootElement.EnumerateArray()).GetProperty("value").GetString());
        Assert.Equal(_value, Added("From Sam")!.Password);
    }

    [Fact]
    public async Task Open_add_denied_in_the_app_adds_nothing_exits_8_and_says_the_view_is_spent()
    {
        var (link, _) = Made();
        await using var owner = Owner(ApprovalAnswer.Denied);

        var exit = Held("open", link, "--add", "--yes");

        _harness.AssertExit(ExitCode.Refused, exit);
        Assert.Null(Added("github"));
        Assert.Contains("the item was not added; open it again with --reveal", _harness.Err, StringComparison.Ordinal);
        Assert.Empty(_harness.Out);
    }

    [Fact]
    public async Task Open_add_of_a_link_that_is_gone_exits_3_and_asks_nothing()
    {
        var (link, id) = Made();
        _server.OpenAll(id);
        await using var owner = Owner(ApprovalAnswer.ApprovedOnce);

        _harness.AssertExit(ExitCode.NotFound, Held("open", link, "--add", "--yes"));

        Assert.Equal(0, owner.Channel.EditsAsked);
    }

    [Fact]
    public void Open_add_spends_no_view_when_nothing_answers_for_the_held_vault()
    {
        var (link, id) = Made();

        var exit = Held("open", link, "--add", "--yes");

        _harness.AssertExit(ExitCode.InternalError, exit);
        Assert.Equal(0, Opens(id));
        Assert.Null(Added("github"));
    }

    /// <summary>
    /// An app that lists no edits, or lists them without the item from a link, takes none, whatever version it names, so a 1.0.0
    /// app beside a CLI that still names 1.0.0 is refused before the view is spent.
    /// </summary>
    [Theory]
    [InlineData("0.0.1", false)]
    [InlineData("1.0.0", false)]
    [InlineData("1.0.0", true)]
    public async Task Open_add_to_an_app_that_does_not_list_the_item_says_to_update_it_and_spends_no_view(string version, bool listsOthers)
    {
        var (link, id) = Made();
        using var done = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        done.CancelAfter(_ownerWait);
        var attach = AttachReply.To("older-session") with { OwnerVersion = version, Edits = listsOthers ? ["set", "rm"] : null };
        var owner = AnswerAsync(attach, readsEdit: false, done.Token);

        var exit = Held("open", link, "--add", "--yes");
        await owner;

        _harness.AssertExit(ExitCode.UsageError, exit);
        Assert.Contains(OwnerEdit.OlderAppForShares, _harness.Err, StringComparison.Ordinal);
        Assert.Equal(0, Opens(id));
    }

    [Fact]
    public void Open_add_with_nothing_holding_the_vault_adds_it_here_as_before()
    {
        var (link, _) = Made();
        _harness.Prompt.Enqueue(_master);

        _harness.AssertExit(ExitCode.Success, CliApp.Run(["share", "open", link, "--add", "--yes", "--vault", _harness.VaultPath], _harness.NewContext(shareTransport: _server)));

        Assert.Equal(_value, Added("github")!.Password);
        Assert.DoesNotContain("has this vault open", _harness.Err, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Revoke_has_the_app_end_the_link_forget_it_and_record_it_after_a_prompt_naming_it()
    {
        var (_, id) = Made();
        await using var owner = Owner(ApprovalAnswer.ApprovedOnce);

        var exit = Held("revoke", id[..8], "--json");

        _harness.AssertExit(ExitCode.Success, exit);
        Assert.False(_server.Shares.ContainsKey(id));
        Assert.Empty(Recorded());
        var prompt = owner.Channel.LastEdit!;
        Assert.Equal("keypaste share revoke", prompt.Command);
        Assert.Equal("Work/github", prompt.Item);
        Assert.Contains($"Ends the share link {id[..8]} to the password of Work/github, so it no longer opens, and forgets it.", prompt.Changes);
        using (var json = JsonDocument.Parse(_harness.Out))
        {
            Assert.Equal(id, json.RootElement.GetProperty("id").GetString());
            Assert.True(json.RootElement.GetProperty("revoked").GetBoolean());
        }

        var lines = owner.AuditLines();
        Assert.Contains(lines, line => line.Contains($"keypaste share revoke ends share {id[..8]}", StringComparison.Ordinal) && line.Contains("\"decision\":\"granted\"", StringComparison.Ordinal));
        Assert.Contains(lines, line => line.Contains("\"method\":\"share-revoked\"", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Revoke_denied_in_the_app_ends_nothing_and_exits_8()
    {
        var (_, id) = Made();
        await using var owner = Owner(ApprovalAnswer.Denied);

        _harness.AssertExit(ExitCode.Refused, Held("revoke", id));

        Assert.True(_server.Shares.ContainsKey(id));
        Assert.Single(Recorded());
        Assert.DoesNotContain(_server.Requests, request => request.Method == HttpMethod.Delete);
    }

    [Fact]
    public async Task Revoke_of_an_id_the_vault_does_not_record_exits_3_once_allowed()
    {
        Made();
        await using var owner = Owner(ApprovalAnswer.ApprovedOnce);

        _harness.AssertExit(ExitCode.NotFound, Held("revoke", "zzzzzzzz"));

        Assert.Equal(1, owner.Channel.EditsAsked);
        Assert.Contains("no share starts with 'zzzzzzzz'", _harness.Err, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Revoke_to_an_older_app_that_closes_on_it_says_to_update_and_ends_nothing()
    {
        var (_, id) = Made();
        using var done = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        done.CancelAfter(_ownerWait);
        var owner = AnswerAsync(AttachReply.To("older-session") with { OwnerVersion = "1.0.0" }, readsEdit: true, done.Token);

        var exit = Held("revoke", id);
        await owner;

        _harness.AssertExit(ExitCode.InternalError, exit);
        Assert.Contains("so update it; nothing was ended", _harness.Err, StringComparison.Ordinal);
        Assert.True(_server.Shares.ContainsKey(id));
        Assert.Single(Recorded());
    }

    [Fact]
    public async Task Revoke_expired_has_the_app_forget_every_expired_link()
    {
        // The fake service's clock is in the past, so the link it made has expired by this computer's.
        Made();
        await using var owner = Owner(ApprovalAnswer.ApprovedOnce);

        _harness.AssertExit(ExitCode.Success, Held("revoke", "--expired"));

        Assert.Empty(Recorded());
        Assert.Contains("forgot 1 expired link", _harness.Err, StringComparison.Ordinal);
        Assert.Equal("keypaste share revoke --expired", owner.Channel.LastEdit!.Command);
        Assert.Contains(owner.AuditLines(), line => line.Contains("keypaste share revoke --expired forgets expired share links", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Revoke_expired_with_nothing_expired_says_so_once_allowed()
    {
        await using var owner = Owner(ApprovalAnswer.ApprovedOnce);

        _harness.AssertExit(ExitCode.Success, Held("revoke", "--expired"));

        Assert.Contains("nothing has expired", _harness.Err, StringComparison.Ordinal);
        Assert.Equal(1, owner.Channel.EditsAsked);
    }

    /// <summary>The app's log, the vault's record and the service's transcript as one text, to search for what must never be in them.</summary>
    private string Kept(UnlockedOwner owner) => string.Join("\n", owner.AuditLines()) + "\n" + _server.Transcript;

    [Fact]
    public async Task Share_has_the_app_make_the_link_and_hand_it_back_to_copy_with_its_generated_passphrase()
    {
        await using var owner = Owner(ApprovalAnswer.ApprovedOnce);
        string? copied = null;
        _harness.ClearStrategy.DuringWait = () => copied = _harness.Clipboard.Content;

        var exit = Held("Work/github", "--views", "2", "--ttl", "1h");

        _harness.AssertExit(ExitCode.Success, exit);
        Assert.True(ShareLink.TryParse(copied!, out var id, out var key));
        var line = Assert.Single(_harness.Err.Split(Environment.NewLine), each => each.StartsWith("  passphrase: ", StringComparison.Ordinal));
        var passphrase = line["  passphrase: ".Length..line.IndexOf(" · ", StringComparison.Ordinal)];
        Assert.True(ShareCrypto.TryOpen(_server.Shares[id].Envelope, key, passphrase, out var payload, out _));
        Assert.Equal(_value, Assert.Single(payload.Fields).Value);
        Assert.Contains("  ✓ link copied · 2 views · expires ", _harness.Err, StringComparison.Ordinal);
        Assert.Empty(_harness.Out);
        Assert.True(_harness.ClearStrategy.Cleared);

        var prompt = owner.Channel.LastEdit!;
        Assert.Equal(("keypaste share", "Work/github"), (prompt.Command, prompt.Item));
        Assert.StartsWith("Makes a link to the password of Work/github that opens 2 times until ", prompt.Changes[0], StringComparison.Ordinal);
        Assert.EndsWith("(1h); only ciphertext is uploaded, and the link goes back to the terminal.", prompt.Changes[0], StringComparison.Ordinal);
        Assert.Contains("Seals it with six generated words, which go back to the terminal to send another way than the link.", prompt.Changes);
        var shown = string.Join("\n", prompt.Changes);
        Assert.DoesNotContain(_value, shown, StringComparison.Ordinal);

        Assert.Equal(id, Assert.Single(Recorded()).Id);
        Assert.Contains(owner.AuditLines(), each => each.Contains("keypaste share makes a share link, 2 views, 1h, passphrase", StringComparison.Ordinal));
        Assert.Contains(owner.AuditLines(), each => each.Contains("\"method\":\"share-created\"", StringComparison.Ordinal));
        Assert.All(owner.AuditLines(), each => Assert.Contains("\"actor\":\"terminal\"", each, StringComparison.Ordinal));
        foreach (var secret in new[] { _value, key, passphrase })
        {
            Assert.DoesNotContain(secret, Kept(owner), StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task Share_with_reveal_json_and_a_typed_passphrase_prints_the_link_the_app_made()
    {
        const string typed = "a typed passphrase long enough 7f3";
        await using var owner = Owner(ApprovalAnswer.ApprovedOnce);
        _harness.Prompt.Enqueue(typed);

        var exit = Held("github", "--reveal", "--json", "--passphrase", "--to", "sam");

        _harness.AssertExit(ExitCode.Success, exit);
        using var json = JsonDocument.Parse(_harness.Out);
        var root = json.RootElement;
        Assert.True(ShareLink.TryParse(root.GetProperty("link").GetString()!, out var id, out var key));
        Assert.Equal((id, "Work/github", "password", "sam", true, false), (root.GetProperty("id").GetString(), root.GetProperty("what").GetString(), root.GetProperty("field").GetString(), root.GetProperty("to").GetString(), root.GetProperty("passphrase").GetBoolean(), root.GetProperty("copied").GetBoolean()));
        Assert.Equal(86400, root.GetProperty("ttl_seconds").GetInt32());
        Assert.True(ShareCrypto.TryOpen(_server.Shares[id].Envelope, key, typed, out _, out _));
        Assert.Contains("Seals it with the passphrase the terminal sent.", owner.Channel.LastEdit!.Changes);
        Assert.DoesNotContain(typed, Kept(owner) + _harness.Err + _harness.Out, StringComparison.Ordinal);
        Assert.DoesNotContain(key, Kept(owner), StringComparison.Ordinal);
    }

    /// <summary>A vault reloaded while the service makes the link records it in the copy open then, not the one it was asked from.</summary>
    [Fact]
    public async Task Share_answered_after_the_app_reloaded_the_vault_is_recorded_in_the_open_copy()
    {
        await using var owner = Owner(ApprovalAnswer.ApprovedOnce);
        _server.OnRequest = _ =>
        {
            _server.OnRequest = null;
            owner.Reload();
        };

        _harness.AssertExit(ExitCode.Success, Held("Work/github", "--no-passphrase"));

        Assert.Equal(Assert.Single(_server.Shares).Key, Assert.Single(Recorded()).Id);
        owner.Edit(vault => Assert.Single(new ShareStore(vault).List()));
    }

    [Fact]
    public async Task Share_whose_copy_fails_ends_the_link_the_app_made_as_a_link_made_here_is()
    {
        await using var owner = Owner(ApprovalAnswer.ApprovedOnce);
        _harness.Clipboard.SetStatus = Keypaste.Cli.Clipboard.ClipboardStatus.NoDisplay;

        _harness.AssertExit(ExitCode.InternalError, Held("Work/github", "--no-passphrase"));

        Assert.Contains("the link the app made was ended, so pass --reveal to get a link on stdout", _harness.Err, StringComparison.Ordinal);
        Assert.Empty(_server.Shares);
        Assert.Equal(1, owner.Channel.EditsAsked);
    }

    [Fact]
    public async Task Share_of_a_field_the_item_lacks_is_refused_once_allowed()
    {
        await using var owner = Owner(ApprovalAnswer.ApprovedOnce);

        _harness.AssertExit(ExitCode.NotFound, Held("Work/github", "--field", "url"));

        Assert.Contains("keypaste share: 'Work/github' has no url to share", _harness.Err, StringComparison.Ordinal);
        Assert.Equal(1, owner.Channel.EditsAsked);
        Assert.Empty(_server.Shares);
    }

    /// <summary>A link the person allowed that the service then would not make leaves the allow's line and a second saying it was not made (law 3).</summary>
    [Fact]
    public async Task Share_the_service_fails_after_the_allow_records_that_no_link_was_made()
    {
        await using var owner = Owner(ApprovalAnswer.ApprovedOnce);
        _server.Unreachable = true;

        _harness.AssertExit(ExitCode.InternalError, Held("Work/github", "--no-passphrase"));

        var lines = owner.AuditLines().Where(each => each.Contains("keypaste share makes a share link", StringComparison.Ordinal)).ToList();
        Assert.Equal(2, lines.Count);
        Assert.Contains("\"granted\"", lines[0], StringComparison.Ordinal);
        Assert.Contains("\"denied\"", lines[1], StringComparison.Ordinal);
        Assert.Empty(Recorded());
    }

    /// <summary>
    /// A terminal that goes away while the app makes the link never sends its receipt, so the app ends the link and records why,
    /// whether it sees the terminal go before the link is made, at the connection's end, or only when the wait for the receipt
    /// runs out, as on a Windows pipe that reports the terminal gone late (#73).
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Share_whose_terminal_stops_waiting_while_the_link_is_made_is_ended_and_recorded(bool reloads)
    {
        var clock = new ManualClock();
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var posted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var owner = UnlockedOwner.Start(_harness, _pipe, _master, ApprovalAnswer.ApprovedOnce, shareTransport: _server, receiptClock: clock);
        using var claim = HoldAsApp();

        var client = await ApproverClient.TryConnectAsync(_pipe, _ownerWait, CancellationToken.None)
            ?? throw new InvalidOperationException("the owner's pipe did not answer");
        var attached = await client.AttachAsync(new AttachRequest(_harness.VaultPath), CancellationToken.None);
        _server.OnRequest = seen =>
        {
            if (seen.Method == HttpMethod.Post)
            {
                posted.TrySetResult();
            }
        };
        _server.Held = release.Task;

        var edit = new CreateShare("Work/github", "password", 3600, 1, ShareSeal.None, null, null) { Receipt = true };
        var asking = client.EditAsync(new EditRequest(edit) { Vault = _harness.VaultPath, Session = attached!.Session! }, CancellationToken.None).AsTask();
        await posted.Task.WaitAsync(_ownerWait, TestContext.Current.CancellationToken);

        // The terminal goes away while the service is making the link, as a person's Ctrl+C would.
        await client.DisposeAsync();
        await Task.WhenAny(asking).WaitAsync(_ownerWait, TestContext.Current.CancellationToken);

        if (reloads)
        {
            owner.Reload();
        }

        _server.Held = null;
        release.SetResult();

        bool Ended() => _server.Requests.Any(seen => seen.Method == HttpMethod.Delete);
        Eventually.Holds(() => Ended() || owner.PendingReceipts == 1, _ownerWait, "the app neither ended the link nor waited for its receipt");
        clock.Advance(SessionAuthority.ReceiptWait);

        Eventually.Holds(() => Ended() && _server.Shares.Count == 0, _ownerWait, () => $"the link the app made for a terminal that went away was not ended; the service holds {_server.Shares.Count}");
        Eventually.Holds(() => Recorded().Count == 0, _ownerWait, "the ended link is still recorded");
        Eventually.Holds(
            () => owner.AuditLines().Any(line => line.Contains("keypaste share makes a share link", StringComparison.Ordinal)
                && (line.Contains("\"undeliverable\"", StringComparison.Ordinal) || line.Contains("\"cancelled\"", StringComparison.Ordinal))),
            _ownerWait,
            () => "no line records that the link was ended because its terminal went away:\n" + string.Join("\n", owner.AuditLines()));
        Assert.Equal(1, owner.Channel.EditsAsked);
        Assert.Equal(0, owner.PendingReceipts);
    }

    /// <summary>A link the terminal received and said so is never ended, however long the app then waits.</summary>
    [Fact]
    public async Task Share_whose_terminal_confirms_the_link_is_never_ended()
    {
        var clock = new ManualClock();
        await using var owner = UnlockedOwner.Start(_harness, _pipe, _master, ApprovalAnswer.ApprovedOnce, shareTransport: _server, receiptClock: clock);

        _harness.AssertExit(ExitCode.Success, Held("Work/github", "--reveal", "--no-passphrase"));
        Assert.True(ShareLink.TryParse(_harness.Out.Trim(), out var id, out _));

        Assert.Equal(0, owner.PendingReceipts);
        clock.Advance(SessionAuthority.ReceiptWait * 2);

        Assert.True(_server.Shares.ContainsKey(id), "a link its terminal confirmed was ended");
        Assert.DoesNotContain(_server.Requests, seen => seen.Method == HttpMethod.Delete);
        Assert.DoesNotContain(owner.AuditLines(), line => line.Contains("\"undeliverable\"", StringComparison.Ordinal) && line.Contains("\"actor\":\"terminal\"", StringComparison.Ordinal));
    }

    /// <summary>A connection attached to the owner as a terminal's is, for sending it edits and receipts by hand.</summary>
    private async Task<(ApproverClient Client, string Session)> TerminalAsync()
    {
        var client = await ApproverClient.TryConnectAsync(_pipe, _ownerWait, CancellationToken.None)
            ?? throw new InvalidOperationException("the owner's pipe did not answer");
        var attached = await client.AttachAsync(new AttachRequest(_harness.VaultPath), CancellationToken.None);
        return (client, attached!.Session!);
    }

    /// <summary>Has the app make a link for a terminal that says it sends a receipt, and returns the link's id, sending none.</summary>
    private async Task<string> MadeAwaitingReceiptAsync(ApproverClient client, string session)
    {
        var edit = new CreateShare("Work/github", "password", 3600, 1, ShareSeal.None, null, null) { Receipt = true };
        var reply = await client.EditAsync(new EditRequest(edit) { Vault = _harness.VaultPath, Session = session }, CancellationToken.None);
        return Assert.Single(reply!.Done!.Names);
    }

    private ShareReceivedRequest Receipt(string id, string session) => new(id) { Vault = _harness.VaultPath, Session = session };

    /// <summary>A receipt naming another link, or sent on another connection, is refused and leaves the waiting link to its own receipt.</summary>
    [Fact]
    public async Task A_receipt_for_another_link_or_from_another_connection_is_refused_and_leaves_the_wait()
    {
        var clock = new ManualClock();
        await using var owner = UnlockedOwner.Start(_harness, _pipe, _master, ApprovalAnswer.ApprovedOnce, shareTransport: _server, receiptClock: clock);
        using var claim = HoldAsApp();
        var (terminal, session) = await TerminalAsync();
        var (other, otherSession) = await TerminalAsync();
        await using var holding = terminal;
        await using var elsewhere = other;
        var id = await MadeAwaitingReceiptAsync(terminal, session);

        Assert.False((await other.ShareReceivedAsync(Receipt(id, otherSession), CancellationToken.None))!.Taken);
        Assert.False((await terminal.ShareReceivedAsync(Receipt("not-" + id, session), CancellationToken.None))!.Taken);
        Assert.Equal(1, owner.PendingReceipts);

        Assert.True((await terminal.ShareReceivedAsync(Receipt(id, session), CancellationToken.None))!.Taken);
        clock.Advance(SessionAuthority.ReceiptWait * 2);

        Assert.Equal(0, owner.PendingReceipts);
        Assert.True(_server.Shares.ContainsKey(id));
        Assert.DoesNotContain(_server.Requests, seen => seen.Method == HttpMethod.Delete);
    }

    /// <summary>A lock between the Allow and the receipt doesn't refuse the receipt, so a link the terminal holds is never ended for it.</summary>
    [Fact]
    public async Task A_receipt_after_a_lock_is_taken_and_the_link_is_never_ended()
    {
        var clock = new ManualClock();
        await using var owner = UnlockedOwner.Start(_harness, _pipe, _master, ApprovalAnswer.ApprovedOnce, shareTransport: _server, receiptClock: clock);
        using var claim = HoldAsApp();
        var (terminal, session) = await TerminalAsync();
        await using var holding = terminal;
        var id = await MadeAwaitingReceiptAsync(terminal, session);

        owner.Lifetime.End();

        Assert.True((await terminal.ShareReceivedAsync(Receipt(id, session), CancellationToken.None))!.Taken);
        clock.Advance(SessionAuthority.ReceiptWait * 2);

        Assert.True(_server.Shares.ContainsKey(id), "a link whose receipt came after a lock was ended");
        Assert.DoesNotContain(_server.Requests, seen => seen.Method == HttpMethod.Delete);
    }

    /// <summary>A second link on a connection whose first was never confirmed ends the first as unreceived rather than forgetting it.</summary>
    [Fact]
    public async Task A_second_link_before_the_first_receipt_ends_the_first_as_unreceived()
    {
        var clock = new ManualClock();
        await using var owner = UnlockedOwner.Start(_harness, _pipe, _master, ApprovalAnswer.ApprovedOnce, shareTransport: _server, receiptClock: clock);
        using var claim = HoldAsApp();
        var (terminal, session) = await TerminalAsync();
        await using var holding = terminal;

        var first = await MadeAwaitingReceiptAsync(terminal, session);
        var second = await MadeAwaitingReceiptAsync(terminal, session);

        Eventually.Holds(() => !_server.Shares.ContainsKey(first), _ownerWait, "the first link, never confirmed, still opens after a second was made");
        Assert.True(_server.Shares.ContainsKey(second));
        Assert.Equal(1, owner.PendingReceipts);
        Assert.Contains(owner.AuditLines(), line => line.Contains("\"undeliverable\"", StringComparison.Ordinal) && line.Contains("\"actor\":\"terminal\"", StringComparison.Ordinal));
    }

    /// <summary>A terminal older than receipts asks for none, so its link counts as received once the reply is written and is never ended.</summary>
    [Fact]
    public async Task Share_from_a_terminal_older_than_receipts_is_never_ended()
    {
        var clock = new ManualClock();
        await using var owner = UnlockedOwner.Start(_harness, _pipe, _master, ApprovalAnswer.ApprovedOnce, shareTransport: _server, receiptClock: clock);
        using var claim = HoldAsApp();

        var client = await ApproverClient.TryConnectAsync(_pipe, _ownerWait, CancellationToken.None)
            ?? throw new InvalidOperationException("the owner's pipe did not answer");
        string id;

        await using (client)
        {
            var attached = await client.AttachAsync(new AttachRequest(_harness.VaultPath), CancellationToken.None);
            var edit = new CreateShare("Work/github", "password", 3600, 1, ShareSeal.None, null, null);
            var reply = await client.EditAsync(new EditRequest(edit) { Vault = _harness.VaultPath, Session = attached!.Session! }, CancellationToken.None);

            id = Assert.Single(reply!.Done!.Names);
            Assert.Equal(0, owner.PendingReceipts);
        }

        clock.Advance(SessionAuthority.ReceiptWait * 2);

        Assert.True(_server.Shares.ContainsKey(id), "an older terminal's link was ended");
        Assert.DoesNotContain(_server.Requests, seen => seen.Method == HttpMethod.Delete);
    }

    /// <summary>
    /// A link whose reply never reached its terminal, as when the terminal goes between the decision and the write and the pipe
    /// says so only then, as a Windows pipe can, is recorded as undelivered and ended (#73).
    /// </summary>
    [Fact]
    public async Task Share_whose_reply_never_reaches_its_terminal_is_ended_and_recorded()
    {
        await using var owner = Owner(ApprovalAnswer.ApprovedOnce);
        var made = MadeThroughTheApp();

        var request = ApproverProtocol.Encode(new EditRequest(new CreateShare("Work/github", "password", 3600, 1, ShareSeal.None, null, null)) { Vault = _harness.VaultPath, Session = "a session the terminal had" });
        var reply = ApproverProtocol.Encode(new EditReply(AuditDecision.Granted, AuditMethod.Prompt, "a person allowed it, and the link was made")
        {
            Done = new EditDone(EditAction.CreateShare, EditOutcome.ShareCreated, "Work/github")
            {
                Names = [made],
                Handover = new ShareHandover("https://share.keypaste.com/#unused", null, new DateTimeOffset(2026, 7, 26, 15, 3, 11, TimeSpan.Zero), null),
            },
            Recorded = true,
        });

        await owner.UndeliveredAsync(request, reply).WaitAsync(_ownerWait, TestContext.Current.CancellationToken);

        Assert.False(_server.Shares.ContainsKey(made), "the link whose reply never reached its terminal still opens");
        Assert.Contains(_server.Requests, seen => seen.Method == HttpMethod.Delete && seen.Uri.AbsolutePath.EndsWith(made, StringComparison.Ordinal));
        Assert.Contains(owner.AuditLines(), line => line.Contains("keypaste share makes a share link", StringComparison.Ordinal) && line.Contains("\"undeliverable\"", StringComparison.Ordinal) && line.Contains("\"actor\":\"terminal\"", StringComparison.Ordinal));
        Assert.Empty(Recorded());
    }

    /// <summary>A reply that hands over no link, or answers anything but a link's making, takes nothing back and records nothing.</summary>
    [Theory]
    [InlineData("revoke")]
    [InlineData("no link")]
    public async Task An_undelivered_reply_that_hands_over_no_link_changes_nothing(string kind)
    {
        await using var owner = Owner(ApprovalAnswer.ApprovedOnce);
        var made = MadeThroughTheApp();
        var lines = owner.AuditLines().Count;

        TerminalEdit edit = kind == "revoke" ? new RevokeShare(made) : new CreateShare("Work/github", "password", 3600, 1, ShareSeal.None, null, null);
        var request = ApproverProtocol.Encode(new EditRequest(edit) { Vault = _harness.VaultPath, Session = "a session the terminal had" });
        var reply = ApproverProtocol.Encode(new EditReply(AuditDecision.Granted, AuditMethod.Prompt, "a person allowed it")
        {
            Done = new EditDone(edit.Action, kind == "revoke" ? EditOutcome.ShareRevoked : EditOutcome.ShareCreated, "Work/github") { Names = [made] },
            Recorded = true,
        });

        await owner.UndeliveredAsync(request, reply).WaitAsync(_ownerWait, TestContext.Current.CancellationToken);

        Assert.True(_server.Shares.ContainsKey(made), "a link was ended for a reply that handed none over");
        Assert.DoesNotContain(_server.Requests, seen => seen.Method == HttpMethod.Delete);
        Assert.Equal(lines, owner.AuditLines().Count);
    }

    /// <summary>A lock during the delivery leaves the link open, and the undeliverable line still says what happened (#73).</summary>
    [Fact]
    public async Task An_undelivered_link_after_a_lock_is_recorded_and_left_open()
    {
        await using var owner = Owner(ApprovalAnswer.ApprovedOnce);
        var made = MadeThroughTheApp();
        owner.Lifetime.End();

        var request = ApproverProtocol.Encode(new EditRequest(new CreateShare("Work/github", "password", 3600, 1, ShareSeal.None, null, null)) { Vault = _harness.VaultPath, Session = "a session the terminal had" });
        var reply = ApproverProtocol.Encode(new EditReply(AuditDecision.Granted, AuditMethod.Prompt, "a person allowed it, and the link was made")
        {
            Done = new EditDone(EditAction.CreateShare, EditOutcome.ShareCreated, "Work/github")
            {
                Names = [made],
                Handover = new ShareHandover("https://share.keypaste.com/#unused", null, new DateTimeOffset(2026, 7, 26, 15, 3, 11, TimeSpan.Zero), null),
            },
            Recorded = true,
        });

        await owner.UndeliveredAsync(request, reply).WaitAsync(_ownerWait, TestContext.Current.CancellationToken);

        Assert.True(_server.Shares.ContainsKey(made));
        Assert.DoesNotContain(_server.Requests, seen => seen.Method == HttpMethod.Delete);
        Assert.Contains(owner.AuditLines(), line => line.Contains("keypaste share makes a share link", StringComparison.Ordinal) && line.Contains("\"undeliverable\"", StringComparison.Ordinal) && line.Contains("\"actor\":\"terminal\"", StringComparison.Ordinal));
    }

    /// <summary>Makes a link through the app as a terminal would, and returns its id.</summary>
    private string MadeThroughTheApp()
    {
        _harness.AssertExit(ExitCode.Success, Held("Work/github", "--reveal", "--no-passphrase"));
        Assert.True(ShareLink.TryParse(_harness.Out.Trim(), out var id, out _));
        Assert.True(_server.Shares.ContainsKey(id));
        _harness.ResetOutput();
        return id;
    }

    [Fact]
    public async Task Share_whose_reply_holds_no_link_is_refused_cleanly()
    {
        using var done = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        done.CancelAfter(_ownerWait);
        var made = new EditReply(AuditDecision.Granted, AuditMethod.Prompt, "a person allowed it")
        {
            Done = new EditDone(EditAction.CreateShare, EditOutcome.ShareCreated, "Work/github"),
            Recorded = true,
        };
        var owner = AnswerAsync(AttachReply.To("current-session") with { Edits = ApproverWire.EditWords }, readsEdit: true, done.Token, made);

        var exit = Held("Work/github", "--no-passphrase");
        await owner;

        _harness.AssertExit(ExitCode.InternalError, exit);
        Assert.Contains("the keypaste app said the link was made but did not hand it over", _harness.Err, StringComparison.Ordinal);
        Assert.Null(_harness.Clipboard.Content);
    }

    [Fact]
    public async Task Share_denied_in_the_app_uploads_nothing_and_exits_8()
    {
        await using var owner = Owner(ApprovalAnswer.Denied);

        _harness.AssertExit(ExitCode.Refused, Held("Work/github"));

        Assert.Empty(_server.Shares);
        Assert.Empty(Recorded());
        Assert.Null(_harness.Clipboard.Content);
        Assert.DoesNotContain("passphrase:", _harness.Err, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Share_of_an_item_the_vault_does_not_hold_exits_3_once_allowed()
    {
        await using var owner = Owner(ApprovalAnswer.ApprovedOnce);

        _harness.AssertExit(ExitCode.NotFound, Held("Work/nothing"));

        Assert.Equal(1, owner.Channel.EditsAsked);
        Assert.Contains("keypaste share: no item 'Work/nothing'", _harness.Err, StringComparison.Ordinal);
        Assert.Empty(_server.Shares);
    }

    [Fact]
    public async Task Share_to_an_older_app_that_closes_on_it_says_to_update_and_makes_no_link()
    {
        using var done = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        done.CancelAfter(_ownerWait);
        var owner = AnswerAsync(AttachReply.To("older-session") with { OwnerVersion = "1.0.0" }, readsEdit: true, done.Token);

        var exit = Held("Work/github");
        await owner;

        _harness.AssertExit(ExitCode.InternalError, exit);
        Assert.Contains("so update it; no link was made", _harness.Err, StringComparison.Ordinal);
        Assert.Empty(_server.Shares);
    }

    /// <summary>An app older than this keypaste: answers attaching, then closes on what it does not know, reading it first when asked to.</summary>
    private async Task AnswerAsync(AttachReply reply, bool readsEdit, CancellationToken cancellationToken, EditReply? then = null)
    {
        await using var server = new NamedPipeServerStream(
            _pipe, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        await server.WaitForConnectionAsync(cancellationToken);
        using var framer = new MessageFramer(server, ownsStream: false);

        Assert.True(ApproverProtocol.TryDecode(await framer.ReadAsync(cancellationToken), out AttachRequest? _));
        await framer.WriteAsync(ApproverProtocol.Encode(reply), cancellationToken);

        if (readsEdit)
        {
            await framer.ReadAsync(cancellationToken);
        }

        if (then is not null)
        {
            await framer.WriteAsync(ApproverProtocol.Encode(then), cancellationToken);
        }
    }
}
