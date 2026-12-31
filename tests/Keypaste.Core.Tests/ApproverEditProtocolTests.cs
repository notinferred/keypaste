using System.Text;
using Keypaste.Core.Editing;
using Keypaste.Infrastructure;
using Keypaste.Messages.Ipc;
using Keypaste.Messages.Requests;
using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>
/// The <c>edit</c> frame: every action round-trips, a recipe goes as the recipe so no generated
/// value crosses, a value and a recipe together or neither is refused, and nothing prints a value.
/// </summary>
[Trait("Level", "Unit")]
public sealed class ApproverEditProtocolTests
{
    private const string _sentinel = "EDIT-WIRE-SENTINEL-9b30";

    private static readonly EntryName _name = new("work", "github");

    private static TerminalEdit Edit(string action) => action switch
    {
        "add" => new AddItem(_name, "octo", "https://github.example", "notes", NewSecret.Of(_sentinel)),
        "set" => new SetPassword(_name, NewSecret.Of(_sentinel)),
        "set-generated" => new SetPassword(_name, NewSecret.Generated(SecretRecipe.For(new PassphraseRecipe { WordCount = 6, Separator = '.' }))),
        "set-fields" => new SetFields(_name, [new FieldWrite("KEY", _sentinel, Protect: false), new FieldWrite("OTHER", "o", Protect: false)]),
        "rm" => new RemoveItem("work/github"),
        "rotate" => new RotatePassword(_name, SecretRecipe.Default),
        "field-rm" => new RemoveField("work/github", "KEY"),
        "env-set" => new EnvSetKey("billing", "prod", "API_KEY", "work/github", NewSecret.Of(_sentinel)),
        "env-rm" => new EnvRemoveKey("billing", "dev", "API_KEY", null),
        "env-pull" => new EnvPullFile("billing", "dev", null, $"API_KEY={_sentinel}\n"),
        "env-tag" => new TagItem("billing", "dev", "work/github", Tagging: true),
        "set-details" => new SetDetails(_name, "octo", null, _sentinel, null),
        "set-details-generated" => new SetDetails(_name, null, "https://github.example", null, NewSecret.Generated(SecretRecipe.Default)),
        "attach" => AttachFile.Of(_name, "statement.pdf", Encoding.UTF8.GetBytes(_sentinel)),
        "attachment-rm" => new RemoveAttachment("work/github", "statement.pdf"),
        "share-add" => Shared,
        "share-revoke" => new RevokeShare("abcdef12"),
        "share-expired" => new ForgetExpiredShares(),
        "share-create" => new CreateShare("kp://work/github#password", "password", 3600, 2, ShareSeal.Typed, _sentinel + "-long-enough-passphrase", "sam"),
        _ => new TagItem("billing", "dev", "work/github", Tagging: false),
    };

    private static AddSharedItem Shared { get; } = new(
        "From Sam",
        new SharePayload("github", [new ShareField("password", _sentinel, FieldType.Secret), new ShareField("username", "octo", FieldType.Text)], new DateTimeOffset(2026, 9, 24, 14, 40, 0, TimeSpan.Zero)),
        "sam@acme.dev");

    [Fact]
    public void Every_concrete_terminal_edit_reaches_its_validator()
    {
        var handled = new HashSet<Type>();
        foreach (var word in ApproverWire.EditWords)
        {
            // The round-trip case carries an old protection flag that a new field may no longer set.
            var edit = word == "set-fields" ? new SetFields(_name, [new FieldWrite("KEY", _sentinel)]) : Edit(word);
            Assert.True(TerminalEdits.TryValidate(edit, out var reason), $"{word}: {reason}");
            handled.Add(edit.GetType());
        }

        var edits = typeof(TerminalEdit).Assembly.GetTypes().Where(type => !type.IsAbstract && type.IsAssignableTo(typeof(TerminalEdit)));
        Assert.Empty(edits.Except(handled).Select(type => type.Name));
    }

