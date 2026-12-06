using System.IO.Pipes;
using System.Security.Cryptography;
using System.Text.Json;
using Keypaste.Core;
using Keypaste.Core.Approval;
using Keypaste.Core.Audit;
using Keypaste.Core.Ipc;
using Keypaste.Core.Ownership;
using Keypaste.Core.Sharing;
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
        _harness.AssertExit(CliApp.ExitSuccess, CliApp.Run(["share", "Work/github", "--reveal", "--no-passphrase", "--vault", _harness.VaultPath], _harness.NewContext(shareTransport: _server)));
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

    [Fact]
    public async Task Open_add_sends_the_item_to_the_app_which_names_it_and_its_sender_and_never_a_value()
    {
        var (link, id) = Made();
        await using var owner = Owner(ApprovalAnswer.ApprovedOnce);

        var exit = Held("open", link, "--add", "--yes");

        _harness.AssertExit(CliApp.ExitSuccess, exit);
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

        _harness.AssertExit(CliApp.ExitSuccess, Held("open", link, "--add", "--reveal", "--json", "--yes", "--title", "From Sam"));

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

        _harness.AssertExit(CliApp.ExitRefused, exit);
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

        _harness.AssertExit(CliApp.ExitNotFound, Held("open", link, "--add", "--yes"));

        Assert.Equal(0, owner.Channel.EditsAsked);
    }

    [Fact]
    public void Open_add_spends_no_view_when_nothing_answers_for_the_held_vault()
    {
        var (link, id) = Made();

        var exit = Held("open", link, "--add", "--yes");

        _harness.AssertExit(CliApp.ExitInternalError, exit);
        Assert.Equal(0, Opens(id));
        Assert.Null(Added("github"));
    }

    [Fact]
    public async Task Open_add_to_an_older_app_says_to_update_it_and_spends_no_view()
    {
        var (link, id) = Made();
        using var done = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        done.CancelAfter(_ownerWait);
        var owner = AnswerAsync(AttachReply.To("older-session") with { OwnerVersion = "0.0.1" }, readsEdit: false, done.Token);

        var exit = Held("open", link, "--add", "--yes");
        await owner;

        _harness.AssertExit(CliApp.ExitUsageError, exit);
        Assert.Contains(OwnerEdit.OlderAppForShares, _harness.Err, StringComparison.Ordinal);
        Assert.Equal(0, Opens(id));
    }

    [Fact]
    public void Open_add_with_nothing_holding_the_vault_adds_it_here_as_before()
    {
        var (link, _) = Made();
        _harness.Prompt.Enqueue(_master);

        _harness.AssertExit(CliApp.ExitSuccess, CliApp.Run(["share", "open", link, "--add", "--yes", "--vault", _harness.VaultPath], _harness.NewContext(shareTransport: _server)));

        Assert.Equal(_value, Added("github")!.Password);
        Assert.DoesNotContain("has this vault open", _harness.Err, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Revoke_has_the_app_end_the_link_forget_it_and_record_it_after_a_prompt_naming_it()
    {
        var (_, id) = Made();
        await using var owner = Owner(ApprovalAnswer.ApprovedOnce);

        var exit = Held("revoke", id[..8], "--json");

        _harness.AssertExit(CliApp.ExitSuccess, exit);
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

        _harness.AssertExit(CliApp.ExitRefused, Held("revoke", id));

        Assert.True(_server.Shares.ContainsKey(id));
        Assert.Single(Recorded());
        Assert.DoesNotContain(_server.Requests, request => request.Method == HttpMethod.Delete);
    }

    [Fact]
    public async Task Revoke_of_an_id_the_vault_does_not_record_exits_3_and_asks_nothing()
    {
        Made();
        await using var owner = Owner(ApprovalAnswer.ApprovedOnce);

        _harness.AssertExit(CliApp.ExitNotFound, Held("revoke", "zzzzzzzz"));

        Assert.Equal(0, owner.Channel.EditsAsked);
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

        _harness.AssertExit(CliApp.ExitInternalError, exit);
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

        _harness.AssertExit(CliApp.ExitSuccess, Held("revoke", "--expired"));

        Assert.Empty(Recorded());
        Assert.Contains("forgot 1 expired link", _harness.Err, StringComparison.Ordinal);
        Assert.Equal("keypaste share revoke --expired", owner.Channel.LastEdit!.Command);
        Assert.Contains(owner.AuditLines(), line => line.Contains("keypaste share revoke --expired forgets expired share links", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Revoke_expired_with_nothing_expired_asks_nobody()
    {
        await using var owner = Owner(ApprovalAnswer.ApprovedOnce);

        _harness.AssertExit(CliApp.ExitSuccess, Held("revoke", "--expired"));

        Assert.Contains("nothing has expired", _harness.Err, StringComparison.Ordinal);
        Assert.Equal(0, owner.Channel.EditsAsked);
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

        _harness.AssertExit(CliApp.ExitSuccess, exit);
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

        _harness.AssertExit(CliApp.ExitSuccess, exit);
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

    [Fact]
    public async Task Share_whose_copy_fails_says_the_app_made_the_link_and_how_to_end_it()
    {
        await using var owner = Owner(ApprovalAnswer.ApprovedOnce);
        _harness.Clipboard.SetStatus = Keypaste.Cli.Clipboard.ClipboardStatus.NoDisplay;

        _harness.AssertExit(CliApp.ExitInternalError, Held("Work/github", "--no-passphrase"));

        var id = Assert.Single(Recorded()).Id;
        Assert.Contains($"the link the app made still opens; end it with keypaste share revoke {id}", _harness.Err, StringComparison.Ordinal);
        Assert.Equal(1, owner.Channel.EditsAsked);
    }

    [Fact]
    public async Task Share_denied_in_the_app_uploads_nothing_and_exits_8()
    {
        await using var owner = Owner(ApprovalAnswer.Denied);

        _harness.AssertExit(CliApp.ExitRefused, Held("Work/github"));

        Assert.Empty(_server.Shares);
        Assert.Empty(Recorded());
        Assert.Null(_harness.Clipboard.Content);
        Assert.DoesNotContain("passphrase:", _harness.Err, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Share_of_an_item_the_vault_does_not_hold_exits_3_and_asks_nothing()
    {
        await using var owner = Owner(ApprovalAnswer.ApprovedOnce);

        _harness.AssertExit(CliApp.ExitNotFound, Held("Work/nothing"));

        Assert.Equal(0, owner.Channel.EditsAsked);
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

        _harness.AssertExit(CliApp.ExitInternalError, exit);
        Assert.Contains("so update it; no link was made", _harness.Err, StringComparison.Ordinal);
        Assert.Empty(_server.Shares);
    }

    /// <summary>An app older than this keypaste: answers attaching, then closes on what it does not know, reading it first when asked to.</summary>
    private async Task AnswerAsync(AttachReply reply, bool readsEdit, CancellationToken cancellationToken)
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
    }
}
