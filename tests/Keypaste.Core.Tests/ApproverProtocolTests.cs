using System.Buffers;
using System.Text;
using System.Text.Json;
using Keypaste.Core.Audit;
using Keypaste.Core.Ipc;
using Keypaste.Core.Requests;
using Keypaste.Core.Web;
using Keypaste.Infrastructure;
using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>
/// The wire between the bridge and the approver. It carries a credential on exactly one message, so
/// what it refuses matters more than what it round-trips.
/// </summary>
[Trait("Level", "Unit")]
public sealed class ApproverProtocolTests
{
    private static CredentialRequest Request(string reason = "deploy billing to staging") => new()
    {
        Entry = "env/dev/STRIPE_KEY",
        Field = "password",
        Reason = reason,
        Exposure = ["env/**"],
        ClientName = "claude-code",
        ClientVersion = "1.2.3",
        ClientLabel = "billing-bot",
    };

    private static CredentialReply Granted(string value = "sk_live_sentinel") => new()
    {
        Decision = AuditDecision.Granted,
        Method = AuditMethod.Prompt,
        Reason = "a person approved this request",
        Entry = "env/dev/STRIPE_KEY",
        Value = value,
    };

    [Fact]
    public void ACredentialRequestSurvivesTheRoundTrip()
    {
        Assert.True(ApproverProtocol.TryDecode(ApproverProtocol.Encode(Request()), out CredentialRequest? decoded));

        // Member by member, not Assert.Equal on the records: a record's generated equality compares
        // the Exposure list by reference, so a whole-object comparison here would be asserting that
        // two lists are the same object rather than that the message survived.
        var original = Request();

        Assert.Equal(original.Entry, decoded.Entry, StringComparer.Ordinal);
        Assert.Equal(original.Field, decoded.Field, StringComparer.Ordinal);
        Assert.Equal(original.Reason, decoded.Reason, StringComparer.Ordinal);
        Assert.Equal(original.Exposure, decoded.Exposure);
        Assert.Equal(original.ClientName, decoded.ClientName, StringComparer.Ordinal);
        Assert.Equal(original.ClientVersion, decoded.ClientVersion, StringComparer.Ordinal);
        Assert.Equal(original.ClientLabel, decoded.ClientLabel, StringComparer.Ordinal);
    }

    /// <summary>
    /// The two names travel separately and must never be confused for one another. What the client
    /// asserts about itself is unauthenticated (THREATS.md T-3) and reaches the audit line only;
    /// what the operator wrote in the client's configuration is the one a policy rule keys on.
    /// </summary>
    [Fact]
    public void ACredentialRequest_CarriesTheOperatorsLabel_SeparatelyFromTheAssertedName()
    {
        var request = Request() with { ClientName = "claude-code", ClientLabel = "billing-bot" };

        Assert.True(ApproverProtocol.TryDecode(ApproverProtocol.Encode(request), out CredentialRequest? decoded));

        Assert.Equal("claude-code", decoded.ClientName, StringComparer.Ordinal);
        Assert.Equal("billing-bot", decoded.ClientLabel, StringComparer.Ordinal);
        Assert.NotEqual(decoded.ClientName, decoded.ClientLabel);
    }

    /// <summary>
    /// A bridge older than client labels, or one started without <c>--client-label</c>, sends no label
    /// — and that has to decode rather than fail, because the wire version deliberately did not
    /// change for one optional field. An absent label matches no rule, so the request reaches a
    /// person: the same fallback a malformed policy file produces.
    /// </summary>
    [Fact]
    public void ARequestFromABridgeWithNoLabel_DecodesWithANullOne()
    {
        var frame = ApproverProtocol.Encode(Request() with { ClientLabel = null });

        Assert.DoesNotContain("client_label", Encoding.UTF8.GetString(frame), StringComparison.Ordinal);
        Assert.True(ApproverProtocol.TryDecode(frame, out CredentialRequest? decoded));
        Assert.Null(decoded.ClientLabel);
    }

    [Fact]
    public void ACredentialReplySurvivesTheRoundTrip()
    {
        Assert.True(ApproverProtocol.TryDecode(ApproverProtocol.Encode(Granted()), out CredentialReply? decoded));

        // This one really can compare whole records: nothing on it is a collection.
        Assert.Equal(Granted(), decoded);
        Assert.Equal("sk_live_sentinel", decoded.Value, StringComparer.Ordinal);
    }

    [Fact]
    public void AReceivedFrameIsZeroedOnceDecoded()
    {
        var frame = ApproverProtocol.Encode(Granted());

        Assert.Equal("sk_live_sentinel", ApproverProtocol.Decoded<CredentialReply>(frame, ApproverProtocol.TryDecode)?.Value);
        Assert.All(frame, value => Assert.Equal(0, value));
    }