    [Fact]
    public void A_link_the_holder_made_goes_back_whole_and_never_prints()
    {
        var expires = new DateTimeOffset(2026, 9, 25, 14, 40, 0, TimeSpan.Zero);
        var reply = new EditReply(AuditDecision.Granted, AuditMethod.Prompt, "made")
        {
            Done = new EditDone(EditAction.CreateShare, EditOutcome.ShareCreated, "work/github")
            {
                Names = ["abcdef12"],
                Handover = new ShareHandover("https://share.keypaste.com/#" + _sentinel, "six.generated.words", expires, "0011"),
            },
        };

        Assert.True(ApproverProtocol.TryDecode(ApproverProtocol.Encode(reply), out EditReply? decoded));

        var handover = decoded.Done!.Handover!;
        Assert.Equal(("https://share.keypaste.com/#" + _sentinel, "six.generated.words", expires, "0011"), (handover.Link, handover.Passphrase, handover.Expires, handover.Item));
        Assert.DoesNotContain(_sentinel, decoded.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain("six.generated", decoded.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void A_shared_item_arrives_whole_with_its_sender_and_title()
    {
        Assert.True(ApproverProtocol.TryDecode(ApproverProtocol.Encode(Request(Shared)), out EditRequest? decoded));

        var shared = Assert.IsType<AddSharedItem>(decoded.Edit);
        Assert.Equal(("From Sam", "sam@acme.dev", "github", Shared.Payload.Created), (shared.Title, shared.SharedBy, shared.Payload.Title, shared.Payload.Created));
        Assert.Equal(Shared.Payload.Fields, shared.Payload.Fields);
    }

    private static EditRequest Request(TerminalEdit edit) => new(edit) { Vault = "/vault.kdbx", Session = "session-one" };

    [Theory]
    [InlineData("add")]
    [InlineData("set")]
    [InlineData("set-generated")]
    [InlineData("set-fields")]
    [InlineData("rm")]
    [InlineData("rotate")]
    [InlineData("field-rm")]
    [InlineData("env-set")]
    [InlineData("env-rm")]
    [InlineData("env-pull")]
    [InlineData("env-tag")]
    [InlineData("env-untag")]
    [InlineData("set-details")]
    [InlineData("set-details-generated")]
    [InlineData("attach")]
    [InlineData("attachment-rm")]
    [InlineData("share-add")]
    [InlineData("share-revoke")]
    [InlineData("share-expired")]
    [InlineData("share-create")]
    public void Every_action_round_trips(string action)
    {
        var edit = Edit(action);

        var frame = ApproverProtocol.Encode(Request(edit));

        Assert.Equal(ApproverMessageKind.Edit, ApproverProtocol.KindOf(frame));
        Assert.True(ApproverProtocol.TryDecode(frame, out EditRequest? decoded));
        Assert.Equal(("/vault.kdbx", "session-one"), (decoded.Vault, decoded.Session));
        Assert.Equal(edit.Action, decoded.Edit.Action);
        Assert.Equal(Encoding.UTF8.GetString(frame), Encoding.UTF8.GetString(ApproverProtocol.Encode(decoded)));
        Assert.DoesNotContain(_sentinel, decoded.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void A_recipe_goes_as_the_recipe_and_never_as_a_value()
    {
        var frame = Encoding.UTF8.GetString(ApproverProtocol.Encode(Request(new SetPassword(_name, NewSecret.Generated(SecretRecipe.Default)))));

        Assert.Contains("\"generate\":", frame, StringComparison.Ordinal);
        Assert.DoesNotContain("\"value\":", frame, StringComparison.Ordinal);
    }

    /// <summary>Every setting of a recipe reaches the holder, and one a 1.0 holder can't honour goes as a kind it refuses rather than a plainer recipe.</summary>
    [Theory]
    [InlineData("custom-characters")]
    [InlineData("custom-words")]
    public void A_shaped_recipe_reaches_the_holder_whole_under_a_kind_1_0_refuses(string which)
    {
        var recipe = SecretRecipeJsonTests.Recipe(which);
        var frame = ApproverProtocol.Encode(Request(new SetPassword(_name, NewSecret.Generated(recipe))));

        Assert.Contains($"\"kind\":\"{which}\"", Encoding.UTF8.GetString(frame), StringComparison.Ordinal);
        Assert.True(ApproverProtocol.TryDecode(frame, out EditRequest? decoded));
        Assert.Equal(recipe, ((SetPassword)decoded.Edit).Password!.Recipe);
    }

    /// <summary>
    /// An action's number and word are what a 1.0.0 terminal and app read, so none ever changes: a new edit takes a new
    /// number and a new word, which an older app refuses.
    /// </summary>
    [Fact]
    public void Every_action_keeps_its_number_and_word()
    {
        Assert.Equal(
            [
                (0, "add"), (1, "set"), (2, "set-fields"), (3, "rm"), (4, "rotate"), (5, "field-rm"),
                (6, "env-set"), (7, "env-rm"), (8, "env-pull"), (9, "env-tag"), (10, "env-untag"), (11, "set-details"),
                (12, "attach"), (13, "attachment-rm"), (14, "share-add"), (15, "share-revoke"), (16, "share-expired"), (17, "share-create"),
            ],
            Enum.GetValues<EditAction>().Select(action => ((int)action, ApproverWire.ActionWord(action))));
    }

    /// <summary>What a 1.0.0 <c>keypaste add</c> and <c>rotate</c> send still decodes to the edit it asked for.</summary>
    [Fact]
    public void A_1_0_0_add_or_rotate_frame_still_decodes()
    {
        Assert.True(ApproverProtocol.TryDecode(
            ApproverFrame.Versioned("""{"kind":"edit","vault":"/v","session":"s","action":"add","group":"work","title":"github","username":"octo","url":"https://github.example","notes":"n","value":"x"}"""),
            out EditRequest? add));
        Assert.Equal(new AddItem(_name, "octo", "https://github.example", "n", NewSecret.Of("x")), add.Edit);

        Assert.True(ApproverProtocol.TryDecode(ApproverFrame.Versioned(_rotate), out EditRequest? rotate));
        Assert.Equal(new RotatePassword(_name, SecretRecipe.Default), rotate.Edit);
    }

    /// <summary>A detail left out goes as nothing, so the holder leaves it, and an empty one goes as empty, so the holder clears it.</summary>
    [Fact]
    public void Set_details_sends_only_what_it_names()
    {
        var frame = Encoding.UTF8.GetString(ApproverProtocol.Encode(Request(new SetDetails(_name, string.Empty, "https://github.example", null, null))));

        Assert.Contains("\"action\":\"set-details\"", frame, StringComparison.Ordinal);
        Assert.Contains("\"username\":\"\"", frame, StringComparison.Ordinal);
        Assert.DoesNotContain("\"notes\":", frame, StringComparison.Ordinal);
        Assert.DoesNotContain("\"value\":", frame, StringComparison.Ordinal);
        Assert.DoesNotContain("\"generate\":", frame, StringComparison.Ordinal);

        Assert.True(ApproverProtocol.TryDecode(Encoding.UTF8.GetBytes(frame), out EditRequest? decoded));
        Assert.Equal(new SetDetails(_name, string.Empty, "https://github.example", null, null), decoded.Edit);
    }

    private const string _set = """{"kind":"edit","vault":"/v","session":"s","action":"set","group":"work","title":"github","value":"x"}""";
    private const string _rotate = """{"kind":"edit","vault":"/v","session":"s","action":"rotate","group":"work","title":"github","generate":{"kind":"characters","length":20,"alphabet":15}}""";
    private const string _setFields = """{"kind":"edit","vault":"/v","session":"s","action":"set-fields","group":"work","title":"github","fields":[{"name":"KEY","value":"v"}]}""";
    private const string _remove = """{"kind":"edit","vault":"/v","session":"s","action":"rm","item":"x"}""";
    private const string _setDetails = """{"kind":"edit","vault":"/v","session":"s","action":"set-details","group":"work","title":"github","url":"u"}""";

    /// <summary>Each malformed frame is the well-formed one beside it, which decodes, with one defect.</summary>
    [Theory]
    [InlineData(_set, """{"kind":"edit","vault":"/v","session":"s","action":"set","group":"work","title":"github"}""")]
    [InlineData(_set, """{"kind":"edit","vault":"/v","session":"s","action":"set","group":"work","title":"github","value":"x","generate":{"kind":"characters","length":20,"alphabet":15}}""")]
    [InlineData(_set, """{"kind":"edit","vault":"/v","session":"s","action":"set","group":"work","title":"github","value":null}""")]
    [InlineData(_rotate, """{"kind":"edit","vault":"/v","session":"s","action":"rotate","group":"work","title":"github","generate":{"kind":"characters","length":2,"alphabet":15}}""")]
    [InlineData(_setFields, """{"kind":"edit","vault":"/v","session":"s","action":"set-fields","group":"work","title":"github","fields":[]}""")]
    [InlineData(_remove, """{"kind":"edit","vault":"/v","session":"s","action":"chmod","item":"x"}""")]
    [InlineData(_remove, """{"kind":"edit","vault":"/v","session":"s","action":"rm","item":"x","item":"y"}""")]
    [InlineData(_setDetails, """{"kind":"edit","vault":"/v","session":"s","action":"set-details","group":"work","url":"u"}""")]
    [InlineData(_setDetails, """{"kind":"edit","vault":"/v","session":"s","action":"set-details","group":"work","title":"github","url":"u","value":"x","generate":{"kind":"characters","length":20,"alphabet":15}}""")]
    [InlineData(_setDetails, """{"kind":"edit","vault":"/v","session":"s","action":"set-details","group":"work","title":"github","url":"u","value":null}""")]
    public void A_malformed_edit_is_refused(string wellFormed, string malformed)
    {
        Assert.True(ApproverProtocol.TryDecode(ApproverFrame.Versioned(wellFormed), out EditRequest? _));

        Assert.False(ApproverProtocol.TryDecode(ApproverFrame.Versioned(malformed), out EditRequest? _));
    }

    [Fact]
    public void A_reply_round_trips_with_the_variables_it_wrote()
    {
        var home = new EntryName("env/billing", ".env");
        var reply = new EditReply(AuditDecision.Granted, AuditMethod.Prompt, "a person allowed it")
        {
            Recorded = true,
            Done = new EditDone(EditAction.EnvPull, EditOutcome.Imported, "billing/dev")
            {
                Keys = [new EnvKeyWrite("A", EnvWriteChange.New, home, "A"), new EnvKeyWrite("B", EnvWriteChange.Unchanged, home, "B")],
                CreatesItem = true,
            },
        };

        Assert.True(ApproverProtocol.TryDecode(ApproverProtocol.Encode(reply), out EditReply? decoded));
        Assert.Equal((AuditDecision.Granted, AuditMethod.Prompt, true), (decoded.Decision, decoded.Method, decoded.Recorded));
        Assert.Equal(EditOutcome.Imported, decoded.Done!.Outcome);
        Assert.True(decoded.Done.CreatesItem);
        Assert.Equal([("A", EnvWriteChange.New), ("B", EnvWriteChange.Unchanged)], decoded.Done.Keys.Select(key => (key.Key, key.Change)));
    }

    [Fact]
    public void A_refusal_keeps_its_kind_and_an_unknown_method_is_a_failure()
    {
        var refused = new EditReply(AuditDecision.Denied, AuditMethod.InvalidRequest, "no item 'x'") { Refusal = EditRefusalKind.NotFound };
        Assert.True(ApproverProtocol.TryDecode(ApproverProtocol.Encode(refused), out EditReply? decoded));
        Assert.Equal(EditRefusalKind.NotFound, decoded.Refusal);

        var unknown = ApproverFrame.Versioned("""{"kind":"edit","decision":"granted","method":999,"reason":"?"}""");
        Assert.True(ApproverProtocol.TryDecode(unknown, out EditReply? future));
        Assert.Equal((AuditDecision.Denied, AuditMethod.Failed), (future.Decision, future.Method));
    }

    /// <summary>A password only a new item takes travels apart from an edit's value, so an app from before it never replaces an item's password with it.</summary>
    [Fact]
    public void A_password_for_a_new_item_only_is_never_sent_as_the_value()
    {
        var frame = ApproverProtocol.Encode(Request(new SetDetails(_name, "alex", null, null, null) { PasswordIfNew = NewSecret.Of(_sentinel) }));

        using var sent = System.Text.Json.JsonDocument.Parse(frame);
        Assert.False(sent.RootElement.TryGetProperty("value", out _));
        Assert.Equal(_sentinel, sent.RootElement.GetProperty("value_if_new").GetString());
        Assert.True(ApproverProtocol.TryDecode(frame, out EditRequest? decoded));
        var details = Assert.IsType<SetDetails>(decoded.Edit);
        Assert.Null(details.Password);
        Assert.Equal(_sentinel, details.PasswordIfNew!.Text);
        Assert.DoesNotContain(_sentinel, details.ToString(), StringComparison.Ordinal);
        Assert.False((details with { Password = NewSecret.Of("other") }).TryValidate(out _));
        Assert.False((details with { PasswordIfNew = NewSecret.Generated(SecretRecipe.Default) }).TryValidate(out _));
    }

    /// <summary>An attach edit names the file by length and SHA-256 and never carries its bytes, which go ahead of it in parts.</summary>
    [Fact]
    public void An_attach_edit_names_its_file_and_carries_none_of_it()
    {
        var file = Encoding.UTF8.GetBytes(_sentinel);
        var frame = ApproverProtocol.Encode(Request(AttachFile.Of(_name, "statement.pdf", file)));

        Assert.Equal(
            $$"""{"v":3,"kind":"edit","vault":"/vault.kdbx","session":"session-one","action":"attach","group":"work","title":"github","attachment":"statement.pdf","size":{{file.Length}},"sha256":"{{Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(file))}}"}""",
            Encoding.UTF8.GetString(frame));
        Assert.True(ApproverProtocol.TryDecode(frame, out EditRequest? decoded));
        var attach = Assert.IsType<AttachFile>(decoded.Edit);
        Assert.Null(attach.Content);
        Assert.Equal((file.Length, "statement.pdf"), (attach.Size, attach.Attachment));
    }

    /// <summary>What an attachment's edit did comes back with its size and whether history kept the item as it was; other edits' replies are unchanged.</summary>
    [Fact]
    public void An_attachment_reply_round_trips_its_size_and_history()
    {
        var reply = new EditReply(AuditDecision.Granted, AuditMethod.Prompt, "a person allowed it")
        {
            Done = new EditDone(EditAction.Attach, EditOutcome.AttachmentReplaced, "work/github") { Names = ["statement.pdf"], Size = 4096, HistoryDropped = true },
        };

        Assert.True(ApproverProtocol.TryDecode(ApproverProtocol.Encode(reply), out EditReply? decoded));
        Assert.Equal((EditAction.Attach, EditOutcome.AttachmentReplaced, 4096L, true), (decoded.Done!.Action, decoded.Done.Outcome, decoded.Done.Size, decoded.Done.HistoryDropped));

        var other = Encoding.UTF8.GetString(ApproverProtocol.Encode(new EditReply(AuditDecision.Granted, AuditMethod.Prompt, "ok") { Done = new EditDone(EditAction.RemoveField, EditOutcome.FieldRemoved, "work/github") }));
        Assert.DoesNotContain("size", other, StringComparison.Ordinal);
        Assert.DoesNotContain("history_dropped", other, StringComparison.Ordinal);
    }

    /// <summary>
    /// A part of a terminal's file has its own word, round-trips its bytes, fits a frame at its largest with a long vault path,
    /// and one with no bytes, too many, or bytes past its total is refused.
    /// </summary>
    [Fact]
    public void A_file_part_round_trips_within_one_frame_and_a_malformed_one_is_refused()
    {
        var data = Enumerable.Range(0, ApproverWire.MaximumAttachmentPartBytes).Select(i => (byte)i).ToArray();
        var part = new AttachmentPartRequest(EntryAttachment.MaximumSize, ApproverWire.MaximumAttachmentPartBytes, data) { Vault = "/" + new string('v', 4096), Session = "session-one" };
        var frame = ApproverProtocol.Encode(part);

        Assert.Equal(ApproverMessageKind.AttachmentPart, ApproverProtocol.KindOf(frame));
        Assert.True(ApproverProtocol.Fits(part));
        Assert.True(ApproverProtocol.TryDecode(frame, out AttachmentPartRequest? decoded));
        Assert.Equal((part.Total, part.Offset, part.Vault, part.Session), (decoded.Total, decoded.Offset, decoded.Vault, decoded.Session));
        Assert.Equal(data, decoded.Data);
        Assert.DoesNotContain(Convert.ToBase64String(data[..64]), decoded.ToString(), StringComparison.Ordinal);

        Assert.False(ApproverProtocol.TryDecode(ApproverProtocol.Encode(part with { Data = [] }), out AttachmentPartRequest? _));
        Assert.False(ApproverProtocol.TryDecode(ApproverProtocol.Encode(part with { Data = new byte[ApproverWire.MaximumAttachmentPartBytes + 1] }), out AttachmentPartRequest? _));
        Assert.False(ApproverProtocol.TryDecode(ApproverProtocol.Encode(part with { Total = 10, Offset = 5, Data = new byte[6] }), out AttachmentPartRequest? _));
        Assert.False(ApproverProtocol.TryDecode(ApproverProtocol.Encode(part with { Offset = -1 }), out AttachmentPartRequest? _));

        // A total over the cap still decodes, so the owner refuses it in words rather than by closing the connection.
        Assert.True(ApproverProtocol.TryDecode(ApproverProtocol.Encode(part with { Total = EntryAttachment.MaximumSize + 1, Offset = 0 }), out AttachmentPartRequest? _));

        var refused = new AttachmentPartReply(false, 0, "too large") { Refusal = EditRefusalKind.Invalid };
        Assert.True(ApproverProtocol.TryDecode(ApproverProtocol.Encode(refused), out AttachmentPartReply? said));
        Assert.Equal((false, 0, "too large", (EditRefusalKind?)EditRefusalKind.Invalid), (said.Accepted, said.Received, said.Reason, said.Refusal));
        Assert.True(ApproverProtocol.TryDecode(ApproverProtocol.Encode(new AttachmentPartReply(true, 24, string.Empty)), out AttachmentPartReply? held));
        Assert.Equal((true, 24, (EditRefusalKind?)null), (held.Accepted, held.Received, held.Refusal));
    }

    [Fact]
    public void An_edit_too_large_for_one_frame_does_not_fit()
    {
        var large = new EnvPullFile("billing", "dev", null, new string('A', MessageFramer.MaximumPayloadBytes));

        Assert.False(ApproverProtocol.Fits(Request(large)));
        Assert.True(ApproverProtocol.Fits(Request(new RemoveItem("work/github"))));
    }
}
