using System.IO.Pipes;
using System.Security.Cryptography;
using System.Text.Json;
using Keypaste.Core;
using Keypaste.Core.Audit;
using Keypaste.Core.Ipc;
using Keypaste.Core.Requests;
using Keypaste.Mcp.Tools;
using ModelContextProtocol.Protocol;
using Xunit;

namespace Keypaste.Mcp.Tests;

/// <summary>
/// The bridge names its vault and the session it reached on every operation, and a line it records
/// for a reply names the session that answered.
/// </summary>
[Trait("Level", "Integration")]
public sealed class SessionAttachmentTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static Dictionary<string, object?> Credential() => new()
    {
        ["ids"] = new[] { "env/dev/STRIPE_KEY#password" },
        ["reason"] = "deploy the billing service to staging",
    };

    private static CredentialRequest Request() => new()
    {
        Entry = "env/dev/STRIPE_KEY",
        Field = "password",
        Reason = "deploy the billing service to staging",
        Exposure = ["env/**"],
    };

    [Fact]
    public async Task EveryRequestNamesTheVaultAndTheSessionItAttachedTo()
    {
        await using var harness = new McpHarness();
        harness.Approver.Session = "session-one";
        harness.Approver.StartApproving();
        var client = await harness.StartAsync("--expose", "env/**");

        await client.CallToolAsync(ToolText.AskToolName, Credential(), cancellationToken: Token);

        var received = Assert.Single(harness.Approver.Received);
        Assert.Equal(harness.VaultPath, received.Vault);
        Assert.Equal("session-one", received.Session);
        Assert.True(harness.Approver.Attaches >= 1);
    }

    /// <summary>A reply its owner did not record is the bridge's to record, under the session that answered.</summary>
    [Fact]
    public async Task AReplyItsOwnerDidNotRecord_IsRecordedUnderTheSessionThatAnswered()
    {
        await using var harness = new McpHarness();
        harness.Approver.Session = "session-one";
        harness.Approver.Records = false;
        harness.Approver.StartApproving();
        var client = await harness.StartAsync("--expose", "env/**");

        await client.CallToolAsync(ToolText.AskToolName, Credential(), cancellationToken: Token);

        var line = Assert.Single(harness.AuditLines());
        Assert.Equal("failed", Field(line, "method"));
        Assert.Equal("session-one", Field(line, "session"));
    }

    [Fact]
    public async Task AListingCarriesTheSessionThatAnswered()
    {
        await using var approver = new FakeApprover();
        approver.Session = "session-one";
        approver.Names = new NamesReply(true, [new ListedEntry(new EntryName("env/dev", "STRIPE_KEY"), ["password"], [])], string.Empty, true);
        approver.Start();

        var (source, connection) = Source(approver);
        await using var _ = connection;

        var listing = await source.ListAsync(Token);

        Assert.Equal(VaultAvailability.Available, listing.Availability);
        Assert.Equal("session-one", listing.Session);
        Assert.True(listing.Recorded);
    }

    [Fact]
    public async Task AListingItsOwnerDidNotRecord_NamesNothing()
    {
        await using var approver = new FakeApprover();
        approver.Session = "session-one";
        approver.Records = false;
        approver.Names = new NamesReply(true, [new ListedEntry(new EntryName("env/dev", "STRIPE_KEY"), ["password"], [])], string.Empty, true);
        approver.Start();

        var (source, connection) = Source(approver);
        await using var _ = connection;

        var listing = await source.ListAsync(Token);

        Assert.Equal(VaultAvailability.Unrecorded, listing.Availability);
        Assert.Empty(listing.Names);
        Assert.Equal(ToolText.AuditUnavailable, listing.Reason);
        Assert.Equal("session-one", listing.Session);
        Assert.False(listing.Recorded);
    }

    [Fact]
    public async Task AListingAnOwnerWillNotAttach_IsRefusedAsNoSession()
    {
        await using var approver = new FakeApprover();
        approver.AttachRefusal = AttachReply.Refused(AuditMethod.NoSession, "another vault");
        approver.Names = new NamesReply(true, [new ListedEntry(new EntryName("env/dev", "STRIPE_KEY"), ["password"], [])], string.Empty, true);
        approver.Start();

        var (source, connection) = Source(approver);
        await using var _ = connection;

        var listing = await source.ListAsync(Token);

        Assert.Equal(VaultAvailability.NoSession, listing.Availability);
        Assert.Equal(ToolText.NoSession, listing.Reason);
        Assert.Empty(listing.Names);
        Assert.False(listing.Recorded);
    }

    /// <summary>The agent is told which side the person has to restart or update, not only that something failed.</summary>
    [Theory]
    [InlineData(OlderSide.Caller, "restart this tool")]
    [InlineData(OlderSide.App, "update it, or to quit it and open it again")]
    public async Task AnOwnerOfAnotherVersion_TellsTheAgentWhatToAskThePersonFor(OlderSide older, string asks)
    {
        await using var harness = new McpHarness();
        harness.Approver.AttachRefusal = AttachReply.Refused(AuditMethod.Failed, "another version") with { Older = older };
        harness.Approver.StartApproving();
        var client = await harness.StartAsync("--expose", "env/**");

        var asked = await client.CallToolAsync(ToolText.AskToolName, Credential(), cancellationToken: Token);
        var (source, connection) = Source(harness.Approver);
        await using var _ = connection;
        var listing = await source.ListAsync(Token);

        Assert.Contains(asks, TextOf(asked), StringComparison.Ordinal);
        Assert.Equal(VaultAvailability.Failed, listing.Availability);
        Assert.Contains(asks, listing.Reason, StringComparison.Ordinal);
        Assert.Empty(harness.Approver.Received);
    }

    /// <summary>An app from before versions answered each other takes the connection and hangs up.</summary>
    [Fact]
    public async Task AnOwnerThatHangsUpOnAttaching_TellsTheAgentItIsProbablyOlder()
    {
        var name = "keypaste-bridge-tests-" + Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(8));
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(Token);
        var hangingUp = HangUpAsync(name, stop.Token);
        await using var connection = new ApproverConnection(name, "/vaults/any.kdbx");

        var (reply, outcome, refusal) = await connection.ListAsync(new NamesRequest(["env/**"]), Token);
        await stop.CancelAsync();
        await hangingUp;

        Assert.Null(reply);
        Assert.Equal((ApproverOutcome.Failed, OlderSide.App, OlderSides.NoAnswer), (outcome, refusal!.Older, refusal.Reason));

        static async Task HangUpAsync(string name, CancellationToken stop)
        {
            try
            {
                while (true)
                {
                    await using var pipe = new NamedPipeServerStream(name, PipeDirection.InOut, 4, PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                    await pipe.WaitForConnectionAsync(stop);
                    _ = await pipe.ReadAsync(new byte[256], stop);
                }
            }
            catch (OperationCanceledException)
            {
                // The test is over.
            }
        }
    }

    [Fact]
    public async Task AnOwnerThatWillNotAttach_IsRefusedUnaskedAndRecordedAsNoSession()
    {
        await using var harness = new McpHarness();
        harness.Approver.AttachRefusal = AttachReply.Refused(AuditMethod.NoSession, "the keypaste process that answered holds a different vault");
        harness.Approver.StartApproving();
        var client = await harness.StartAsync("--expose", "env/**");

        var result = await client.CallToolAsync(ToolText.AskToolName, Credential(), cancellationToken: Token);

        Assert.True(result.IsError);
        Assert.Equal(ToolText.NoSession, TextOf(result));
        Assert.Empty(harness.Approver.Received);

        var line = Assert.Single(harness.AuditLines());
        Assert.Equal("denied", Field(line, "decision"));
        Assert.Equal("no-session", Field(line, "method"));
        Assert.Null(Field(line, "session"));
    }

    [Fact]
    public async Task AnOwnerThatIsLocked_IsReportedAsLocked()
    {
        await using var harness = new McpHarness();
        harness.Approver.AttachRefusal = AttachReply.Refused(AuditMethod.VaultLocked, "the vault is locked");
        harness.Approver.StartApproving();
        var client = await harness.StartAsync("--expose", "env/**");

        var result = await client.CallToolAsync(ToolText.AskToolName, Credential(), cancellationToken: Token);

        Assert.Equal(ToolText.VaultLocked, TextOf(result));
        Assert.Equal("vault-locked", Field(Assert.Single(harness.AuditLines()), "method"));
    }

    [Fact]
    public async Task ABridgeWithNoVault_AsksNobody()
    {
        await using var approver = new FakeApprover();
        approver.StartApproving();
        await using var connection = new ApproverConnection(approver.PipeName, string.Empty);

        var (reply, outcome) = await connection.RequestAsync(Request(), Token);

        Assert.Null(reply);
        Assert.Equal(ApproverOutcome.NoVault, outcome);
        Assert.Equal(0, approver.Attaches);
        Assert.Empty(approver.Received);
    }

    [Fact]
    public async Task ABridgeGivenNoVault_AsksAboutTheChosenOne()
    {
        await using var approver = new FakeApprover();
        approver.StartApproving();
        var chosen = Path.Combine(Path.GetTempPath(), "chosen.kdbx");
        Assert.True(ServerOptions.TryParse(["--expose", "env/**"], null, null, approver.PipeName, chosen, out var options, out var error), error);
        var vault = Assert.Single(options.Vaults);
        await using var connection = new ApproverConnection(vault.PipeName, vault.Path);

        await connection.RequestAsync(Request(), Token);

        Assert.Equal(chosen, Assert.Single(approver.Received).Vault);
    }

    /// <summary>
    /// A listing whose reply was lost is sent again under the session it was first sent in, so an
    /// owner that locked and unlocked meanwhile refuses it instead of answering it from a later unlock.
    /// Only a listing is: nothing that can ask a person is sent twice.
    /// </summary>
    [Fact]
    public async Task ARetriedListing_KeepsTheSessionItWasFirstSentIn()
    {
        await using var approver = new FakeApprover();
        approver.Session = "session-one";
        approver.DropListingOnce = () => approver.Session = "session-two";
        approver.StartApproving();
        await using var connection = new ApproverConnection(approver.PipeName, Path.Combine(Path.GetTempPath(), "retry.kdbx"));

        await connection.ListAsync(new NamesRequest(["env/**"]), Token);

        Assert.Equal(2, approver.ListingsReceived.Count);
        Assert.All(approver.ListingsReceived, request => Assert.Equal("session-one", request.Session));
        Assert.Equal(2, approver.Attaches);
    }

    private static (ApproverEntryNameSource Source, ApproverConnection Connection) Source(FakeApprover approver)
    {
        var vault = Path.Combine(Path.GetTempPath(), "listing.kdbx");
        Assert.True(ServerOptions.TryParse(["--vault", vault, "--expose", "env/**"], null, null, approver.PipeName, null, out var options, out var error), error);

        var named = Assert.Single(options.Vaults);
        var connection = new ApproverConnection(named.PipeName, named.Path);
        return (new ApproverEntryNameSource(connection, options, named), connection);
    }

    private static string TextOf(CallToolResult result) =>
        string.Concat(result.Content.OfType<TextContentBlock>().Select(block => block.Text));

    private static string? Field(string line, string name)
    {
        using var parsed = JsonDocument.Parse(line);
        return parsed.RootElement.TryGetProperty(name, out var value) ? value.GetString() : null;
    }
}
