using System.Security.Cryptography;
using Keypaste.Core;
using Keypaste.Core.Approval;
using Keypaste.Core.Audit;
using Keypaste.Core.Home;
using Keypaste.Core.Ipc;
using Keypaste.Core.Ownership;
using Keypaste.Core.Requests;
using Keypaste.Core.Tests;
using Xunit;

namespace Keypaste.Cli.Tests;

/// <summary>
/// While the app has the vault open, <c>set --attach</c> sends the file in parts ahead of its edit and <c>rm --attachment</c>
/// sends its removal, each asked about in the app naming the item, the attachment and, for a file, its size and whether it
/// adds or replaces. A file over the cap is refused before anything is sent and by the app too, and parts no matching edit
/// takes are released and write nothing.
/// </summary>
[Trait("Level", "Integration")]
public sealed class RoutedAttachmentTests : IDisposable
{
    private const string _master = "routed-attachment-master";

    private static readonly EntryName _github = new("Work", "github");
    private static readonly TimeSpan _bound = TimeSpan.FromSeconds(10);

    private readonly CliHarness _harness = new();
    private readonly string _pipe = "keypaste-tests-" + Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(8));

    public RoutedAttachmentTests()
    {
        _harness.SeedVault(_master, ("Work/github", "gh-before"));
        _harness.Prompt.PromptsSeen.Clear();
        _harness.Environment[ApproverEndpoint.EnvironmentVariable] = _pipe;
        _harness.Environment[KeypasteHome.EnvironmentVariable] = _harness.Directory;
    }

    public void Dispose() => _harness.Dispose();

    private UnlockedOwner Owner(ApprovalAnswer answer) => UnlockedOwner.Start(_harness, _pipe, _master, answer);

    private VaultClaim HoldAsApp()
    {
        var home = KeypasteHome.Resolve(_harness.Environment[KeypasteHome.EnvironmentVariable]);
        Assert.True(VaultClaim.TryAcquire(home, _harness.VaultPath, OwnerKind.DesktopApp, out var claim, out var refusal), refusal);
        return claim;
    }

    private string Written(string name, byte[] bytes)
    {
        var path = Path.Combine(_harness.Directory, name);
        File.WriteAllBytes(path, bytes);
        return path;
    }

    private int Run(params string[] args)
    {
        using (HoldAsApp())
        {
            return _harness.Run([.. args, "--vault", _harness.VaultPath]);
        }
    }

    private void Seed(string name, byte[] bytes)
    {
        using var vault = ClaimedVault.Open(_harness.VaultPath, _master);
        using var content = new MemoryStream(bytes);
        Assert.True(vault.AddAttachment(_github, name, content, out _));
        vault.Save();
    }

    /// <summary>Each attachment the vault file holds, by name, read back after the owner saved it.</summary>
    private Dictionary<string, byte[]> Held()
    {
        var saves = Directory.CreateTempSubdirectory("keypaste-routed-attachment-").FullName;

        try
        {
            using var vault = ClaimedVault.Open(_harness.VaultPath, _master);

            return vault.Attachments(_github)!.ToDictionary(
                attachment => attachment.Name,
                attachment =>
                {
                    var path = Path.Combine(saves, Guid.NewGuid().ToString("N"));
                    Assert.Equal(AttachmentSaveOutcome.Saved, vault.SaveAttachment(_github, attachment.Name, path, out _));
                    return File.ReadAllBytes(path);
                },
                StringComparer.Ordinal);
        }
        finally
        {
            Directory.Delete(saves, recursive: true);
        }
    }

    /// <summary>A connection attached to the owner as a terminal's is, for sending it parts and edits by hand.</summary>
    private async Task<(ApproverClient Client, string Session)> AttachedAsync()
    {
        var client = await ApproverClient.TryConnectAsync(_pipe, _bound, CancellationToken.None)
            ?? throw new InvalidOperationException("the owner's pipe did not answer");
        var attached = await client.AttachAsync(new AttachRequest(_harness.VaultPath), CancellationToken.None);
        Assert.True(attached is { Attached: true, Session: not null }, attached?.Reason);
        return (client, attached!.Session!);
    }

    private AttachmentPartRequest Part(string session, int total, int offset, byte[] data) =>
        new(total, offset, data) { Vault = _harness.VaultPath, Session = session };

    [Fact]
    public async Task An_edit_on_another_connection_cannot_take_the_parts_one_connection_sent()
    {
        var before = File.ReadAllBytes(_harness.VaultPath);
        byte[] bytes = [1, 2, 3, 4];
        var named = AttachFile.Of(_github, "notes.txt", bytes);
        await using var owner = Owner(ApprovalAnswer.ApprovedOnce);
        var (sender, session) = await AttachedAsync();
        var (other, otherSession) = await AttachedAsync();
        await using var sending = sender;
        await using var taking = other;

        Assert.True((await sender.AddAttachmentPartAsync(Part(session, bytes.Length, 0, [.. bytes]), CancellationToken.None))!.Accepted);

        var reply = await other.EditAsync(new EditRequest(named with { Content = null }) { Vault = _harness.VaultPath, Session = otherSession }, CancellationToken.None);

        Assert.NotNull(reply);
        Assert.Equal((AuditDecision.Denied, AuditMethod.InvalidRequest), (reply.Decision, reply.Method));
        Assert.Contains("did not arrive whole", reply.Reason, StringComparison.Ordinal);
        Assert.Equal(0, owner.Channel.EditsAsked);
        Assert.Equal(1, owner.StagedFiles);
        Assert.Equal(before, File.ReadAllBytes(_harness.VaultPath));
    }

    /// <summary>Two vaults open in one app share one file's slot, and each numbers its connections from one, so neither may touch the other's file.</summary>
    [Fact]
    public async Task A_connection_to_another_vault_neither_adds_to_nor_drops_the_file_one_vault_holds()
    {
        using var other = new CliHarness();
        other.SeedVault(_master, ("Work/github", "other-before"));
        other.Environment[KeypasteHome.EnvironmentVariable] = other.Directory;
        var otherPipe = "keypaste-tests-" + Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(8));
        var shared = new AttachmentStaging();
        byte[] bytes = [1, 2, 3, 4];

        await using var owner = UnlockedOwner.Start(_harness, _pipe, _master, ApprovalAnswer.ApprovedOnce, staging: shared);
        await using var otherOwner = UnlockedOwner.Start(other, otherPipe, _master, ApprovalAnswer.ApprovedOnce, staging: shared);
        var (sender, session) = await AttachedAsync();
        await using var sending = sender;

        Assert.True((await sender.AddAttachmentPartAsync(Part(session, bytes.Length, 0, [1, 2]), CancellationToken.None))!.Accepted);

        var client = await ApproverClient.TryConnectAsync(otherPipe, _bound, CancellationToken.None)
            ?? throw new InvalidOperationException("the other owner's pipe did not answer");
        await using (client)
        {
            var attached = await client.AttachAsync(new AttachRequest(other.VaultPath), CancellationToken.None);
            var part = new AttachmentPartRequest(bytes.Length, 2, [9, 9]) { Vault = other.VaultPath, Session = attached!.Session! };
            Assert.False((await client.AddAttachmentPartAsync(part, CancellationToken.None))!.Accepted);
        }

        Assert.True((await sender.AddAttachmentPartAsync(Part(session, bytes.Length, 2, [3, 4]), CancellationToken.None))!.Accepted);
        var reply = await sender.EditAsync(new EditRequest(AttachFile.Of(_github, "notes.txt", bytes) with { Content = null }) { Vault = _harness.VaultPath, Session = session }, CancellationToken.None);

        Assert.Equal(AuditDecision.Granted, reply!.Decision);
        Assert.Equal(bytes, Held()["notes.txt"]);
    }

    [Fact]
    public async Task A_lock_frees_the_file_being_sent_and_its_edit_then_writes_nothing()
    {
        var before = File.ReadAllBytes(_harness.VaultPath);
        await using var owner = Owner(ApprovalAnswer.ApprovedOnce);
        var (client, session) = await AttachedAsync();
        await using var connection = client;

        Assert.True((await client.AddAttachmentPartAsync(Part(session, 64, 0, new byte[32]), CancellationToken.None))!.Accepted);
        Assert.Equal(1, owner.StagedFiles);

        owner.Lifetime.End();

        Eventually.Holds(() => owner.StagedFiles == 0, _bound, "the owner still holds a file's parts after the vault was locked");
        Assert.Equal(0, owner.Channel.EditsAsked);
        Assert.Equal(before, File.ReadAllBytes(_harness.VaultPath));
    }

    [Fact]
    public async Task A_second_file_is_refused_while_another_is_being_sent()
    {
        await using var owner = Owner(ApprovalAnswer.ApprovedOnce);
        var (first, session) = await AttachedAsync();
        var (second, secondSession) = await AttachedAsync();
        await using var holding = first;
        await using var waiting = second;

        Assert.True((await first.AddAttachmentPartAsync(Part(session, 64, 0, new byte[32]), CancellationToken.None))!.Accepted);

        var refused = await second.AddAttachmentPartAsync(Part(secondSession, 8, 0, new byte[8]), CancellationToken.None);

        Assert.False(refused!.Accepted);
        Assert.Contains("another file is being sent to the keypaste app", refused.Reason, StringComparison.Ordinal);
        Assert.Equal(1, owner.StagedFiles);
    }

    /// <summary>A file larger than one part reaches the app whole, the prompt names it, and the done line is the one the verb prints itself.</summary>
    [Fact]
    public async Task An_allowed_attach_sends_the_file_in_parts_and_the_app_saves_it()
    {
        var bytes = RandomNumberGenerator.GetBytes((3 * ApproverWire.MaximumAttachmentPartBytes) + 100);

        await using (var owner = Owner(ApprovalAnswer.ApprovedOnce))
        {
            _harness.AssertExit(ExitCode.Success, Run("set", "Work/github", "--attach", Written("statement.pdf", bytes)));

            Assert.DoesNotContain(CliHarness.MasterPasswordPrompt, _harness.Prompt.PromptsSeen);
            Assert.Equal(1, owner.Channel.EditsAsked);
            Assert.Equal("keypaste set --attach", owner.Channel.LastEdit!.Command);
            Assert.Equal(["Adds the file the terminal sent to Work/github as the attachment statement.pdf, 72.1 KiB."], owner.Channel.LastEdit.Changes);
            Assert.Contains("  ✓ attached statement.pdf to Work/github · 72.1 KiB" + Environment.NewLine, _harness.Err, StringComparison.Ordinal);
            Assert.Equal(0, owner.StagedFiles);
            Assert.Contains(owner.AuditLines(), line => line.Contains("\"terminal_edit\"", StringComparison.Ordinal) && line.Contains("\"granted\"", StringComparison.Ordinal));
        }

        Assert.Equal(bytes, Held()["statement.pdf"]);
    }

    /// <summary>An item not there yet is created holding the file, as one approved edit the app makes.</summary>
    [Fact]
    public async Task An_allowed_attach_to_an_item_not_there_yet_creates_it_holding_the_file()
    {
        await using (var owner = Owner(ApprovalAnswer.ApprovedOnce))
        {
            _harness.AssertExit(ExitCode.Success, Run("set", "Work/aws", "--attach", Written("credentials", "aws-file"u8.ToArray())));

            Assert.Equal(1, owner.Channel.EditsAsked);
            Assert.Equal(["Creates Work/aws holding the file the terminal sent as the attachment credentials, 8 bytes."], owner.Channel.LastEdit!.Changes);
            Assert.Contains("  ✓ created Work/aws holding credentials · 8 bytes" + Environment.NewLine, _harness.Err, StringComparison.Ordinal);
        }

        using var vault = ClaimedVault.Open(_harness.VaultPath, _master);
        Assert.Equal([new EntryAttachment("credentials", 8)], vault.Attachments(new EntryName("Work", "aws")));
    }

    [Fact]
    public async Task An_allowed_attach_over_an_attachment_of_that_name_replaces_it_and_says_so()
    {
        Seed("Recovery codes.txt", [1, 2, 3]);

        await using (var owner = Owner(ApprovalAnswer.ApprovedOnce))
        {
            _harness.AssertExit(ExitCode.Success, Run("set", "Work/github", "--attach", Written("newer.txt", [4, 5]), "--name", "Recovery codes.txt"));
            Assert.Equal(["Replaces the attachment Recovery codes.txt on Work/github with the file the terminal sent, 2 bytes; what it held stays in history."], owner.Channel.LastEdit!.Changes);
        }

        Assert.Contains("  ✓ replaced Recovery codes.txt on Work/github · 2 bytes · what it held stays in history" + Environment.NewLine, _harness.Err, StringComparison.Ordinal);
        Assert.Equal(new byte[] { 4, 5 }, Assert.Single(Held()).Value);
    }

    [Fact]
    public async Task An_allowed_removal_of_an_attachment_is_made_by_the_app()
    {
        Seed("notes.txt", [1, 2, 3]);

        await using (var owner = Owner(ApprovalAnswer.ApprovedOnce))
        {
            _harness.AssertExit(ExitCode.Success, Run("rm", "Work/github", "--attachment", "notes.txt"));

            Assert.Equal("keypaste rm --attachment", owner.Channel.LastEdit!.Command);
            Assert.Equal(["Removes the attachment notes.txt from Work/github; it stays in history."], owner.Channel.LastEdit.Changes);
        }

        Assert.Contains("  ✓ removed notes.txt from Work/github · it stays in history" + Environment.NewLine, _harness.Err, StringComparison.Ordinal);
        Assert.Empty(Held());
    }

    [Theory]
    [InlineData("rm", "Work/absent", "keypaste rm: no item 'Work/absent'")]
    [InlineData("rm", "Work/github", "keypaste rm: 'Work/github' has no attachment 'notes.txt'")]
    public async Task A_missing_item_or_attachment_is_refused_by_the_app_in_the_verbs_words(string verb, string item, string said)
    {
        var before = File.ReadAllBytes(_harness.VaultPath);
        await using var owner = Owner(ApprovalAnswer.ApprovedOnce);

        _harness.AssertExit(
            ExitCode.NotFound,
            verb == "set" ? Run("set", item, "--attach", Written("notes.txt", [1])) : Run("rm", item, "--attachment", "notes.txt"));

        Assert.Contains(said, _harness.Err, StringComparison.Ordinal);
        Assert.Equal(0, owner.Channel.EditsAsked);
        Assert.Equal(0, owner.StagedFiles);
        Assert.Equal(before, File.ReadAllBytes(_harness.VaultPath));
    }

    [Fact]
    public async Task Json_names_the_attachment_and_its_size_and_never_its_bytes()
    {
        await using (Owner(ApprovalAnswer.ApprovedOnce))
        {
            _harness.AssertExit(ExitCode.Success, Run("set", "Work/github", "--attach", Written("notes.txt", "secret-bytes"u8.ToArray()), "--json"));
        }

        using (var attached = System.Text.Json.JsonDocument.Parse(_harness.Out))
        {
            Assert.Equal("attachment_added", attached.RootElement.GetProperty("outcome").GetString());
            Assert.Equal("notes.txt", attached.RootElement.GetProperty("names")[0].GetString());
            Assert.Equal(12, attached.RootElement.GetProperty("size").GetInt64());
        }

        Assert.DoesNotContain("secret-bytes", _harness.Out, StringComparison.Ordinal);
        _harness.ResetOutput();

        await using (Owner(ApprovalAnswer.ApprovedOnce))
        {
            _harness.AssertExit(ExitCode.Success, Run("rm", "Work/github", "--attachment", "notes.txt", "--json"));
        }

        using var removed = System.Text.Json.JsonDocument.Parse(_harness.Out);
        Assert.Equal("attachment_removed", removed.RootElement.GetProperty("outcome").GetString());
    }

    [Fact]
    public async Task A_denied_attach_writes_nothing_and_exits_refused()
    {
        var before = File.ReadAllBytes(_harness.VaultPath);
        await using var owner = Owner(ApprovalAnswer.Denied);

        _harness.AssertExit(ExitCode.Refused, Run("set", "Work/github", "--attach", Written("notes.txt", [1, 2, 3])));

        Assert.Equal(1, owner.Channel.EditsAsked);
        Assert.Contains("keypaste set: not saved: a person refused this change", _harness.Err, StringComparison.Ordinal);
        Assert.Equal(0, owner.StagedFiles);
        Assert.Equal(before, File.ReadAllBytes(_harness.VaultPath));
    }

    [Fact]
    public async Task A_file_over_the_cap_is_refused_before_anything_is_sent()
    {
        await using var owner = Owner(ApprovalAnswer.ApprovedOnce);

        _harness.AssertExit(ExitCode.UsageError, Run("set", "Work/github", "--attach", Written("large.bin", new byte[EntryAttachment.MaximumSize + 1])));

        Assert.Contains("is larger than 5 MiB, the most keypaste attaches", _harness.Err, StringComparison.Ordinal);
        Assert.DoesNotContain("has this vault open", _harness.Err, StringComparison.Ordinal);
        Assert.Equal(0, owner.Channel.EditsAsked);
    }

    [Fact]
    public async Task The_app_refuses_a_file_over_the_cap_at_its_first_part_and_holds_nothing()
    {
        await using var owner = Owner(ApprovalAnswer.ApprovedOnce);
        var (client, session) = await AttachedAsync();
        await using var connection = client;

        var reply = await client.AddAttachmentPartAsync(Part(session, EntryAttachment.MaximumSize + 1, 0, new byte[16]), CancellationToken.None);

        Assert.NotNull(reply);
        Assert.Equal((false, 0, (EditRefusalKind?)EditRefusalKind.Invalid), (reply.Accepted, reply.Received, reply.Refusal));
        Assert.Contains("larger than 5 MiB", reply.Reason, StringComparison.Ordinal);
        Assert.Equal(0, owner.StagedFiles);
    }

    [Fact]
    public async Task Parts_left_by_a_connection_that_ends_are_released_and_write_nothing()
    {
        var before = File.ReadAllBytes(_harness.VaultPath);
        await using var owner = Owner(ApprovalAnswer.ApprovedOnce);
        var (client, session) = await AttachedAsync();

        await using (client)
        {
            var reply = await client.AddAttachmentPartAsync(Part(session, 64, 0, new byte[32]), CancellationToken.None);
            Assert.Equal((true, 32), (reply!.Accepted, reply.Received));
            Assert.Equal(1, owner.StagedFiles);
        }

        Eventually.Holds(() => owner.StagedFiles == 0, _bound, "the owner still holds the parts of a connection that ended");
        Assert.Equal(0, owner.Channel.EditsAsked);
        Assert.Equal(before, File.ReadAllBytes(_harness.VaultPath));
    }

    /// <summary>An edit whose file arrived short, arrived as other bytes, or never arrived is refused unasked, writes nothing and leaves nothing held.</summary>
    [Theory]
    [InlineData("short")]
    [InlineData("other")]
    [InlineData("none")]
    public async Task An_edit_the_parts_do_not_match_writes_nothing(string sent)
    {
        var before = File.ReadAllBytes(_harness.VaultPath);
        var named = AttachFile.Of(_github, "notes.txt", [1, 2, 3, 4]);
        await using var owner = Owner(ApprovalAnswer.ApprovedOnce);
        var (client, session) = await AttachedAsync();
        await using var connection = client;

        byte[]? parts = sent switch
        {
            "short" => [1, 2, 3],
            "other" => [1, 2, 3, 5],
            _ => null,
        };

        if (parts is not null)
        {
            var total = sent == "short" ? 4 : parts.Length;
            Assert.True((await client.AddAttachmentPartAsync(Part(session, total, 0, parts), CancellationToken.None))!.Accepted);
        }

        var reply = await client.EditAsync(new EditRequest(named with { Content = null }) { Vault = _harness.VaultPath, Session = session }, CancellationToken.None);

        Assert.NotNull(reply);
        Assert.Equal((AuditDecision.Denied, AuditMethod.InvalidRequest), (reply.Decision, reply.Method));
        Assert.Contains(sent == "other" ? "is not the one the terminal named" : "did not arrive whole", reply.Reason, StringComparison.Ordinal);
        Assert.Equal(0, owner.Channel.EditsAsked);
        Assert.Equal(0, owner.StagedFiles);
        Assert.Equal(before, File.ReadAllBytes(_harness.VaultPath));
    }
}