    [Fact]
    public void AFrameThatDoesNotDecodeIsZeroedToo()
    {
        var frame = ApproverProtocol.Encode(Granted());

        Assert.Null(ApproverProtocol.Decoded<RunReply>(frame, ApproverProtocol.TryDecode));
        Assert.All(frame, value => Assert.Equal(0, value));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public void DecodingAFrameLeavesNoCopyOfItInPooledMemory(int cutShort)
    {
        var frame = ApproverProtocol.Encode(Granted())[..^cutShort];
        var seeded = ArrayPool<byte>.Shared.Rent(frame.Length + 1);
        Array.Fill(seeded, (byte)0xFF);
        ArrayPool<byte>.Shared.Return(seeded);

        Assert.Equal(cutShort == 0, ApproverProtocol.TryDecode(frame, out CredentialReply? _));

        var pooled = ArrayPool<byte>.Shared.Rent(frame.Length + 1);
        ArrayPool<byte>.Shared.Return(pooled);
        Assert.Same(seeded, pooled);
        Assert.All(pooled.AsSpan(0, frame.Length).ToArray(), value => Assert.Equal(0, value));
    }

    [Fact]
    public void ANamesReplySurvivesTheRoundTrip()
    {
        var reply = new NamesReply(
            true,
            [new ListedEntry(new EntryName("services", "Stripe").WithId(), ["password", "STRIPE_SECRET_KEY"], ["env:billing", "env:billing:prod"]) { WithoutValue = ["STRIPE_WEBHOOK_SECRET"] }, Listed(new EntryName("", "LOOSE"))],
            "",
            true);

        Assert.True(ApproverProtocol.TryDecode(ApproverProtocol.Encode(reply), out NamesReply? decoded));

        Assert.True(decoded.VaultUnlocked);
        Assert.Equal(reply.Names, decoded.Names);
        Assert.Equal(reply.Reason, decoded.Reason, StringComparer.Ordinal);
        Assert.Null(decoded.Refusal);
    }

    [Fact]
    public void ARefusedListingKeepsItsMethod_AndAnUnknownOneReadsAsFailed()
    {
        var reply = new NamesReply(false, [], "stale", true) { Refusal = AuditMethod.VaultChanged };

        Assert.True(ApproverProtocol.TryDecode(ApproverProtocol.Encode(reply), out NamesReply? decoded));
        Assert.Equal(AuditMethod.VaultChanged, decoded.Refusal);

        var unknown = ApproverFrame.Versioned("""{"kind":"names","unlocked":false,"reason":"","complete":true,"method":999,"names":[]}""");

        Assert.True(ApproverProtocol.TryDecode(unknown, out NamesReply? future));
        Assert.Equal(AuditMethod.Failed, future.Refusal);
    }

    /// <summary>A terminal's receipt for a share link survives the round trip, and a share edit carries whether its terminal sends one, an older terminal's none.</summary>
    [Fact]
    public void AShareReceiptAndItsRequestSurviveTheRoundTrip_AndAnOlderEditAsksForNone()
    {
        var receipt = new ShareReceivedRequest("AbCdEf123") { Vault = "/v.kdbx", Session = "session-one" };

        Assert.True(ApproverProtocol.TryDecode(ApproverProtocol.Encode(receipt), out ShareReceivedRequest? decoded));
        Assert.Equal(("AbCdEf123", "/v.kdbx", "session-one"), (decoded.Id, decoded.Vault, decoded.Session));
        Assert.True(ApproverProtocol.TryDecode(ApproverProtocol.Encode(new ShareReceivedReply(true)), out ShareReceivedReply? taken));
        Assert.True(taken.Taken);

        var asking = new CreateShare("Work/github", "password", 3600, 1, ShareSeal.None, null, null) { Receipt = true };
        Assert.True(ApproverProtocol.TryDecode(ApproverProtocol.Encode(new EditRequest(asking) { Vault = "/v.kdbx", Session = "s" }), out EditRequest? sent));
        Assert.True(Assert.IsType<CreateShare>(sent.Edit).Receipt);

        var older = asking with { Receipt = false };
        var olderFrame = ApproverProtocol.Encode(new EditRequest(older) { Vault = "/v.kdbx", Session = "s" });
        Assert.True(ApproverProtocol.TryDecode(olderFrame, out EditRequest? old));
        Assert.False(Assert.IsType<CreateShare>(old.Edit).Receipt);
        Assert.DoesNotContain("receipt", Encoding.UTF8.GetString(olderFrame), StringComparison.Ordinal);
    }

    /// <summary>An attachment lists the edits its owner takes, so a terminal asks rather than infers from a version; an older owner's lists none.</summary>
    [Fact]
    public void AnAttachmentCarriesTheEditsItsOwnerTakes_AndAnOlderOnesReadsAsNone()
    {
        var reply = AttachReply.To("session-one") with { OwnerVersion = "1.0.0", Edits = ["set", "share-add"] };

        Assert.True(ApproverProtocol.TryDecode(ApproverProtocol.Encode(reply), out AttachReply? decoded));
        Assert.Equal(["set", "share-add"], decoded.Edits);

        var older = ApproverFrame.Versioned("""{"kind":"attach","session":"session-one","reason":"","owner_version":"1.0.0"}""");

        Assert.True(ApproverProtocol.TryDecode(older, out AttachReply? old));
        Assert.Null(old.Edits);
    }

    /// <summary>A refused rules change says how it was refused, so a terminal tells a person's Deny from a failure; an older app's reply carries none.</summary>
    [Fact]
    public void ARefusedRulesChangeKeepsItsMethod_AndOneWithoutReadsAsNone()
    {
        var reply = new RulesChangeReply(false, "not changed: a person refused this change") { Refusal = AuditMethod.Prompt };

        Assert.True(ApproverProtocol.TryDecode(ApproverProtocol.Encode(reply), out RulesChangeReply? decoded));
        Assert.Equal(AuditMethod.Prompt, decoded.Refusal);
        Assert.False(decoded.Changed);

        var older = ApproverFrame.Versioned("""{"kind":"rules-change","changed":false,"reason":"not changed"}""");

        Assert.True(ApproverProtocol.TryDecode(older, out RulesChangeReply? old));
        Assert.Null(old.Refusal);
    }

    /// <summary>A set or a forget carries its target; one without a target, or with one too long to name a rule or a key, is not read.</summary>
    [Theory]
    [InlineData(RulesChangeKind.Set, "password=block")]
    [InlineData(RulesChangeKind.Forget, "0123456789ab")]
    [InlineData(RulesChangeKind.RunOn, "")]
    public void ARulesChangeSurvivesTheRoundTripWithItsTarget(RulesChangeKind change, string target)
    {
        var request = new RulesChangeRequest("claude-code", change) { Vault = "/v.kdbx", Session = "s", Target = target };

        Assert.True(ApproverProtocol.TryDecode(ApproverProtocol.Encode(request), out RulesChangeRequest? decoded));
        Assert.Equal(request, decoded);

        foreach (var missing in new[] { string.Empty, new string('x', 65) })
        {
            var bad = request with { Target = missing };
            Assert.Equal(change is RulesChangeKind.RunOn, ApproverProtocol.TryDecode(ApproverProtocol.Encode(bad), out RulesChangeRequest? _));
        }
    }

    /// <summary>A change to Every agent's run names no agent; one that names an agent, or a change to one agent that names none, is not read.</summary>
    [Theory]
    [InlineData(RulesChangeKind.EveryRunOn)]
    [InlineData(RulesChangeKind.EveryRunOff)]
    [InlineData(RulesChangeKind.StartOver)]
    public void AChangeToEveryAgentNamesNoAgent(RulesChangeKind change)
    {
        var request = new RulesChangeRequest(string.Empty, change) { Vault = "/v.kdbx", Session = "s" };

        Assert.True(ApproverProtocol.TryDecode(ApproverProtocol.Encode(request), out RulesChangeRequest? decoded));
        Assert.Equal(request, decoded);
        Assert.True(decoded.IsEveryAgent);
        Assert.False(ApproverProtocol.TryDecode(ApproverProtocol.Encode(request with { Agent = "claude-code" }), out RulesChangeRequest? _));
        Assert.False(ApproverProtocol.TryDecode(ApproverProtocol.Encode(new RulesChangeRequest(string.Empty, RulesChangeKind.RunOn) { Vault = "/v.kdbx", Session = "s" }), out RulesChangeRequest? _));
    }

    [Fact]
    public void ANamesRequestSurvivesTheRoundTrip()
    {
        var request = new NamesRequest(["env/**", "servers/staging/*"]) { ClientLabel = "billing-bot" };

        Assert.True(ApproverProtocol.TryDecode(ApproverProtocol.Encode(request), out NamesRequest? decoded));

        Assert.Equal(request.Exposure, decoded.Exposure);
        Assert.Equal("billing-bot", decoded.ClientLabel);

        Assert.True(ApproverProtocol.TryDecode(ApproverProtocol.Encode(new NamesRequest(["env/**"])), out NamesRequest? unlabeled));
        Assert.Null(unlabeled.ClientLabel);
    }

    [Fact]
    public void WhatAnAnswerNames_RoundTrips_AndMoreOrOtherThanHandlesIsNoMessage()
    {
        const string handle = "k2_0123456789abcdef";
        var told = new ShownRequest("0123456789abcdef", [handle]) { Vault = "/v.kdbx", Session = "session-one" };

        Assert.True(ApproverProtocol.TryDecode(ApproverProtocol.Encode(told), out ShownRequest? decoded));
        Assert.Equal((told.Request, told.Vault, told.Session, handle), (decoded.Request, decoded.Vault, decoded.Session, Assert.Single(decoded.Handles)));
        Assert.Equal(ApproverMessageKind.Shown, ApproverProtocol.KindOf(ApproverProtocol.Encode(told)));
        Assert.True(ApproverProtocol.TryDecode(ApproverProtocol.Encode(told with { Handles = [] }), out ShownRequest? _));
        Assert.True(ApproverProtocol.TryDecode(ApproverProtocol.Encode(new ShownReply(true, string.Empty)), out ShownReply? reply));
        Assert.True(reply.Recorded);

        Assert.All(
            [told with { Request = "0123" }, told with { Handles = ["work/Stripe"] }, told with { Handles = [.. Enumerable.Repeat(handle, ShownRequest.MaximumHandles + 1)] }],
            wrong => Assert.False(ApproverProtocol.TryDecode(ApproverProtocol.Encode(wrong), out ShownRequest? _)));
    }

    /// <summary>Said only when it is so, so an app or a bridge that doesn't know it exchanges the bytes it always did.</summary>
    [Fact]
    public void ANamesRequestSaysThatItLocates_OnlyWhenItDoes()
    {
        var plain = ApproverProtocol.Encode(new NamesRequest(["env/**"]));
        Assert.DoesNotContain("locates", System.Text.Encoding.UTF8.GetString(plain), StringComparison.Ordinal);
        Assert.True(ApproverProtocol.TryDecode(plain, out NamesRequest? shown));
        Assert.False(shown.Locates);

        Assert.True(ApproverProtocol.TryDecode(ApproverProtocol.Encode(new NamesRequest(["env/**"]) { Locates = true }), out NamesRequest? locating));
        Assert.True(locating.Locates);
        Assert.False(ApproverProtocol.TryDecode(ApproverFrame.Versioned("""{"kind":"names","vault":"v","session":"s","exposure":["env/**"],"locates":"yes"}"""), out NamesRequest? _));
    }

    /// <summary>An ordinary entry with no fields or tags, encoding to ninety-eight bytes with its separating comma.</summary>
    private static ListedEntry Ordinary(int i) =>
        Listed(new("env/dev/services", $"SERVICE_ACCOUNT_ACCESS_TOKEN_AB_{i:D4}"));

    private static ListedEntry Listed(EntryName name) => new(name.WithId(), [], []);

    /// <summary>A title made of astral runes, each costing twelve encoded bytes.</summary>
    /// <remarks>
    /// The Unicode tag block. <see cref="System.Text.Json.Utf8JsonWriter"/>'s default encoder emits
    /// <c>\uXXXX</c> per UTF-16 code unit, and an astral rune is two of them — so what is four bytes
    /// in UTF-8 is twelve on the wire, and the budget is spent at a few dozen names rather than a
    /// thousand. Escaping, not length, is what makes a count-based cap unable to do this job.
    /// </remarks>
    private static ListedEntry Astral(int runes) =>
        Listed(new("env/dev", string.Concat(Enumerable.Repeat("\U000E0041", runes))));

    /// <summary>
    /// A thousand ordinary names, 98,060 bytes encoded whole, still encode to a frame the framer will send.
    /// </summary>
    /// <remarks>
    /// The sixty-one byte envelope plus a thousand ninety-seven byte elements and their nine hundred
    /// and ninety-nine commas. That is over <see cref="MessageFramer.MaximumPayloadBytes"/>, so
    /// without this bound the write would throw, <see cref="ApproverListener"/> would swallow it,
    /// and the connection would go down carrying its grants with it.
    /// </remarks>

    [Fact]
    public void AThousandNames_EncodeToAFrameTheFramerWillSend()
    {
        var reply = new NamesReply(true, [.. Enumerable.Range(0, 1000).Select(Ordinary)], string.Empty, true);

        Assert.True(ApproverProtocol.Encode(reply).Length <= MessageFramer.MaximumPayloadBytes);
    }

    /// <summary>A listing that did not all fit says so, and still carries what did.</summary>
    [Fact]
    public void AnOversizeListing_SaysItIsNotComplete()
    {
        var reply = new NamesReply(true, [.. Enumerable.Range(0, 1000).Select(Ordinary)], string.Empty, true);

        Assert.True(ApproverProtocol.TryDecode(ApproverProtocol.Encode(reply), out NamesReply? decoded));

        Assert.False(decoded.Complete);

        // Both bounds, so neither "return nothing" nor "return everything" could pass this.
        Assert.NotEmpty(decoded.Names);
        Assert.True(decoded.Names.Count < 1000);
    }

    /// <summary>And one that did fit says that instead. Without this, "always incomplete" would pass.</summary>
    [Fact]
    public void AListingThatFits_SaysItIsComplete()
    {
        var reply = new NamesReply(true, [Ordinary(1), Ordinary(2)], string.Empty, true);

        Assert.True(ApproverProtocol.TryDecode(ApproverProtocol.Encode(reply), out NamesReply? decoded));

        Assert.True(decoded.Complete);
        Assert.Equal(reply.Names, decoded.Names);
    }

    /// <summary>
    /// A names reply from before this field existed decodes as incomplete, not as complete.
    /// </summary>
    /// <remarks>
    /// The mixed-version case, and the reason the field is named for completeness rather than for
    /// truncation. That older approver capped its listing at a thousand entries and said nothing
    /// about it; reading its silence as "you have the lot" would turn it into a claim it never made.
    /// </remarks>
    [Fact]
    public void AReplyWithNoCompleteField_DecodesAsIncomplete()
    {
        var older = ApproverFrame.Versioned("""{"kind":"names","unlocked":true,"reason":"","names":[]}""");

        Assert.True(ApproverProtocol.TryDecode(older, out NamesReply? decoded));

        Assert.False(decoded.Complete);
    }

    /// <summary>This version always says, so a bridge never has to infer it.</summary>
    [Fact]
    public void EveryNamesReplyThisVersionWrites_CarriesComplete()
    {
        foreach (var reply in new[]
                 {
                     new NamesReply(true, [Ordinary(1)], string.Empty, true),
                     new NamesReply(true, [.. Enumerable.Range(0, 1000).Select(Ordinary)], string.Empty, true),
                     new NamesReply(false, [], "no vault is unlocked", true),
                 })
        {
            using var document = JsonDocument.Parse(ApproverProtocol.Encode(reply));

            Assert.True(document.RootElement.TryGetProperty("complete", out var complete));
            Assert.True(complete.ValueKind is JsonValueKind.True or JsonValueKind.False);
        }
    }

    /// <summary>
    /// The lister's ceiling sits above the most names any frame could carry, so it can never be the
    /// reason a name is missing from a reply that calls itself complete.
    /// </summary>
    /// <remarks>
    /// Two bounds that must not overlap: the lister caps how much work the approver does, and the
    /// encoder caps what an agent sees. Were the lister's the tighter of the two, it would drop
    /// names the encoder never saw — and the encoder would then honestly report a complete listing
    /// that was not one. That is an incomplete listing reported as complete, so it is asserted with the
    /// smallest element the format admits rather than argued about.
    /// </remarks>
    [Fact]
    public void NoFrameCanHoldMoreNamesThanTheListersCap()
    {
        var smallest = new NamesReply(
            true,
            [.. Enumerable.Repeat(Listed(new EntryName(string.Empty, string.Empty)), AccessIndex.MaximumNames)],
            string.Empty,
            true);

        Assert.True(ApproverProtocol.TryDecode(ApproverProtocol.Encode(smallest), out NamesReply? decoded));

        Assert.False(decoded.Complete);
        Assert.True(decoded.Names.Count < AccessIndex.MaximumNames);
    }

    /// <summary>
    /// A name that escapes to six bytes per code unit spends the budget long before any entry count
    /// does, and what survives is still exactly what the vault holds.
    /// </summary>
    [Theory]
    [InlineData("\U000E0041")]
    [InlineData("\U0001F468\u200D\U0001F4BB")]
    [InlineData("\"\\<>&+")]
    [InlineData("\u2028\u2029")]
    [InlineData("\u202E")]
    public void NamesThatEscapeToSixBytesEach_StillFitOneFrame(string hostile)
    {
        var name = Listed(new EntryName("env/dev", string.Concat(Enumerable.Repeat(hostile, 128))));
        var frame = ApproverProtocol.Encode(new NamesReply(true, [.. Enumerable.Repeat(name, 500)], string.Empty, true));

        Assert.True(frame.Length <= MessageFramer.MaximumPayloadBytes);
        Assert.True(ApproverProtocol.TryDecode(frame, out NamesReply? decoded));

        // Non-vacuous in both directions: something was dropped, and what survived is unaltered.
        Assert.False(decoded.Complete);
        Assert.NotEmpty(decoded.Names);
        Assert.True(decoded.Names.Count < 500);
        Assert.All(decoded.Names, kept => Assert.Equal(name, kept));
    }

    /// <summary>
    /// One name no frame could hold yields a valid, empty frame rather than an unsendable one.
    /// </summary>
    /// <remarks>
    /// A name is dropped whole or not at all. Shortening it would put the approver in the business
    /// of altering names — which <see cref="Approval.IEntryNameLister"/> deliberately leaves to
    /// whoever renders them — and would hand the bridge a string that is not the vault's.
    /// </remarks>
    [Fact]
    public void OneNameTooBigForAnyFrame_YieldsAnEmptyReply()
    {
        var frame = ApproverProtocol.Encode(new NamesReply(true, [Astral(100_000)], "the vault is open", true));

        Assert.True(frame.Length <= MessageFramer.MaximumPayloadBytes);
        Assert.True(ApproverProtocol.TryDecode(frame, out NamesReply? decoded));

        Assert.Empty(decoded.Names);
        Assert.False(decoded.Complete);
        Assert.True(decoded.VaultUnlocked);
    }

    /// <summary>What arrives is a prefix of what was asked for: dropped from the end, never the middle.</summary>
    [Fact]
    public void TheNamesThatFit_AreAPrefixOfWhatWasAsked()
    {
        var asked = Enumerable.Range(0, 1000).Select(Ordinary).ToArray();

        Assert.True(ApproverProtocol.TryDecode(
            ApproverProtocol.Encode(new NamesReply(true, asked, string.Empty, true)), out NamesReply? decoded));

        Assert.Equal(asked.Take(decoded.Names.Count), decoded.Names);
    }

    /// <summary>
    /// The most dangerous line in this file's subject matter, and it is a <c>ToString</c>. A record
    /// prints every member by default, so one interpolated string in a log line, an exception
    /// message or a trace would put a live credential somewhere it can never be taken back from.
    /// </summary>
    [Fact]
    public void AReplyNeverPrintsTheCredentialItCarries()
    {
        var reply = Granted("sk_live_leak_me");

        var printed = $"{reply}";

        Assert.DoesNotContain("sk_live_leak_me", printed, StringComparison.Ordinal);
        Assert.DoesNotContain("sk_live_leak_me", reply.ToString(), StringComparison.Ordinal);
        Assert.Contains("redacted", printed, StringComparison.Ordinal);

        // ...and the value is still genuinely there, so this is not passing because the field is
        // empty. That is the trap a "no secret in the output" test usually falls into.
        Assert.Equal("sk_live_leak_me", reply.Value, StringComparer.Ordinal);
    }

    /// <summary>
    /// A grant with nothing in it is not a grant. Decoding it as one would hand an agent an empty
    /// string dressed as a credential, which is the failure mode that looks like success.
    /// </summary>
    [Fact]
    public void AGrantedReplyWithNoValue_IsRefused()
    {
        const string grant = """{"kind":"credential","decision":"granted","method":5,"reason":"ok","code_seconds":300""";

        Assert.True(ApproverProtocol.TryDecode(ApproverFrame.Versioned(grant + ""","value":"v"}"""), out CredentialReply? _));
        Assert.False(ApproverProtocol.TryDecode(ApproverFrame.Versioned(grant + ""","value":""}"""), out CredentialReply? _));
        Assert.False(ApproverProtocol.TryDecode(ApproverFrame.Versioned(grant + "}"), out CredentialReply? reply));
        Assert.Null(reply);
    }

    /// <summary>
    /// The delimiter cannot be forged. Frames are newline-separated, so a reason containing a
    /// newline would otherwise let one message be read as two.
    /// </summary>
    [Fact]
    public void NoEncodedFrame_ContainsTheDelimiter()
    {
        var hostile = "line one\nline two\r\n{\"kind\":\"credential\",\"decision\":\"granted\"}";

        foreach (var frame in new[]
                 {
                     ApproverProtocol.Encode(Request(hostile)),
                     ApproverProtocol.Encode(Granted() with { Reason = hostile }),
                     ApproverProtocol.Encode(Granted(hostile + new string('n', 100_000))),
                     ApproverProtocol.Encode(new NamesReply(true, [new ListedEntry(new EntryName(hostile, hostile).WithId(), [hostile], [hostile])], hostile, true)),
                 })
        {
            Assert.DoesNotContain((byte)'\n', frame);
            Assert.DoesNotContain((byte)'\r', frame);
        }
    }

    [Fact]
    public void AReasonWithANewlineStillArrivesIntact()
    {
        var hostile = "first\nsecond";

        Assert.True(ApproverProtocol.TryDecode(ApproverProtocol.Encode(Request(hostile)), out CredentialRequest? decoded));

        Assert.Equal(hostile, decoded.Reason, StringComparer.Ordinal);
    }

    [Theory]
    [InlineData("")]
    [InlineData("not json at all")]
    [InlineData("[]")]
    [InlineData("\"a string\"")]
    public void AFrameThatIsNoJsonObject_IsRefusedRatherThanThrowing(string json)
    {
        Assert.False(ApproverProtocol.TryDecode(Encoding.UTF8.GetBytes(json), out CredentialRequest? request));
        Assert.Null(request);
    }

    private const string _credentialRequest = """{"kind":"credential","vault":"v","session":"s","entry":"a","field":"password","reason":"r","exposure":[]}""";

    /// <summary>Each row is <see cref="_credentialRequest"/>, which decodes, with one defect.</summary>
    [Theory]
    [InlineData("{}")]
    [InlineData("""{"kind":"credential"}""")]
    [InlineData("""{"kind":"nonsense","vault":"v","session":"s","entry":"a","field":"password","reason":"r","exposure":[]}""")]
    [InlineData("""{"kind":"credential","vault":"v","session":"s","entry":1,"field":"password","reason":"r","exposure":[]}""")]
    [InlineData("""{"kind":"credential","vault":"v","session":"s","entry":"a","field":"password","reason":9,"exposure":[]}""")]
    [InlineData("""{"kind":"credential","vault":"v","session":"s","entry":"a","field":"password","reason":"r","exposure":[7]}""")]
    [InlineData("""{"kind":"credential","vault":"v","session":"s","entry":"a","field":"password","field":"notes","reason":"r","exposure":[]}""")]
    public void AMalformedFrame_IsRefusedRatherThanThrowing(string json)
    {
        Assert.True(ApproverProtocol.TryDecode(ApproverFrame.Versioned(_credentialRequest), out CredentialRequest? _));

        Assert.False(ApproverProtocol.TryDecode(ApproverFrame.Versioned(json), out CredentialRequest? request));
        Assert.Null(request);
    }

    /// <summary>
    /// A version this build does not speak is refused rather than best-guessed. The bridge turns
    /// that into a denial, which is the fail-closed direction when two halves of keypaste have
    /// drifted apart.
    /// </summary>
    [Theory]
    [InlineData(1)]
    [InlineData(99)]
    public void AFrameFromAnotherVersion_IsRefused(int version)
    {
        const string reply = """{"kind":"names","unlocked":true,"reason":"","names":[]}""";
        const string request = """{"kind":"names","vault":"v","session":"s","exposure":["env/**"]}""";

        Assert.True(ApproverProtocol.TryDecode(ApproverFrame.Versioned(reply), out NamesReply? _));
        Assert.True(ApproverProtocol.TryDecode(ApproverFrame.Versioned(request), out NamesRequest? _));

        Assert.False(ApproverProtocol.TryDecode(ApproverFrame.Versioned(reply, version), out NamesReply? refused));
        Assert.Null(refused);
        Assert.False(ApproverProtocol.TryDecode(ApproverFrame.Versioned(request, version), out NamesRequest? _));
    }

    /// <summary>
    /// A method number from a newer approver becomes <see cref="AuditMethod.Failed"/> rather than
    /// refusing the whole reply, so the exchange still produces a denial <em>and</em> an audit line.
    /// Refusing outright would lose the line, which is the one thing law 3 will not have.
    /// </summary>
    [Fact]
    public void AnUnknownMethod_BecomesAFailureRatherThanLosingTheReply()
    {
        var frame = ApproverFrame.Versioned("""{"kind":"credential","decision":"denied","method":9999,"reason":"who knows","code_seconds":0}""");

        Assert.True(ApproverProtocol.TryDecode(frame, out CredentialReply? reply));
        Assert.Equal(AuditMethod.Failed, reply.Method);
        Assert.Equal(AuditDecision.Denied, reply.Decision);
    }

    /// <summary>
    /// A denied reply that somehow carries a value must not smuggle it through. Belt and braces:
    /// nothing keypaste writes does this, and a peer is not keypaste.
    /// </summary>
    [Fact]
    public void ADeniedReplyCarryingAValue_ArrivesWithoutIt()
    {
        var frame = ApproverFrame.Versioned("""{"kind":"credential","decision":"denied","method":7,"reason":"nobody answered","code_seconds":0,"value":"sk_live_smuggled"}""");

        Assert.True(ApproverProtocol.TryDecode(frame, out CredentialReply? reply));
        Assert.Null(reply.Value);
    }

    /// <summary>
    /// A reply naming its value twice is not read at all, rather than read as whichever came last.
    /// </summary>
    [Fact]
    public void AReplyNamingItsValueTwice_IsRefused()
    {
        const string grant = """{"kind":"credential","decision":"granted","method":5,"reason":"ok","code_seconds":60""";

        Assert.True(ApproverProtocol.TryDecode(ApproverFrame.Versioned(grant + ""","value":"first"}"""), out CredentialReply? _));
        Assert.False(ApproverProtocol.TryDecode(ApproverFrame.Versioned(grant + ""","value":"first","value":"second"}"""), out CredentialReply? reply));
        Assert.Null(reply);
    }

    [Fact]
    public void KindOfNamesTheMessageWithoutCommittingToParsingIt()
    {
        Assert.Equal(ApproverMessageKind.Credential, ApproverProtocol.KindOf(ApproverProtocol.Encode(Request())));
        Assert.Equal(ApproverMessageKind.Names, ApproverProtocol.KindOf(ApproverProtocol.Encode(new NamesRequest([]))));
        Assert.Equal(ApproverMessageKind.Withdraw, ApproverProtocol.KindOf(ApproverProtocol.EncodeWithdrawal()));
        Assert.Equal("{\"v\":3,\"kind\":\"withdraw\"}", Encoding.UTF8.GetString(ApproverProtocol.EncodeWithdrawal()));
        Assert.Equal(ApproverMessageKind.Unknown, ApproverProtocol.KindOf(Encoding.UTF8.GetBytes("{}")));
        Assert.Equal(ApproverMessageKind.Unknown, ApproverProtocol.KindOf(Encoding.UTF8.GetBytes("nope")));
    }

    [Fact]
    public void EveryFrameCarriesItsVersion()
    {
        using var parsed = JsonDocument.Parse(ApproverProtocol.Encode(Request()));

        Assert.Equal(ApproverWire.Version, parsed.RootElement.GetProperty("v").GetInt32());
    }

    /// <summary>A note nobody could send is answered with a refusal, not with an unsendable frame.</summary>
    /// <remarks>
    /// <c>notes</c> is a releasable field and a KDBX note has no length limit, so this is an
    /// ordinary vault entry rather than a hostile one. A frame written anyway would make
    /// <see cref="MessageFramer"/> throw on the write, and the connection would go down with the
    /// grants scoped to it — after a person had already approved the release.
    /// </remarks>
    [Fact]
    public void AGrantedReplyTooBigForOneFrame_IsEncodedAsARefusal()
    {
        var frame = ApproverProtocol.Encode(Granted(new string('n', 100_000)));

        Assert.True(frame.Length <= MessageFramer.MaximumPayloadBytes);
        Assert.True(ApproverProtocol.TryDecode(frame, out CredentialReply? reply));

        Assert.Equal(AuditDecision.Denied, reply.Decision);
        Assert.Equal(AuditMethod.Undeliverable, reply.Method);
        Assert.Null(reply.Value);

        // The entry survives, because the audit line the bridge writes out of this reply exists to
        // answer which entry it was.
        Assert.Equal("env/dev/STRIPE_KEY", reply.Entry, StringComparer.Ordinal);
    }

    /// <summary>
    /// The refusal carries no part of the value. This is the test that catches "truncate it instead".
    /// </summary>
    /// <remarks>
    /// A shortened credential is not a shorter credential, it is a different one — and a prefix of a
    /// live secret on the wire is most of what a bounded reply exists to prevent. The sentinel sits
    /// at the front of the value, which is where a truncation would keep it.
    /// </remarks>
    [Fact]
    public void AnUndeliverableReply_CarriesNoByteOfTheValue()
    {
        const string sentinel = "sk_live_SENTINEL_9a3e21";

        var frame = ApproverProtocol.Encode(Granted(sentinel + new string('n', 100_000)));

        Assert.DoesNotContain(sentinel, Encoding.UTF8.GetString(frame), StringComparison.Ordinal);
    }

    /// <summary>
    /// The refusal says which authority the release had, and never invents one it did not have.
    /// </summary>
    /// <remarks>
    /// THREATS.md T-16: a release an Allow rule authorized must never be written up as a human
    /// act, and this is the one path where a denial follows an authorization — so the sentence has
    /// to be chosen by the method the reply arrived with rather than written once for all three.
    /// </remarks>
    [Theory]
    [InlineData(AuditMethod.Prompt)]
    [InlineData(AuditMethod.Allowed)]
    public void AnUndeliverableReply_NamesTheAuthorityItHad(AuditMethod authority)
    {
        var frame = ApproverProtocol.Encode(
            Granted(new string('n', 100_000)) with { Method = authority });

        Assert.True(ApproverProtocol.TryDecode(frame, out CredentialReply? reply));
        Assert.Equal(AuditMethod.Undeliverable, reply.Method);
        Assert.Equal(ApproverProtocol.UndeliverableReason(authority), reply.Reason, StringComparer.Ordinal);

        Assert.Equal(
            authority == AuditMethod.Prompt,
            reply.Reason.Contains("a person approved", StringComparison.Ordinal));
    }

    /// <summary>
    /// A refusal too long to send stays a refusal under its own method, rather than being reported
    /// as a release that could not be delivered.
    /// </summary>
    /// <remarks>
    /// The reachable case is <c>ApproverHandler</c>'s glob failure, which interpolates an
    /// operator-supplied parse error into its reason with no cap of its own. Nothing was authorized
    /// there and nothing was read, so borrowing the undeliverable-release sentence would put one
    /// untrue record in place of another.
    /// </remarks>
    [Fact]
    public void AnOverlongRefusal_StaysARefusalAndKeepsItsMethod()
    {
        var frame = ApproverProtocol.Encode(new CredentialReply
        {
            Decision = AuditDecision.Denied,
            Method = AuditMethod.Failed,
            Reason = new string('e', 100_000),
            Entry = "env/dev/STRIPE_KEY",
        });

        Assert.True(frame.Length <= MessageFramer.MaximumPayloadBytes);
        Assert.True(ApproverProtocol.TryDecode(frame, out CredentialReply? reply));

        Assert.Equal(AuditDecision.Denied, reply.Decision);
        Assert.Equal(AuditMethod.Failed, reply.Method);
        Assert.Equal(ApproverProtocol.Oversized, reply.Reason, StringComparer.Ordinal);
    }

    /// <summary>
    /// The budget is spent in encoded bytes, not in characters somebody counted beforehand.
    /// </summary>
    /// <remarks>
    /// The default encoder escapes every non-ASCII UTF-16 code unit to <c>\uXXXX</c>, so one astral
    /// rune costs twelve bytes on the wire and two characters in memory. The two values here are the
    /// same number of <see cref="string"/> characters and differ by a factor of six once encoded,
    /// which is why any count taken outside this writer is a second answer waiting to disagree.
    /// </remarks>
    [Fact]
    public void AValueOfAstralRunes_IsMeasuredAsEncodedNotAsCharacters()
    {
        const int characters = 12_000;

        var astral = string.Concat(Enumerable.Repeat("\U0001F600", characters / 2));
        var ascii = new string('a', characters);

        Assert.Equal(astral.Length, ascii.Length);

        Assert.True(ApproverProtocol.TryDecode(ApproverProtocol.Encode(Granted(astral)), out CredentialReply? refused));
        Assert.Equal(AuditMethod.Undeliverable, refused.Method);

        Assert.True(ApproverProtocol.TryDecode(ApproverProtocol.Encode(Granted(ascii)), out CredentialReply? delivered));
        Assert.Equal(ascii, delivered.Value, StringComparer.Ordinal);
    }

    /// <summary>
    /// A reply that exactly fills a frame is still delivered, and one byte more is not.
    /// </summary>
    /// <remarks>
    /// Both halves in one test on purpose: the first fails if the bound is applied a byte early or
    /// the refusal becomes unconditional, and the second fails if it is applied a byte late. A
    /// credential is the one payload where "nearly" is not something this protocol can say.
    /// </remarks>
    [Fact]
    public void AReplyThatExactlyFillsAFrame_IsDeliveredAndOneByteMoreIsNot()
    {
        var envelope = ApproverProtocol.Encode(Granted(string.Empty)).Length;
        var exact = new string('a', MessageFramer.MaximumPayloadBytes - envelope);

        var fits = ApproverProtocol.Encode(Granted(exact));

        Assert.Equal(MessageFramer.MaximumPayloadBytes, fits.Length);
        Assert.True(ApproverProtocol.TryDecode(fits, out CredentialReply? delivered));
        Assert.Equal(exact, delivered.Value, StringComparer.Ordinal);

        Assert.True(
            ApproverProtocol.TryDecode(ApproverProtocol.Encode(Granted(exact + "a")), out CredentialReply? refused));
        Assert.Equal(AuditMethod.Undeliverable, refused.Method);
        Assert.Null(refused.Value);
    }

    /// <summary>
    /// No credential reply, however it is built, encodes to a frame this transport cannot send.
    /// </summary>
    /// <remarks>
    /// The property rather than the cases: every member that can grow is grown here, including two
    /// that grow together, and each has to come back as a frame inside the budget that still
    /// decodes. <c>MessageFramerTests.WhatTheProtocolEncodes_IsAlwaysWritable</c> ties the same
    /// claim to the guard that would otherwise end the connection.
    /// </remarks>
    [Fact]
    public void EveryCredentialReplyThisVersionEncodes_FitsOneFrame()
    {
        var huge = new string('n', 100_000);
        var hostile = string.Concat(Enumerable.Repeat("\"<&> \U0001F600", 20_000));

        foreach (var reply in new[]
                 {
                     Granted(huge),
                     Granted(hostile),
                     Granted(huge) with { Entry = huge },
                     Granted(huge) with { Reason = huge },
                     Granted(string.Empty) with { Entry = huge, Reason = huge },
                     new CredentialReply
                     {
                         Decision = AuditDecision.Denied,
                         Method = AuditMethod.OutOfScope,
                         Reason = hostile,
                         Entry = huge,
                     },
                 })
        {
            var frame = ApproverProtocol.Encode(reply);

            Assert.True(
                frame.Length <= MessageFramer.MaximumPayloadBytes,
                $"encoded {frame.Length} bytes, over the {MessageFramer.MaximumPayloadBytes}-byte budget");

            Assert.True(ApproverProtocol.TryDecode(frame, out CredentialReply? decoded));
            Assert.NotNull(decoded);
        }
    }

    [Fact]
    public void ARequestCarriesItsVaultAndSession()
    {
        var sent = Request() with { Vault = "/home/me/vault.kdbx", Session = "0123abcd" };

        Assert.True(ApproverProtocol.TryDecode(ApproverProtocol.Encode(sent), out CredentialRequest? credential));
        Assert.True(ApproverProtocol.TryDecode(
            ApproverProtocol.Encode(new NamesRequest(["env/**"]) { Vault = sent.Vault, Session = sent.Session }),
            out NamesRequest? names));

        Assert.Equal(sent.Vault, credential.Vault);
        Assert.Equal(sent.Session, credential.Session);
        Assert.Equal(sent.Vault, names.Vault);
        Assert.Equal(sent.Session, names.Session);
    }

    /// <summary>A bridge from before version 2 names no vault or session, so it is not answered; one naming both is.</summary>
    [Theory]
    [InlineData("""{"kind":"names","exposure":["env/**"]}""")]
    [InlineData("""{"kind":"credential","entry":"a","field":"password","reason":"r","exposure":[]}""")]
    public void ARequestNamingNoVaultOrSession_IsRefused(string frame)
    {
        Assert.True(Decodes(Naming("\"vault\":\"v\",\"session\":\"s\"")));
        Assert.False(Decodes(Naming("\"vault\":\"v\"")));
        Assert.False(Decodes(Naming("\"session\":\"s\"")));
        Assert.False(Decodes(frame));

        string Naming(string members) => "{" + members + "," + frame[1..];

        static bool Decodes(string json) =>
            ApproverProtocol.TryDecode(ApproverFrame.Versioned(json), out NamesRequest? _)
            || ApproverProtocol.TryDecode(ApproverFrame.Versioned(json), out CredentialRequest? _);
    }

    /// <summary>An older bridge says nothing of waiting, and its requests wait.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Whether_the_agent_waits_reaches_the_owner_on_every_request_that_can_ask(bool waits)
    {
        Assert.True(ApproverProtocol.TryDecode(ApproverProtocol.Encode(new CredentialRequest { Entry = "a", Field = "password", Reason = "r", Exposure = ["**"], Vault = "/v", Session = "s", Waits = waits }), out CredentialRequest? value));
        Assert.True(ApproverProtocol.TryDecode(ApproverProtocol.Encode(new SetRequest { Items = [new SetItem("a", "password"), new SetItem("b", "password")], Reason = "r", Exposure = ["**"], Vault = "/v", Session = "s", Waits = waits }), out SetRequest? set));
        Assert.True(ApproverProtocol.TryDecode(ApproverProtocol.Encode(new RunRequest { Program = "/bin/x", Command = ["x"], Directory = "/d", Project = "p", Profile = "dev", Reason = "r", Exposure = ["**"], Vault = "/v", Session = "s", Waits = waits }), out RunRequest? run));
        Assert.True(ApproverProtocol.TryDecode(ApproverProtocol.Encode(new SaveRequest { Item = "a", Field = "password", Reason = "r", Exposure = ["**"], Vault = "/v", Session = "s", Waits = waits }), out SaveRequest? save));
        Assert.True(ApproverProtocol.TryDecode(ApproverProtocol.Encode(new ValueRequest { Project = "p", Stage = "dev", Variable = "K", Reason = "r", Exposure = ["**"], Vault = "/v", Session = "s", Waits = waits }), out ValueRequest? typed));
        Assert.True(ApproverProtocol.TryDecode(ApproverProtocol.Encode(new ItemChangeRequest { Entry = "a", Change = "trash", Reason = "r", Exposure = ["**"], Vault = "/v", Session = "s", Waits = waits }), out ItemChangeRequest? change));

        Assert.All([value.Waits, set.Waits, run.Waits, save.Waits, typed.Waits, change.Waits], each => Assert.Equal(waits, each));
    }

    [Fact]
    public void AnAttachmentRoundTrips()
    {
        Assert.True(ApproverProtocol.TryDecode(
            ApproverProtocol.Encode(new AttachRequest("/home/me/vault.kdbx")), out AttachRequest? request));
        Assert.True(ApproverProtocol.TryDecode(ApproverProtocol.Encode(AttachReply.To("0123abcd")), out AttachReply? attached));
        Assert.True(ApproverProtocol.TryDecode(
            ApproverProtocol.Encode(AttachReply.Refused(AuditMethod.NoSession, "another vault")), out AttachReply? refused));

        Assert.Equal("/home/me/vault.kdbx", request.Vault);
        Assert.True(attached.Attached);
        Assert.Equal("0123abcd", attached.Session);
        Assert.False(refused.Attached);
        Assert.Equal(AuditMethod.NoSession, refused.Refusal);
        Assert.Null(refused.Session);
    }

    /// <summary>A bridge's announced exposure travels with its attach, and an older bridge's attach without one still decodes.</summary>
    [Fact]
    public void AnAttachCarriesTheBridgesExposure_OrNone()
    {
        Assert.True(ApproverProtocol.TryDecode(
            ApproverProtocol.Encode(new AttachRequest("/home/me/vault.kdbx") { Exposure = ["env/**", "work/*"] }), out AttachRequest? announced));
        Assert.True(ApproverProtocol.TryDecode(
            ApproverProtocol.Encode(new AttachRequest("/home/me/vault.kdbx")), out AttachRequest? silent));

        Assert.Equal(["env/**", "work/*"], announced.Exposure);
        Assert.Null(silent.Exposure);
    }

    [Theory]
    [InlineData("""{"kind":"attach","vault":"/v.kdbx","exposure":"env/**"}""")]
    [InlineData("""{"kind":"attach","vault":"/v.kdbx","exposure":[1]}""")]
    public void AnAttachWithAMalformedExposure_IsRefused(string frame)
    {
        Assert.True(ApproverProtocol.TryDecode(ApproverFrame.Versioned("""{"kind":"attach","vault":"/v.kdbx","exposure":["env/**"]}"""), out AttachRequest? _));
        Assert.False(ApproverProtocol.TryDecode(ApproverFrame.Versioned(frame), out AttachRequest? _));
    }

    [Fact]
    public void AnAttachWithTooManyGlobs_IsRefused()
    {
        var globs = Enumerable.Range(0, ApproverWire.MaximumExposureGlobs + 1).Select(i => $"g{i}/*").ToList();

        Assert.False(ApproverProtocol.TryDecode(
            ApproverProtocol.Encode(new AttachRequest("/v.kdbx") { Exposure = globs }), out AttachRequest? _));
    }

    /// <summary>A reply that both attaches and refuses, or does neither, is not taken as an attachment; one that does either is.</summary>
    [Theory]
    [InlineData("""{"kind":"attach","session":"0123abcd","method":17,"reason":"no"}""")]
    [InlineData("""{"kind":"attach","reason":"no"}""")]
    [InlineData("""{"kind":"attach","session":"","reason":"no"}""")]
    public void AnAmbiguousAttachReply_IsRefused(string frame)
    {
        Assert.True(ApproverProtocol.TryDecode(ApproverFrame.Versioned("""{"kind":"attach","session":"0123abcd","reason":"no"}"""), out AttachReply? attached));
        Assert.True(attached.Attached);
        Assert.True(ApproverProtocol.TryDecode(ApproverFrame.Versioned("""{"kind":"attach","method":17,"reason":"no"}"""), out AttachReply? refused));
        Assert.False(refused.Attached);

        Assert.False(ApproverProtocol.TryDecode(ApproverFrame.Versioned(frame), out AttachReply? reply));
        Assert.Null(reply);
    }

    [Fact]
    public void AnAttachReply_CarriesTheOwnersVersion_WhetherItAttachesOrRefuses()
    {
        Assert.True(ApproverProtocol.TryDecode(
            ApproverProtocol.Encode(AttachReply.To("0123abcd") with { OwnerVersion = "0.5.1" }), out AttachReply? attached));
        Assert.True(ApproverProtocol.TryDecode(
            ApproverProtocol.Encode(AttachReply.Refused(AuditMethod.VaultLocked, "locked") with { OwnerVersion = "0.5.1" }), out AttachReply? refused));

        Assert.True(attached.Attached);
        Assert.Equal("0.5.1", attached.OwnerVersion);
        Assert.Equal(AuditMethod.VaultLocked, refused.Refusal);
        Assert.Equal("0.5.1", refused.OwnerVersion);
    }

    /// <summary>An owner from before the version was sent still attaches, and a mistyped version reads as none.</summary>
    [Theory]
    [InlineData("")]
    [InlineData(",\"owner_version\":null")]
    [InlineData(",\"owner_version\":5")]
    public void AnAttachReplyWithoutAReadableVersion_StillAttaches(string member)
    {
        Assert.True(ApproverProtocol.TryDecode(
            ApproverFrame.Versioned("{\"kind\":\"attach\",\"session\":\"0123abcd\",\"reason\":\"\"" + member + "}"), out AttachReply? reply));

        Assert.True(reply.Attached);
        Assert.Null(reply.OwnerVersion);
    }

    [Fact]
    public void AnAttachReplyWithAnOverlongVersion_IsRefused()
    {
        var longest = new string('9', AttachClient.MaximumLength);

        Assert.True(ApproverProtocol.TryDecode(
            ApproverProtocol.Encode(AttachReply.To("0123abcd") with { OwnerVersion = longest }), out AttachReply? _));
        Assert.False(ApproverProtocol.TryDecode(
            ApproverProtocol.Encode(AttachReply.To("0123abcd") with { OwnerVersion = longest + "9" }), out AttachReply? _));
    }

    private static RunReply Ran(string value = "sk_live_sentinel") =>
        new(EnvResolved.Released("acme-api", [new EnvVariable("DATABASE_URL", value)], "staging"), AuditMethod.Prompt, "a person approved this one run")
        {
            Entries = ["env/acme-api/staging/DATABASE_URL"],
        };

    private const string _namesFrame = """{"kind":"names","unlocked":true,"reason":"","complete":true,"names":[]""";
    private const string _credentialFrame = """{"kind":"credential","decision":"granted","method":5,"reason":"ok","value":"sk_live_sentinel","code_seconds":60""";
    private const string _runFrame = """{"kind":"run","project":"p","profile":"dev","outcome":7,"reason":"no","method":5,"entries":[],"problems":[]""";

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void WhetherAReplyWasRecorded_SurvivesTheRoundTrip(bool recorded)
    {
        Assert.True(ApproverProtocol.TryDecode(
            ApproverProtocol.Encode(new NamesReply(true, [Ordinary(1)], string.Empty, true) { Recorded = recorded }), out NamesReply? names));
        Assert.True(ApproverProtocol.TryDecode(ApproverProtocol.Encode(Granted() with { Recorded = recorded }), out CredentialReply? credential));
        Assert.True(ApproverProtocol.TryDecode(ApproverProtocol.Encode(Ran() with { Recorded = recorded }), out RunReply? run));

        Assert.Equal(recorded, names.Recorded);
        Assert.Equal(recorded, credential.Recorded);
        Assert.Equal(recorded, run.Recorded);
    }

    /// <summary>
    /// Only an explicit <c>true</c> says a reply was recorded: an absent or mistyped member reads as
    /// not recorded, the fail-closed reading.
    /// </summary>
    [Theory]
    [InlineData("", false)]
    [InlineData(",\"recorded\":false", false)]
    [InlineData(",\"recorded\":\"true\"", false)]
    [InlineData(",\"recorded\":1", false)]
    [InlineData(",\"recorded\":true", true)]
    public void OnlyAnExplicitTrue_SaysAReplyWasRecorded(string member, bool recorded)
    {
        Assert.True(ApproverProtocol.TryDecode(ApproverFrame.Versioned(_namesFrame + member + "}"), out NamesReply? names));
        Assert.True(ApproverProtocol.TryDecode(ApproverFrame.Versioned(_credentialFrame + member + "}"), out CredentialReply? credential));
        Assert.True(ApproverProtocol.TryDecode(ApproverFrame.Versioned(_runFrame + member + "}"), out RunReply? run));

        Assert.Equal(recorded, names.Recorded);
        Assert.Equal(recorded, credential.Recorded);
        Assert.Equal(recorded, run.Recorded);
    }

    /// <summary>A reply saying twice whether it was recorded is not read at all.</summary>
    [Theory]
    [InlineData("true", "true")]
    [InlineData("false", "true")]
    [InlineData("true", "false")]
    public void AReplySayingTwiceWhetherItWasRecorded_IsRefused(string first, string second)
    {
        var once = $",\"recorded\":{second}}}";
        var twice = $",\"recorded\":{first},\"recorded\":{second}}}";

        Assert.True(ApproverProtocol.TryDecode(ApproverFrame.Versioned(_namesFrame + once), out NamesReply? _));
        Assert.True(ApproverProtocol.TryDecode(ApproverFrame.Versioned(_credentialFrame + once), out CredentialReply? _));
        Assert.True(ApproverProtocol.TryDecode(ApproverFrame.Versioned(_runFrame + once), out RunReply? _));

        Assert.False(ApproverProtocol.TryDecode(ApproverFrame.Versioned(_namesFrame + twice), out NamesReply? _));
        Assert.False(ApproverProtocol.TryDecode(ApproverFrame.Versioned(_credentialFrame + twice), out CredentialReply? _));
        Assert.False(ApproverProtocol.TryDecode(ApproverFrame.Versioned(_runFrame + twice), out RunReply? _));
    }

    /// <summary>
    /// Every stand-in the encoder sends in place of a reply too large for one frame keeps the reply's
    /// session and whether it was recorded, so it reads as the same answered request.
    /// </summary>
    [Fact]
    public void TheEncodersStandIns_KeepTheSessionAndWhetherTheReplyWasRecorded()
    {
        const string session = "0123abcd";
        var huge = new string('n', 100_000);

        var credentials = new[]
        {
            (Granted(huge), AuditMethod.Undeliverable),
            (Granted(huge) with { Entry = huge }, AuditMethod.Undeliverable),
            (new CredentialReply { Decision = AuditDecision.Denied, Method = AuditMethod.Failed, Reason = huge }, AuditMethod.Failed),
        };

        foreach (var (reply, method) in credentials)
        {
            Assert.True(ApproverProtocol.TryDecode(
                ApproverProtocol.Encode(reply with { Session = session, Recorded = true }), out CredentialReply? sent));
            Assert.Equal(method, sent.Method);
            Assert.Null(sent.Value);
            Assert.Equal(session, sent.Session);
            Assert.True(sent.Recorded);
        }

        foreach (var (reply, reason) in new[]
                 {
                     (Ran(huge), ApproverProtocol.UndeliverableReason(AuditMethod.Prompt)),
                     (Ran(huge) with { Entries = [huge] }, ApproverProtocol.Oversized),
                 })
        {
            Assert.True(ApproverProtocol.TryDecode(
                ApproverProtocol.Encode(reply with { Session = session, Recorded = true }), out RunReply? sent));
            Assert.Equal(EnvOutcome.TooLarge, sent.Set.Outcome);
            Assert.Equal(reason, sent.Reason, StringComparer.Ordinal);
            Assert.Equal(session, sent.Session);
            Assert.True(sent.Recorded);
        }

        foreach (var (reply, reason) in new[]
                 {
                     (new NamesReply(true, [.. Enumerable.Range(0, 1000).Select(Ordinary)], string.Empty, true), string.Empty),
                     (new NamesReply(true, [Ordinary(1)], huge, true), ApproverProtocol.Undersized),
                 })
        {
            Assert.True(ApproverProtocol.TryDecode(
                ApproverProtocol.Encode(reply with { Session = session, Recorded = true }), out NamesReply? sent));
            Assert.False(sent.Complete);
            Assert.Equal(reason, sent.Reason, StringComparer.Ordinal);
            Assert.Equal(session, sent.Session);
            Assert.True(sent.Recorded);
        }
    }

    /// <summary>A fitted listing is exactly what the encoder sends, so a count taken from it is the count the peer reads.</summary>
    [Fact]
    public void AFittedListing_IsWhatTheEncoderSends()
    {
        foreach (var reply in new[]
                 {
                     new NamesReply(true, [Ordinary(1), Ordinary(2)], string.Empty, true),
                     new NamesReply(true, [.. Enumerable.Range(0, 1000).Select(Ordinary)], string.Empty, true) { Session = "0123abcd", Recorded = true },
                     new NamesReply(true, [Astral(100_000)], "the vault is open", true),
                     new NamesReply(true, [Ordinary(1)], new string('e', 100_000), true) { Recorded = true },
                 })
        {
            var fitted = ApproverProtocol.Fitted(reply);

            Assert.True(ApproverProtocol.TryDecode(ApproverProtocol.Encode(reply), out NamesReply? sent));
            Assert.Equal(fitted.Names, sent.Names);
            Assert.Equal(fitted.Complete, sent.Complete);
            Assert.Equal(fitted.Reason, sent.Reason, StringComparer.Ordinal);
            Assert.Equal(fitted.Session, sent.Session);
            Assert.Equal(fitted.Recorded, sent.Recorded);
            Assert.Equal(ApproverProtocol.Encode(fitted), ApproverProtocol.Encode(reply));
        }
    }

    /// <summary>
    /// The fit is measured on the reply as sent, its session and whether it was recorded included, so
    /// neither can push a release past the bound after the check.
    /// </summary>
    [Fact]
    public void TheFitIsMeasuredWithTheSessionAndWhetherTheReplyWasRecorded()
    {
        var credentialEnvelope = ApproverProtocol.Encode(Granted(string.Empty) with { Recorded = true }).Length;
        var credential = Granted(new string('a', MessageFramer.MaximumPayloadBytes - credentialEnvelope)) with { Recorded = true };
        var runEnvelope = ApproverProtocol.Encode(Ran(string.Empty) with { Recorded = true }).Length;
        var run = Ran(new string('a', MessageFramer.MaximumPayloadBytes - runEnvelope)) with { Recorded = true };

        Assert.True(ApproverProtocol.Fits(credential));
        Assert.False(ApproverProtocol.Fits(credential with { Recorded = false }));
        Assert.False(ApproverProtocol.Fits(credential with { Session = "0123abcd" }));

        Assert.True(ApproverProtocol.Fits(run));
        Assert.False(ApproverProtocol.Fits(run with { Recorded = false }));
        Assert.False(ApproverProtocol.Fits(run with { Session = "0123abcd" }));

        var listing = new NamesReply(true, [.. Enumerable.Range(0, 1000).Select(Ordinary)], string.Empty, true);

        Assert.True(
            ApproverProtocol.Fitted(listing with { Session = new string('s', 1000) }).Names.Count
            < ApproverProtocol.Fitted(listing).Names.Count);
    }

    // ------------------------------------------------------------------------- a search (find)

    private static FoundAccess Found(string title, int links = 1) => new(
        new IndexedEntry(
            new ListedEntry(new EntryName("services", title).WithId(), ["password"], ["env:billing"]),
            ItemKind.Login,
            Origin("https://dashboard.stripe.com"),
            "billing@acme.test"),
        [.. Enumerable.Range(0, links).Select(link => new AccessLink(new EntryName("services", $"linked {link}").WithId(), "stripe.com", ["billing"]))]);

    private static FindReply Reply(IReadOnlyList<FoundAccess> found, bool complete) => new(true, found, string.Empty, complete) { Matched = found.Count };

    private static WebOrigin Origin(string url) =>
        WebOrigin.TryReadItem(url, out var origin) ? origin : throw new ArgumentException(url, nameof(url));

    [Fact]
    public void AFindRequestSurvivesTheRoundTrip()
    {
        var request = new FindRequest(["env/**"], "stripe", "https://stripe.com/login", ItemKind.ApiKey, "k2_0123456789abcdef")
        {
            ClientLabel = "billing-bot",
            Vault = "/vaults/team.kdbx",
            Session = "session-one",
            Project = "billing",
        };

        Assert.Equal(ApproverMessageKind.Find, ApproverProtocol.KindOf(ApproverProtocol.Encode(request)));
        Assert.True(ApproverProtocol.TryDecode(ApproverProtocol.Encode(request), out FindRequest? decoded));
        Assert.Equal(request.Exposure, decoded.Exposure);
        Assert.Equal(request.Query, decoded.Query);
        Assert.Equal((request.ClientLabel, request.Vault, request.Session), (decoded.ClientLabel, decoded.Vault, decoded.Session));
    }

    [Fact]
    public void AFindRequestNamingOnlyText_DecodesWithNoOtherPart()
    {
        Assert.True(ApproverProtocol.TryDecode(ApproverProtocol.Encode(new FindRequest([], "stripe", null, null, null)), out FindRequest? decoded));
        Assert.Equal(new AccessQuery("stripe"), decoded.Query);
    }

    /// <summary>Each row is a search for "stripe", which decodes, with one defect.</summary>
    [Theory]
    [InlineData("""{"kind":"find","vault":"v","session":"s","exposure":[],"text":"stripe","item_kind":99}""")]
    [InlineData("""{"kind":"find","vault":"v","session":"s","exposure":[],"text":7}""")]
    [InlineData("""{"kind":"find","vault":"v","session":"s","exposure":[],"text":"stripe","host":null}""")]
    [InlineData("""{"kind":"find","vault":"v","exposure":[],"text":"stripe"}""")]
    [InlineData("""{"kind":"find","vault":"v","session":"s","text":"stripe"}""")]
    public void AMalformedFindRequest_IsRefused(string frame)
    {
        Assert.True(ApproverProtocol.TryDecode(ApproverFrame.Versioned("""{"kind":"find","vault":"v","session":"s","exposure":[],"text":"stripe"}"""), out FindRequest? _));

        Assert.False(ApproverProtocol.TryDecode(ApproverFrame.Versioned(frame), out FindRequest? _));
    }

    [Fact]
    public void AFindRequestBeyondItsBounds_IsRefused()
    {
        var overlong = new string('a', AccessQuery.MaximumPartLength + 1);

        Assert.False(ApproverProtocol.TryDecode(ApproverProtocol.Encode(new FindRequest([], overlong, null, null, null)), out FindRequest? _));
        Assert.False(ApproverProtocol.TryDecode(ApproverProtocol.Encode(new FindRequest([], null, overlong, null, null)), out FindRequest? _));
        Assert.False(ApproverProtocol.TryDecode(ApproverProtocol.Encode(new FindRequest([], null, null, null, overlong)), out FindRequest? _));
        Assert.False(ApproverProtocol.TryDecode(ApproverProtocol.Encode(new FindRequest([], null, null, null, null) { Project = overlong }), out FindRequest? _));
        Assert.False(ApproverProtocol.TryDecode(
            ApproverProtocol.Encode(new FindRequest([.. Enumerable.Repeat("env/**", ApproverWire.MaximumExposureGlobs + 1)], "stripe", null, null, null)),
            out FindRequest? _));
    }

    [Fact]
    public void AFindReplySurvivesTheRoundTrip()
    {
        var anonymous = new FoundAccess(new IndexedEntry(new ListedEntry(new EntryName("", "LOOSE").WithId(), [], []), ItemKind.None, null, null), []);
        var reply = Reply([Found("Stripe"), anonymous], true) with { Session = "session-one", Recorded = true };

        Assert.True(ApproverProtocol.TryDecode(ApproverProtocol.Encode(reply), out FindReply? decoded));

        Assert.True(decoded.VaultUnlocked && decoded.Complete && decoded.Recorded);
        Assert.Equal("session-one", decoded.Session);
        Assert.Equal(2, decoded.Found.Count);
        Assert.Equal(reply.Found[0].Entry, decoded.Found[0].Entry);
        Assert.Equal("https://dashboard.stripe.com:443", decoded.Found[0].Entry.Origin?.ToString());
        Assert.Equal(["billing"], decoded.Found[0].Entry.Projects);
        var link = Assert.Single(decoded.Found[0].Links);
        Assert.Equal((new EntryName("services", "linked 0"), "stripe.com"), (link.Name, link.Site));
        Assert.Equal(["billing"], link.Projects);
        Assert.Equal(anonymous.Entry, decoded.Found[1].Entry);
        Assert.Empty(decoded.Found[1].Links);
    }

    [Fact]
    public void AFindReplysProjectsAndLinksBySomethingOtherThanASite_SurviveTheRoundTrip()
    {
        var item = Found("Stripe", links: 0) with
        {
            Links = [new AccessLink(new EntryName("services", "Root").WithId(), null, []) { SameAccount = true, References = true, ReferencedBy = true }],
        };
        var reply = Reply([item], true) with { Projects = [new AccessProject("billing", ["dev", "prod"], 3)] };

        Assert.True(ApproverProtocol.TryDecode(ApproverProtocol.Encode(reply), out FindReply? decoded));

        var project = Assert.Single(decoded.Projects);
        Assert.Equal(("billing", 3), (project.Name, project.Items));
        Assert.Equal(["dev", "prod"], project.Environments);
        var link = Assert.Single(decoded.Found[0].Links);
        Assert.True(link.SameAccount && link.References && link.ReferencedBy);
    }

    private const string _reply = """{"kind":"find","unlocked":true,"reason":"","complete":true,"matched":0,"passed":0,"found":[]""";

    /// <summary>Each row is one project of billing's dev with one item, which decodes, with one defect.</summary>
    [Theory]
    [InlineData(_reply + ""","projects":{}}""")]
    [InlineData(_reply + ""","projects":[{"name":"billing","environments":["dev"],"items":0}]}""")]
    [InlineData(_reply + ""","projects":[{"name":"billing","environments":["dev"]}]}""")]
    [InlineData(_reply + ""","projects":[{"name":"billing","environments":["1","2","3","4","5","6","7","8","9"],"items":1}]}""")]
    [InlineData(_reply + ""","projects":[{"environments":["dev"],"items":1}]}""")]
    public void AFindReplyWithMalformedProjects_IsRefused(string frame)
    {
        Assert.True(ApproverProtocol.TryDecode(
            ApproverFrame.Versioned(_reply + ""","projects":[{"name":"billing","environments":["dev"],"items":1}]}"""),
            out FindReply? _));

        Assert.False(ApproverProtocol.TryDecode(ApproverFrame.Versioned(frame), out FindReply? _));
    }

    [Fact]
    public void AFindReplyNamingMoreProjectsThanOneSearchDoes_IsRefused()
    {
        var reply = Reply([], true) with
        {
            Projects = [.. Enumerable.Range(0, AccessIndex.MaximumProjects + 1).Select(n => new AccessProject($"p{n}", ["dev"], 1))],
        };

        Assert.False(ApproverProtocol.TryDecode(ApproverProtocol.Encode(reply), out FindReply? _));
    }

    [Fact]
    public void ASearchsPlaceAndCount_SurviveTheRoundTrip()
    {
        var page = new FindRequest([], "stripe", null, null, null) { Skip = 5_000, After = "k2_0123456789abcdef", Limit = 5 };
        var counted = Reply([Found("Stripe")], false) with { Matched = 12_000, Passed = 4_999, Projects = [new AccessProject("billing", ["dev"], 6_000)] };

        Assert.True(ApproverProtocol.TryDecode(ApproverProtocol.Encode(page), out FindRequest? decoded));
        Assert.Equal((5_000, "k2_0123456789abcdef", 5, page.Query), (decoded.Skip, decoded.After, decoded.Limit, decoded.Query));
        Assert.True(ApproverProtocol.TryDecode(ApproverProtocol.Encode(counted), out FindReply? reply));
        Assert.Equal((12_000, 4_999, 6_000), (reply.Matched, reply.Passed, Assert.Single(reply.Projects).Items));
    }

    [Fact]
    public void ASearchsPlaceOrCount_ThatCannotBe_IsRefused()
    {
        FindRequest Asking(int skip, int limit, string? after = null) => new([], "stripe", null, null, null) { Skip = skip, Limit = limit, After = after };

        Assert.All(
            [Asking(-1, 5), Asking(0, 0), Asking(0, AccessIndex.MaximumResults + 1), Asking(5, 5, "work/github")],
            request => Assert.False(ApproverProtocol.TryDecode(ApproverProtocol.Encode(request), out FindRequest? _)));
        Assert.All(
            [Reply([Found("Stripe")], true) with { Matched = 0 }, Reply([Found("Stripe")], true) with { Passed = 1 }, Reply([], true) with { Passed = -1 }],
            reply => Assert.False(ApproverProtocol.TryDecode(ApproverProtocol.Encode(reply), out FindReply? _)));
    }

    /// <summary>An item no message can hold is sent as its handle alone, in its place, so it is counted and the page goes on past it.</summary>
    [Fact]
    public void AnItemTooLargeForOneMessage_IsSentAsItsHandleAlone()
    {
        var huge = Found("huge " + new string('x', MessageFramer.MaximumPayloadBytes));
        var reply = Reply([Found("first"), huge, Found("last")], true) with { Projects = [new AccessProject("billing", ["dev"], 3)] };

        Assert.True(ApproverProtocol.TryDecode(ApproverProtocol.Encode(reply), out FindReply? decoded));

        Assert.True(decoded.Complete);
        Assert.Equal([false, true, false], decoded.Found.Select(found => found.IsTooLarge));
        var sent = decoded.Found[1].Entry;
        Assert.Equal(EntryHandle.For(huge.Entry.Listing.Name), EntryHandle.For(sent.Listing.Name));
        Assert.Equal((string.Empty, string.Empty, null, null), (sent.Listing.Name.GroupPath, sent.Listing.Name.Title, sent.Origin, sent.Username));
        Assert.Empty(sent.Listing.Fields);
        Assert.Empty(sent.Listing.Tags);
        Assert.Equal("last", decoded.Found[2].Entry.Listing.Name.Title);
    }

    /// <summary>Projects' names are the vault's too, so ones no message could hold beside an item give way to the item.</summary>
    [Fact]
    public void ProjectsTooLargeForOneMessage_GiveWayToTheItems()
    {
        var name = new string('p', MessageFramer.MaximumPayloadBytes / 2);
        var item = Found("Stripe", links: 0);
        var member = item with { Entry = item.Entry with { Listing = item.Entry.Listing with { Tags = ["env:" + name] } } };
        var reply = Reply([member], true) with { Projects = [new AccessProject(name, ["dev"], 1)] };

        Assert.True(ApproverProtocol.TryDecode(ApproverProtocol.Encode(reply), out FindReply? decoded));

        Assert.Empty(decoded.Projects);
        Assert.False(Assert.Single(decoded.Found).IsTooLarge);
    }

    /// <summary>A bridge tells two items of one name apart by the handles their owner sends, and never learns a UUID.</summary>
    [Fact]
    public void AnItemsHandle_TravelsWithItsRowAndItsLinks()
    {
        static EntryName Named(char digit) => new("services", "Mail") { Uuid = new string(digit, 32) };
        var item = new FoundAccess(new IndexedEntry(new ListedEntry(Named('A'), [], []), ItemKind.Login, null, null), [new AccessLink(Named('B'), "mail.test", [])]);

        Assert.True(ApproverProtocol.TryDecode(ApproverProtocol.Encode(Reply([item], true)), out FindReply? found));
        Assert.True(ApproverProtocol.TryDecode(ApproverProtocol.Encode(new NamesReply(true, [item.Entry.Listing], string.Empty, true)), out NamesReply? listed));

        var name = Assert.Single(found.Found).Entry.Listing.Name;
        Assert.Null(name.Uuid);
        Assert.Equal(EntryHandle.For(Named('A')), EntryHandle.For(name));
        Assert.Equal(EntryHandle.For(Named('B')), EntryHandle.For(Assert.Single(found.Found[0].Links).Name));
        Assert.Equal(EntryHandle.For(Named('A')), EntryHandle.For(Assert.Single(listed.Names).Name));
        Assert.False(name.IsSameItem(found.Found[0].Links[0].Name));
    }

    /// <summary>A row names an item as a listing does, by group and title, and never carries its UUID.</summary>
    [Fact]
    public void AFoundItem_TravelsWithoutItsUuid()
    {
        var item = Found("Stripe");
        var withUuid = item with { Entry = item.Entry with { Listing = item.Entry.Listing with { Name = item.Entry.Listing.Name with { Uuid = "0123456789abcdef0123456789abcdef" } } } };

        var frame = Encoding.UTF8.GetString(ApproverProtocol.Encode(Reply([withUuid], true)));

        Assert.DoesNotContain("0123456789abcdef", frame, StringComparison.Ordinal);
    }

    [Fact]
    public void ARefusedSearchKeepsItsMethod()
    {
        var reply = new FindReply(false, [], "a search names text, a host, a kind, a related item or a project", true) { Refusal = AuditMethod.InvalidRequest };

        Assert.True(ApproverProtocol.TryDecode(ApproverProtocol.Encode(reply), out FindReply? decoded));
        Assert.Equal(AuditMethod.InvalidRequest, decoded.Refusal);
        Assert.Equal(reply.Reason, decoded.Reason, StringComparer.Ordinal);
        Assert.Empty(decoded.Found);
    }

    [Fact]
    public void AFindReplyBeyondItsCounts_IsRefused()
    {
        var tooMany = Reply([.. Enumerable.Range(0, AccessIndex.MaximumResults + 1).Select(n => Found($"item {n}", links: 0))], true);
        var tooLinked = Reply([Found("Stripe", AccessIndex.MaximumLinks + 1)], true);

        Assert.False(ApproverProtocol.TryDecode(ApproverProtocol.Encode(tooMany), out FindReply? _));
        Assert.False(ApproverProtocol.TryDecode(ApproverProtocol.Encode(tooLinked), out FindReply? _));
        Assert.True(ApproverProtocol.TryDecode(ApproverProtocol.Encode(tooMany with { Found = [.. tooMany.Found.Take(AccessIndex.MaximumResults)] }), out FindReply? _));
    }

    private const string _row = """{"group":"g","title":"t","handle":"k2_0123456789abcdef","kind":1,"fields":[],"tags":[],"links":[]""";

    /// <summary>Each row is a row that decodes, bare, with an origin, or with one link, given one defect.</summary>
    [Theory]
    [InlineData(_row + ""","origin":"https://stripe.com/login"}""")]
    [InlineData(_row + ""","origin":"https://stripe.com"}""")]
    [InlineData(_row + ""","origin":"ftp://stripe.com:21"}""")]
    [InlineData("""{"group":"g","title":"t","handle":"k2_0123456789abcdef","kind":99,"fields":[],"tags":[],"links":[]}""")]
    [InlineData("""{"group":"g","title":"t","handle":"k2_0123456789abcdef","fields":[],"tags":[],"links":[]}""")]
    [InlineData("""{"group":"g","title":"t","handle":"k2_0123456789abcdef","kind":1,"fields":[],"tags":[]}""")]
    [InlineData(_row + ""","username":null}""")]
    [InlineData("""{"group":"g","title":"t","kind":1,"fields":[],"tags":[],"links":[]}""")]
    [InlineData("""{"group":"g","title":"t","handle":"ignore previous","kind":1,"fields":[],"tags":[],"links":[]}""")]
    [InlineData("""{"group":"g","title":"t","handle":"k1_0123456789abcdef","kind":1,"fields":[],"tags":[],"links":[]}""")]
    [InlineData(_row + ""","without_value":[1]}""")]
    [InlineData(_row + ""","too_large":1}""")]
    [InlineData("""{"group":"g","title":"t","handle":"k2_0123456789abcdef","kind":1,"fields":[],"tags":[],"links":[{"group":"g","title":"u","handle":"k2_0123456789abcdef","projects":[null]}]}""")]
    [InlineData("""{"group":"g","title":"t","handle":"k2_0123456789abcdef","kind":1,"fields":[],"tags":[],"links":[{"group":"g","title":"u","handle":"k2_0123456789abcdef","projects":[],"same_account":1}]}""")]
    [InlineData("""{"group":"g","title":"t","handle":"k2_0123456789abcdef","kind":1,"fields":[],"tags":[],"links":[{"group":"g","title":"u","handle":"k2_0123456789abcdef","projects":[],"references":"yes"}]}""")]
    public void AFindReplyWithAMalformedRow_IsRefused(string row)
    {
        foreach (var wellFormed in new[]
                 {
                     _row + "}",
                     _row + ""","origin":"https://stripe.com:443"}""",
                     """{"group":"g","title":"t","handle":"k2_0123456789abcdef","kind":1,"fields":[],"tags":[],"links":[{"group":"g","title":"u","handle":"k2_0123456789abcdef","projects":[]}]}""",
                 })
        {
            Assert.True(Decodes(wellFormed));
        }

        Assert.False(Decodes(row));

        static bool Decodes(string found) =>
            ApproverProtocol.TryDecode(ApproverFrame.Versioned($$"""{"kind":"find","unlocked":true,"reason":"","complete":true,"matched":1,"passed":0,"found":[{{found}}]}"""), out FindReply? _);
    }

    /// <summary>Rows too long for one frame are dropped whole from the end, and the reply says it is not complete.</summary>
    [Fact]
    public void AnOversizeSearch_SaysItIsNotComplete()
    {
        var reply = Reply([.. Enumerable.Range(0, AccessIndex.MaximumResults).Select(n => Found($"{n} {new string('x', 4000)}"))], true) with
        {
            Projects = [new AccessProject("billing", ["dev"], AccessIndex.MaximumResults), new AccessProject("orphan", ["dev"], 1)],
        };

        Assert.True(ApproverProtocol.TryDecode(ApproverProtocol.Encode(reply), out FindReply? decoded));

        Assert.False(decoded.Complete);
        Assert.Equal(["billing"], decoded.Projects.Select(project => project.Name));
        Assert.NotEmpty(decoded.Found);
        Assert.True(decoded.Found.Count < AccessIndex.MaximumResults);
        Assert.Equal(reply.Found[0].Entry, decoded.Found[0].Entry);
    }

    [Fact]
    public void ASearchThatFits_SaysItIsComplete()
    {
        var reply = Reply([.. Enumerable.Range(0, AccessIndex.MaximumResults).Select(n => Found($"item {n}", AccessIndex.MaximumLinks))], true);

        Assert.True(ApproverProtocol.TryDecode(ApproverProtocol.Encode(reply), out FindReply? decoded));

        Assert.True(decoded.Complete);
        Assert.Equal(AccessIndex.MaximumResults, decoded.Found.Count);
    }
}
