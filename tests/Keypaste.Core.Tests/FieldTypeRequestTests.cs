using Keypaste.Core.Agents;
using Keypaste.Core.Approval;
using Keypaste.Core.Home;
using Keypaste.Core.Ownership;
using Keypaste.Messages.Ipc;
using Keypaste.Messages.Requests;
using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>
/// Field types on the request path: a real vault, the owner's own authority and log, and only the person faked.
/// Each value is decided by its field's type under this computer's rules, its release form always applies, and each decision is
/// recorded as it was made, naming the type.
/// </summary>
[Trait("Level", "Integration")]
public sealed class FieldTypeRequestTests : IDisposable
{
    private const string _agent = "claude-code";
    private const string _password = "SENTINEL-CATEGORY-PASSWORD";
    private const string _token = "SENTINEL-CATEGORY-TOKEN";
    private const string _hotpSeed = "SENTINEL-HOTP-SEED";
    private const string _region = "eu-west-1";
    private const string _notes = "SENTINEL-CATEGORY-NOTES";
    private const string _database = "postgres://SENTINEL-CATEGORY-DB@db/app";
    private const string _codes = "SENTINEL-CATEGORY-RECOVERY-CODES";
    private const string _key = "deploy.pem";
    private const string _setupKey = "JBSWY3DPEHPK3PXP";
    private static readonly byte[] _keyBytes = [.. "SENTINEL-CATEGORY-ATTACHMENT"u8];
    private static readonly EntryName _github = new("work", "github");

    private readonly string _directory = Directory.CreateTempSubdirectory("keypaste-field-type-").FullName;
    private readonly ManualClock _clock = new();
    private readonly FakeChannel _channel = new();
    private readonly FakeAgentRules _rules = new();
    private readonly ApprovalGate _gate;
    private readonly Vault _vault;
    private readonly OwnerLog _log;
    private readonly SessionLifetime _lifetime = new("session-one");
    private readonly SessionAuthority _authority;

    public FieldTypeRequestTests()
    {
        using (var created = ClaimedVault.Create(VaultPath, EnvStoreTests.MasterPassword))
        {
            created.AddEntry(new VaultEntry { GroupPath = _github.GroupPath, Title = _github.Title, Username = "octocat", Url = "https://github.com", Password = _password, Notes = _notes });
            Assert.True(created.SetFields(_github,
            [
                new FieldWrite("API_TOKEN", _token),
                new FieldWrite("REGION_NAME", _region, Protect: false),
                new FieldWrite("TimeOtp-Secret", "12345678901234567890"),
                new FieldWrite("HmacOtp-Secret", _hotpSeed),
                new FieldWrite("HmacOtp-Secret-Hex", _hotpSeed),
                new FieldWrite("HmacOtp-Secret-Base32", _hotpSeed),
                new FieldWrite("HmacOtp-Secret-Base64", _hotpSeed),
                new FieldWrite("HmacOtp-Counter", "7", Protect: false),
                new FieldWrite("Recovery codes", _codes),
                new FieldWrite("api key", _token, Protect: false),
            ]));
            ProjectVariables.Set(created, "acme-api", "DATABASE_URL", _database);
            Assert.True(created.AddAttachment(_github, _key, new MemoryStream(_keyBytes), out _));

            created.AddEntry(new VaultEntry { GroupPath = "cards", Title = "Visa" });
            Assert.True(created.AddTag(new EntryName("cards", "Visa"), ItemKinds.CardTag));
            Assert.True(created.SetFields(new EntryName("cards", "Visa"), [new FieldWrite("Number", "SENTINEL-CARD-NUMBER"), new FieldWrite("Brand", "Visa", Protect: false)]));
            created.AddEntry(new VaultEntry { GroupPath = "ids", Title = "Me" });
            Assert.True(created.AddTag(new EntryName("ids", "Me"), "identity"));
            Assert.True(created.SetFields(new EntryName("ids", "Me"), [new FieldWrite("Social Security number", "SENTINEL-SSN")]));
            created.CreateEntry(
                new VaultEntry { GroupPath = "work", Title = "every type" },
            [
                new FieldWrite("TEXT", "plain text", Protect: false, FieldType.Text),
                new FieldWrite("SITE", "https://example.com", Protect: false, FieldType.Url),
                new FieldWrite("MAIL", "me@example.com", Protect: false, FieldType.Email),
                new FieldWrite("SINCE", "2026-12-14", Protect: false, FieldType.Date),
                new FieldWrite("ENABLED", "true", Protect: false, FieldType.Checkbox),
                new FieldWrite("SECRET", "SENTINEL-TYPED-SECRET", Protect: true, FieldType.Secret),
                new FieldWrite("NOTE", "SENTINEL-TYPED-NOTE", Protect: true, FieldType.Note),
                new FieldWrite("CERT", "SENTINEL-TYPED-CERT", Protect: true, FieldType.Certificate),
                new FieldWrite("GITHUB_2FA", _setupKey, Protect: true, FieldType.OneTimeCode),
                new FieldWrite("DEPLOY_KEY", "SENTINEL-TYPED-PRIVATE-KEY", Protect: true, FieldType.PrivateKey),
                new FieldWrite("SIGN_IN", "SENTINEL-TYPED-PASSKEY", Protect: true, FieldType.Passkey),
                new FieldWrite("BUNDLE", "SENTINEL-TYPED-FILE", Protect: true, FieldType.File),
                new FieldWrite("LINKED", "{REF:P@I:00000000000000000000000000000000}", Protect: true, FieldType.Reference),
            ],
                []);
            created.AddEntry(new VaultEntry { GroupPath = "cards", Title = "Hand made" });
            Assert.True(created.SetFields(new EntryName("cards", "Hand made"), [new FieldWrite("Number", "SENTINEL-HAND-NUMBER")]));
            created.AddEntry(new VaultEntry { GroupPath = "cards", Title = "Drawn" });
            Assert.True(created.SetFields(new EntryName("cards", "Drawn"), [new FieldWrite("Number", "SENTINEL-DRAWN-NUMBER")]));

            foreach (var account in new[] { "first", "second" })
            {
                created.AddEntry(new VaultEntry { GroupPath = "shared", Title = "certificate", Username = account });
            }

            foreach (var item in created.ReadEntries().Where(entry => entry.GroupPath == "shared"))
            {
                Assert.True(created.AddAttachment(new EntryName("shared", "certificate") { Uuid = item.Uuid }, "cert.pem", new MemoryStream([.. System.Text.Encoding.UTF8.GetBytes(item.Username)]), out _));
            }

            created.Save();
        }

        // Another KeePass app's card: its icon draws the kind, and no tag or kept kind names it.
        ForeignEdit.Apply(VaultPath, EnvStoreTests.MasterPassword, "Drawn", _clock.GetUtcNow().UtcDateTime, entry => entry.IconId = KeePassLib.PwIcon.Money);

        _vault = ClaimedVault.Open(VaultPath, EnvStoreTests.MasterPassword);
        _log = new OwnerLog(_directory);
        _gate = new ApprovalGate(_channel, _clock, ApprovalLimits.Default);
        _authority = Authority(_vault);
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private string VaultPath => Path.Combine(_directory, "vault.kdbx");

    public void Dispose()
    {
        _gate.Dispose();
        _lifetime.Dispose();
        _vault.Dispose();
        _log.Dispose();
        Directory.Delete(_directory, recursive: true);
    }

    /// <summary>Each asked value, by the type that decides it, as a request names it.</summary>
    public static TheoryData<FieldType, string, string> Values => new()
    {
        { FieldType.Secret, "work/github", "password" },
        { FieldType.Secret, "work/github", "API_TOKEN" },
        { FieldType.Secret, "work/github", "REGION_NAME" },
        { FieldType.Secret, "env/acme-api/variables", "DATABASE_URL" },
        { FieldType.Secret, "cards/Visa", "Number" },
        { FieldType.Secret, "ids/Me", "Social Security number" },
        { FieldType.OneTimeCode, "work/github", "totp" },
        { FieldType.Note, "work/github", "notes" },
        { FieldType.Note, "work/every type", "NOTE" },
        { FieldType.Certificate, "work/every type", "CERT" },
        { FieldType.Secret, "work/every type", "BUNDLE" },
        { FieldType.OneTimeCode, "work/every type", "GITHUB_2FA" },
    };

    [Theory]
    [MemberData(nameof(Values))]
    public async Task Each_asked_type_is_asked_by_default_and_the_persons_answer_is_released_and_logged_with_its_type(FieldType type, string entry, string field)
    {
        Assert.Equal(type, TypeOf(entry, field));

        _channel.Answer = ApprovalAnswer.Denied;
        var denied = await RequestAsync(entry, field);
        _clock.Advance(TimeSpan.FromMinutes(2));
        _channel.Answer = ApprovalAnswer.ApprovedOnce;
        var allowed = await RequestAsync(entry, field);

        Assert.Equal((AuditDecision.Denied, NothingGiven.Method, null), (denied.Decision, denied.Method, denied.Value));
        Assert.Equal((AuditDecision.Granted, AuditMethod.Prompt), (allowed.Decision, allowed.Method));
        Assert.NotNull(allowed.Value);
        Assert.Equal(2, _channel.Asked);
        Assert.Equal([("denied", "prompt"), ("granted", "prompt")], Lines());
        var named = $"{FieldTypes.Word(type)}: {FieldTypes.Gives(FieldTypes.Of(type).Release)}";
        Assert.Equal((RequestSubject.OfField(field), type), (Assert.Single(_channel.LastAsk!.Keys).Field, _channel.LastAsk.Keys[0].Kind.Type));
        Assert.All(_log.Lines(), line => Assert.EndsWith($"[{named}]", line.GetProperty("reason").GetString(), StringComparison.Ordinal));
    }

    [Theory]
    [MemberData(nameof(Values))]
    public async Task Each_asked_type_set_to_Allow_is_released_unasked_and_logged_as_allowed(FieldType type, string entry, string field)
    {
        _rules.Rules = TestRules.Open.Saying(type, AccessRule.Allow);

        var reply = await RequestAsync(entry, field);

        Assert.Equal((AuditDecision.Granted, AuditMethod.Allowed), (reply.Decision, reply.Method));
        Assert.NotNull(reply.Value);
        Assert.Equal(0, _channel.Asked);
        Assert.Equal([("granted", "allowed")], Lines());
        Assert.StartsWith("released without asking: the person set Read values to Without asking for all agents, for everything", Assert.Single(_log.Lines()).GetProperty("reason").GetString(), StringComparison.Ordinal);
    }

    [Theory]
    [MemberData(nameof(Values))]
    public async Task Each_asked_type_set_to_Block_is_refused_unasked_and_logged_as_blocked(FieldType type, string entry, string field)
    {
        _rules.Rules = TestRules.Open.Saying(AccessActions.Read, AccessRule.Block, type: type);
        _channel.Answer = ApprovalAnswer.ApprovedOnce;

        var reply = await RequestAsync(entry, field);

        Assert.Equal((AuditDecision.Denied, NothingGiven.Method, null), (reply.Decision, reply.Method, reply.Value));
        Assert.Equal(0, _channel.Asked);
        Assert.Equal([("denied", "blocked")], Lines());
    }

    /// <summary>A plain type is asked about like any other until the person lets it be read, and then released and logged.</summary>
    [Theory]
    [InlineData("TEXT", "plain text")]
    [InlineData("SITE", "https://example.com")]
    [InlineData("MAIL", "me@example.com")]
    [InlineData("SINCE", "2026-12-14")]
    [InlineData("ENABLED", "true")]
    public async Task Each_plain_type_is_asked_by_default_and_released_unasked_once_allowed(string field, string value)
    {
        _channel.Answer = ApprovalAnswer.ApprovedOnce;

        var asked = await RequestAsync("work/every type", field);
        _rules.Rules = TestRules.Open.Letting(TypeOf("work/every type", field));
        var reply = await RequestAsync("work/every type", field);

        Assert.Equal((AuditMethod.Prompt, value), (asked.Method, asked.Value));
        Assert.Equal((AuditDecision.Granted, AuditMethod.Allowed, value), (reply.Decision, reply.Method, reply.Value));
        Assert.Equal(1, _channel.Asked);
        Assert.EndsWith(": the value]", _log.Lines().Last().GetProperty("reason").GetString(), StringComparison.Ordinal);
    }

    /// <summary>A field typed One-time code under any name gives its current code, never its setup key, however it is answered.</summary>
    [Fact]
    public async Task A_typed_one_time_code_gives_its_current_code_whatever_the_answer()
    {
        _channel.Answer = ApprovalAnswer.ApprovedOnce;
        var asked = await RequestAsync("work/every type", "GITHUB_2FA");
        _rules.Rules = TestRules.Open.Saying(FieldType.OneTimeCode, AccessRule.Allow);
        var allowed = await RequestAsync("work/every type", "GITHUB_2FA");

        Assert.All([asked, allowed], reply => Assert.Matches("^[0-9]{6}$", reply.Value!));
        Assert.DoesNotContain(_setupKey, _log.Text(), StringComparison.Ordinal);
        Assert.Equal(new RuledType(FieldType.OneTimeCode), Assert.Single(_channel.LastAsk!.Keys).Kind);
    }

    /// <summary>
    /// A setup key, a Private key and a Passkey are never given by default; an answer for every type doesn't loosen them, and only one
    /// naming them releases a value.
    /// </summary>
    [Theory]
    [InlineData("DEPLOY_KEY", FieldType.PrivateKey, "SENTINEL-TYPED-PRIVATE-KEY")]
    [InlineData("SIGN_IN", FieldType.Passkey, "SENTINEL-TYPED-PASSKEY")]
    [InlineData("GITHUB_2FA", FieldType.OneTimeCode, _setupKey)]
    public async Task A_type_never_released_leaves_only_under_a_rule_naming_it(string field, FieldType type, string value)
    {
        var target = new RuledType(type, SetupKey: type == FieldType.OneTimeCode);
        _channel.Answer = ApprovalAnswer.ApprovedOnce;

        _rules.Rules = AllowingEveryType();
        var everyType = await RequestAsync("work/every type", field);
        _rules.Rules = TestRules.Open.Saying(AccessActions.Read, AccessRule.Allow, target);
        var named = await RequestAsync("work/every type", field);

        Assert.NotEqual(value, everyType.Value);
        Assert.Equal((AuditMethod.Allowed, value), (named.Method, named.Value));
    }

    /// <summary>A text field an earlier build typed File is no file, which only an attachment is, so the rules for Secret decide it and those for files don't.</summary>
    [Theory]
    [InlineData(AccessRule.Allow)]
    [InlineData(AccessRule.Block)]
    public async Task A_rule_for_files_does_not_decide_a_text_field_stored_as_one(AccessRule files)
    {
        _channel.Answer = ApprovalAnswer.ApprovedOnce;
        _rules.Rules = TestRules.Open.Saying(FieldType.File, files);

        var asked = await RequestAsync("work/every type", "BUNDLE");
        _rules.Rules = _rules.Rules.Saying(AccessActions.Read, AccessRule.Block, type: FieldType.Secret);
        var blocked = await RequestAsync("work/every type", "BUNDLE");

        Assert.Equal((AuditDecision.Granted, AuditMethod.Prompt), (asked.Decision, asked.Method));
        Assert.Equal((AuditDecision.Denied, NothingGiven.Method, null), (blocked.Decision, blocked.Method, blocked.Value));
        Assert.Equal("blocked", _log.LastMethod);
        Assert.Equal(1, _channel.Asked);
    }

    /// <summary>A Reference to no item leads nowhere, so it doesn't leave as stored, whatever the answer (law 7).</summary>
    [Fact]
    public async Task A_reference_to_nothing_is_refused()
    {
        _channel.Answer = ApprovalAnswer.ApprovedOnce;

        var reply = await RequestAsync("work/every type", "LINKED");

        Assert.Equal((AuditDecision.Denied, null), (reply.Decision, reply.Value));
        Assert.DoesNotContain("SENTINEL-TYPED", _log.Text(), StringComparison.Ordinal);
        Assert.DoesNotContain("{REF:", reply.Value ?? string.Empty, StringComparison.Ordinal);
    }

    /// <summary>An untyped custom field of any name, spaces or lower case included, is asked about as a Secret and released under its Allow.</summary>
    [Theory]
    [InlineData("Recovery codes", _codes)]
    [InlineData("api key", _token)]
    public async Task A_custom_field_of_any_name_is_asked_and_released_on_Allow(string field, string value)
    {
        Assert.Equal(FieldType.Secret, TypeOf("work/github", field));
        _channel.Answer = ApprovalAnswer.Denied;

        var asked = await RequestAsync("work/github", field);
        _rules.Rules = TestRules.Open.Saying(FieldType.Secret, AccessRule.Allow);
        _clock.Advance(TimeSpan.FromMinutes(2));
        var allowed = await RequestAsync("work/github", field);

        Assert.Equal((AuditDecision.Denied, NothingGiven.Method, null), (asked.Decision, asked.Method, asked.Value));
        Assert.Equal(RequestSubject.OfField(field), Assert.Single(_channel.LastAsk!.Keys).Field);
        Assert.Equal((AuditDecision.Granted, AuditMethod.Allowed, value), (allowed.Decision, allowed.Method, allowed.Value));
        Assert.Equal(1, _channel.Asked);
    }

    /// <summary>A field a TOTP seed is read from stays unreachable whatever the rules say: its code is released as <c>totp</c>, never its seed.</summary>
    [Fact]
    public async Task A_TOTP_seed_field_is_refused_unasked_under_every_rule()
    {
        _rules.Rules = AllowingEveryType();

        var reply = await RequestAsync("work/github", "TimeOtp-Secret");

        Assert.Equal((AuditDecision.Denied, AuditMethod.InvalidRequest, null), (reply.Decision, reply.Method, reply.Value));
        Assert.Equal(0, _channel.Asked);
    }

    /// <summary>
    /// KeePass 2's HOTP seed is a seed too, refused unasked under every rule; 1.0.0 released it as an ordinary custom field under a custom
    /// fields Allow.
    /// </summary>
    [Theory]
    [InlineData("HmacOtp-Secret")]
    [InlineData("HmacOtp-Secret-Hex")]
    [InlineData("HmacOtp-Secret-Base32")]
    [InlineData("HmacOtp-Secret-Base64")]
    [InlineData("HmacOtp-Counter")]
    public async Task A_HOTP_seed_field_is_refused_unasked_under_every_rule(string field)
    {
        _rules.Rules = AllowingEveryType();

        var reply = await RequestAsync("work/github", field);

        Assert.Equal((AuditDecision.Denied, AuditMethod.InvalidRequest, null), (reply.Decision, reply.Method, reply.Value));
        Assert.Equal(0, _channel.Asked);
        Assert.DoesNotContain(_hotpSeed, _log.Text(), StringComparison.Ordinal);
    }

    /// <summary>A listing and a search name an item's custom fields, never its HOTP seed fields.</summary>
    [Fact]
    public async Task A_HOTP_seed_field_is_never_listed_or_found()
    {
        var connection = $"conn-{Guid.NewGuid():N}";
        var attached = await _authority.AttachAsync(new AttachRequest(VaultPath) { Client = new AttachClient("Claude Code", "2.1.0", _agent) }, connection, Token);

        var names = await _authority.ListAsync(new NamesRequest(["**"]) { ClientLabel = _agent, Vault = VaultPath, Session = attached.Session! }, connection, Token);
        var found = await _authority.FindAsync(new FindRequest(["**"], "github", null, null, null) { ClientLabel = _agent, Vault = VaultPath, Session = attached.Session! }, connection, Token);

        Assert.DoesNotContain(names.Names, entry => entry.Name == _github);
        var listed = Assert.Single(found.Found, one => one.Entry.Listing.Name == _github).Entry.Listing;
        Assert.Contains("api key", listed.Fields);
        Assert.DoesNotContain(listed.Fields, field => field.StartsWith("HmacOtp-", StringComparison.Ordinal));
        var searched = Assert.Single(found.Found, result => result.Entry.Listing.Name == _github);
        Assert.Contains("api key", searched.Entry.Listing.Fields);
        Assert.DoesNotContain(searched.Entry.Listing.Fields, field => field.StartsWith("HmacOtp-", StringComparison.Ordinal));
    }

    /// <summary>An answer for text decides an item's username and leaves its URL, of another type, asked.</summary>
    [Fact]
    public async Task An_answer_for_text_decides_a_username_and_not_a_URL()
    {
        Assert.Equal((FieldType.Text, FieldType.Url), (TypeOf("work/github", "username"), TypeOf("work/github", "url")));

        var asked = await RequestAsync("work/github", "username");
        _clock.Advance(TimeSpan.FromMinutes(2));
        _rules.Rules = TestRules.Open.Letting(FieldType.Text);
        var allowed = await RequestAsync("work/github", "username");
        var url = await RequestAsync("work/github", "url");

        Assert.Equal((AuditDecision.Denied, NothingGiven.Method), (asked.Decision, asked.Method));
        Assert.Equal((AuditDecision.Granted, AuditMethod.Allowed, "octocat"), (allowed.Decision, allowed.Method, allowed.Value));
        Assert.Equal((AuditDecision.Denied, NothingGiven.Method), (url.Decision, url.Method));
        Assert.Equal(2, _channel.Asked);
    }

    /// <summary>A never for reading refuses every type, a plain one included, without asking anybody.</summary>
    [Fact]
    public async Task A_never_for_reading_refuses_a_URL_unasked()
    {
        _rules.Rules = TestRules.Open.Saying(AccessActions.Read, AccessRule.Block);

        var blocked = await RequestAsync("work/github", "url");

        Assert.Equal((NothingGiven.Method, null), (blocked.Method, blocked.Value));
        Assert.Equal("blocked", _log.LastMethod);
        Assert.Equal(0, _channel.Asked);
    }

    /// <summary>Listing works whatever text's rule says: asking about usernames hides values, not which items there are.</summary>
    [Fact]
    public async Task Listing_works_with_text_asked()
    {
        _rules.Rules = TestRules.Open.Saying(FieldType.Text, AccessRule.Ask);
        var connection = $"conn-{Guid.NewGuid():N}";
        var attached = await _authority.AttachAsync(new AttachRequest(VaultPath) { Client = new AttachClient("Claude Code", "2.1.0", _agent) }, connection, Token);

        Assert.True(_vault.AddTag(_github, "env:shop"));
        _vault.Save();
        var names = await _authority.ListAsync(new NamesRequest(["**"]) { ClientLabel = _agent, Vault = VaultPath, Session = attached.Session! }, connection, Token);

        Assert.True(names.VaultUnlocked, names.Reason);
        Assert.Contains(names.Names, entry => entry.Name == _github);
    }

    /// <summary>Changing a field's rule ends a person's refusal of it, and leaves standing a refusal of a field the change does not cover.</summary>
    [Fact]
    public async Task A_rule_change_clears_the_cooldown_only_for_the_fields_it_covers()
    {
        _channel.Answer = ApprovalAnswer.Denied;
        await RequestAsync("work/github", "password", connection: "conn-1");
        await RequestAsync("work/github", "notes", connection: "conn-1");
        var handler = Handler(_vault);

        Assert.True(handler.TryChangeRules(rules => rules.Letting(FieldType.Secret), out var problem), problem);
        var password = await RequestAsync("work/github", "password", handler: handler, connection: "conn-1");
        var notes = await RequestAsync("work/github", "notes", handler: handler, connection: "conn-1");

        Assert.Equal((AuditDecision.Granted, AuditMethod.Allowed, _password), (password.Decision, password.Method, password.Value));
        Assert.Equal((AuditDecision.Denied, AuditMethod.Cooldown), (notes.Decision, notes.Method));
        Assert.Equal(2, _channel.Asked);
    }

    [Fact]
    public async Task An_attachment_is_asked_by_default_and_released_as_base64_naming_it_in_the_log()
    {
        _channel.Answer = ApprovalAnswer.ApprovedOnce;

        var reply = await RequestAttachmentAsync("work/github", _key);

        Assert.Equal((AuditDecision.Granted, AuditMethod.Prompt, Convert.ToBase64String(_keyBytes)), (reply.Decision, reply.Method, reply.Value));
        Assert.Equal(RequestSubject.OfAttachment(_key), Assert.Single(_channel.LastAsk!.Keys).Field);
        var line = Assert.Single(_log.Lines());
        Assert.Equal("attachment", line.GetProperty("args").GetProperty("field").GetString());
        Assert.EndsWith($"; attachment {_key} [file: the value]", line.GetProperty("reason").GetString(), StringComparison.Ordinal);
    }

    /// <summary>The current code is decided and read as itself beside a text field called <c>totp</c>, whatever that field is recorded as or refers to.</summary>
    [Theory]
    [InlineData(FieldType.PrivateKey, "SENTINEL-NAMED-CODE-KEY")]
    [InlineData(FieldType.Reference, "{REF:P@I:00000000000000000000000000000000}")]
    public async Task A_code_is_given_beside_a_text_field_called_totp(FieldType type, string text)
    {
        var both = new EntryName("work", "both codes");
        _vault.CreateEntry(
            new VaultEntry { GroupPath = both.GroupPath, Title = both.Title },
            [new FieldWrite("TimeOtp-Secret-Base32", _setupKey, Protect: true, FieldType.OneTimeCode), new FieldWrite(CredentialFields.Totp, text, Protect: true, type)],
            []);
        _vault.Save();
        _rules.Rules = TestRules.Open.Seeing(new Dictionary<string, FieldType>(StringComparer.Ordinal) { [AgentRules.RecordKey(_vault.EntryUuid(both)!, CredentialFields.Totp)] = type });
        _channel.Answer = ApprovalAnswer.ApprovedOnce;
        using var spec = _vault.ReadTotp(both, out _);

        var reply = await RequestAsync("work/both codes", CredentialFields.Totp);

        Assert.True(reply.Decision == AuditDecision.Granted, reply.Reason);
        Assert.Equal((AuditDecision.Granted, AuditMethod.Prompt, spec!.Code(_clock).Value), (reply.Decision, reply.Method, reply.Value));
        Assert.Equal(1, _channel.Asked);
    }

    /// <summary>A record of a custom field another program called <c>username</c> never decides the item's own username.</summary>
    [Fact]
    public async Task A_standard_field_is_never_decided_by_the_record_of_a_custom_one()
    {
        _rules.Rules = TestRules.Open.Letting(FieldType.Text).Seeing(new Dictionary<string, FieldType>(StringComparer.Ordinal) { [AgentRules.RecordKey(_vault.EntryUuid(_github)!, "username")] = FieldType.PrivateKey });

        var reply = await RequestAsync("work/github", "username");

        Assert.Equal((AuditMethod.Allowed, "octocat"), (reply.Method, reply.Value));
    }

    /// <summary>An agent's word <c>attachment</c> means a real attachment, never a text field an item holds under that name, whatever the field's type.</summary>
    [Theory]
    [InlineData(FieldType.Secret)]
    [InlineData(FieldType.PrivateKey)]
    public async Task An_attachment_request_never_reaches_a_text_field_called_attachment(FieldType type)
    {
        const string text = "SENTINEL-NAMED-ATTACHMENT-TEXT";
        var both = new EntryName("work", "both");
        var alone = new EntryName("work", "text alone");
        foreach (var item in new[] { both, alone })
        {
            _vault.CreateEntry(new VaultEntry { GroupPath = item.GroupPath, Title = item.Title }, [new FieldWrite(CredentialFields.Attachment, text, Protect: true, type)], []);
        }

        Assert.True(_vault.AddAttachment(both, CredentialFields.Attachment, new MemoryStream(_keyBytes), out _));
        _vault.Save();
        _rules.Rules = TestRules.Open.Saying(FieldType.File, AccessRule.Allow);
        _channel.Answer = ApprovalAnswer.ApprovedOnce;

        var given = await RequestAttachmentAsync("work/both", CredentialFields.Attachment);
        var missing = await RequestAttachmentAsync("work/text alone", CredentialFields.Attachment);
        var unnamed = await RequestAsync("work/both", CredentialFields.Attachment);

        Assert.Equal((AuditMethod.Allowed, Convert.ToBase64String(_keyBytes)), (given.Method, given.Value));
        Assert.Equal((AuditDecision.Denied, null), (missing.Decision, missing.Value));
        Assert.Equal((AuditDecision.Denied, null), (unnamed.Decision, unnamed.Value));
        Assert.DoesNotContain(text, string.Join('\n', _log.Lines().Select(line => line.ToString())), StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_attachment_is_released_unasked_under_Allow_and_refused_unasked_under_Block()
    {
        _channel.Answer = ApprovalAnswer.ApprovedOnce;

        _rules.Rules = TestRules.Open.Saying(FieldType.File, AccessRule.Allow);
        var allowed = await RequestAttachmentAsync("work/github", _key);
        _rules.Rules = TestRules.Open.Saying(AccessActions.Read, AccessRule.Block, type: FieldType.File);
        var blocked = await RequestAttachmentAsync("work/github", _key);

        Assert.Equal((AuditMethod.Allowed, Convert.ToBase64String(_keyBytes)), (allowed.Method, allowed.Value));
        Assert.Equal((AuditDecision.Denied, NothingGiven.Method, null), (blocked.Decision, blocked.Method, blocked.Value));
        Assert.Equal("blocked", _log.LastMethod);
        Assert.Equal(0, _channel.Asked);
    }

    [Fact]
    public async Task An_attachment_name_the_item_does_not_hold_is_refused()
    {
        _channel.Answer = ApprovalAnswer.ApprovedOnce;

        var reply = await RequestAttachmentAsync("work/github", "missing.pem");

        Assert.Equal((AuditDecision.Denied, AuditMethod.OutOfScope, NothingGiven.Reason), (reply.Decision, reply.Method, reply.Reason));
        Assert.Equal(0, _channel.Asked);
    }

    /// <summary>An attachment over the cap another program wrote into the vault is refused, and one at the cap crosses the pipe whole.</summary>
    [Fact]
    public async Task An_attachment_over_5_MiB_is_refused_and_one_at_5_MiB_is_released()
    {
        var interop = (Internal.KeePassInterop)typeof(Vault).GetField("_interop", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.GetValue(_vault)!;
        var large = new byte[EntryAttachment.MaximumSize + 1];
        Assert.Equal(1, interop.SetAttachment(_github, "large.bin", large, large.Length, out _));
        Assert.Equal(1, interop.SetAttachment(_github, "most.bin", large, EntryAttachment.MaximumSize, out _));
        _vault.Save();
        _rules.Rules = TestRules.Open.Saying(FieldType.File, AccessRule.Allow);

        var over = await RequestAttachmentAsync("work/github", "large.bin");
        var most = await RequestAttachmentAsync("work/github", "most.bin");

        Assert.Equal((AuditDecision.Denied, "the attachment is larger than 5 MiB, the most keypaste releases"), (over.Decision, over.Reason));
        Assert.Equal(AuditDecision.Granted, most.Decision);
        Assert.Equal(EntryAttachment.MaximumSize, Convert.FromBase64String(most.Value!).Length);
        Assert.True(Sent.Frame(most).Length < ApproverWire.MaximumAttachmentReplyFrameBytes);
    }

    [Fact]
    public async Task A_lock_while_an_attachment_is_asked_releases_nothing()
    {
        _channel.Hold = true;
        var asked = RequestAttachmentAsync("work/github", _key).AsTask();
        await _channel.Waiting.WaitAsync(TimeSpan.FromSeconds(10), Token);
        _lifetime.End();

        var withdrawn = await asked.WaitAsync(TimeSpan.FromSeconds(10), Token);

        Assert.Equal((AuditDecision.Denied, AuditMethod.VaultLocked, null), (withdrawn.Decision, withdrawn.Method, withdrawn.Value));
    }

    /// <summary>Two items answering to the name are put to the person to pick, and exactly the picked item's attachment is released.</summary>
    [Fact]
    public async Task Two_items_answering_to_an_attachment_request_are_picked_from()
    {
        _channel.Answer = ApprovalAnswer.ApprovedOnce;
        _channel.Pick = ask => ask.Keys.Single(key => key.Item == _vault.ReadEntries().Single(entry => entry.Username == "second").Uuid);

        var reply = await RequestAttachmentAsync("shared/certificate", "cert.pem");

        Assert.Equal((AuditDecision.Granted, Convert.ToBase64String("second"u8.ToArray())), (reply.Decision, reply.Value));
        Assert.Equal(1, _channel.PickersAsked);
    }

    /// <summary>
    /// A passkey's field, by KeePassXC's name, is a Passkey whatever type is stored for it: Blocked by default, and never loosened by a rule
    /// for every type, so a request naming one is refused before anybody is asked.
    /// </summary>
    [Fact]
    public async Task A_passkey_field_is_refused_unless_a_rule_names_passkeys()
    {
        Assert.Equal(FieldType.Passkey, FieldTypes.OfRequest("KPEX_PASSKEY_PRIVATE_KEY_PEM", ItemKind.None, FieldType.Text, isProtected: false));

        _channel.Answer = ApprovalAnswer.ApprovedOnce;
        List<CredentialReply> replies = [];

        foreach (var rules in new[] { TestRules.Open, AllowingEveryType() })
        {
            _rules.Rules = rules;
            replies.Add(await RequestAsync("work/github", "KPEX_PASSKEY_PRIVATE_KEY_PEM"));
        }

        Assert.All(replies, reply => Assert.Equal((AuditDecision.Denied, null), (reply.Decision, reply.Value)));
        Assert.Equal(0, _channel.Asked);
    }

    /// <summary>A lock while the person is asked withdraws the question, and after it nothing is released, an allowed category included.</summary>
    [Fact]
    public async Task A_lock_releases_nothing()
    {
        _channel.Hold = true;
        var asked = RequestAsync("work/github", "password").AsTask();
        await _channel.Waiting.WaitAsync(TimeSpan.FromSeconds(10), Token);
        _lifetime.End();
        var withdrawn = await asked.WaitAsync(TimeSpan.FromSeconds(10), Token);

        _rules.Rules = TestRules.Open.Saying(FieldType.Note, AccessRule.Allow);
        var afterwards = await RequestAsync("work/github", "notes", attach: false);

        Assert.Equal((AuditDecision.Denied, AuditMethod.VaultLocked, null), (withdrawn.Decision, withdrawn.Method, withdrawn.Value));
        Assert.Equal(AuditDecision.Denied, afterwards.Decision);
        Assert.Null(afterwards.Value);
        Assert.True(_channel.Withdrawn);
        Assert.DoesNotContain(_password, _log.Text(), StringComparison.Ordinal);
        Assert.DoesNotContain(_notes, _log.Text(), StringComparison.Ordinal);
    }

    /// <summary>
    /// Agent records a vault already carries, even ones saying Automatic and always allowing this item, are ignored and
    /// left in place: the vault releases nothing unasked.
    /// </summary>
    [Fact]
    public async Task A_vault_carrying_an_agent_record_releases_nothing_unasked()
    {
        var item = _vault.EntryUuid(_github)!;
        var record = "{\"acaf\":1,\"see\":[\"**\"],\"values\":true,\"run\":true,\"mode\":\"automatic-commands\",\"always\":{\"items\":[\"" + item + "\"]}}";

        Assert.True(_vault.WriteRecord(new EntryName(ReservedGroups.Agents, _agent), AcafIds.Agent, "acaf", record));
        _vault.Save();

        using var reopened = ClaimedVault.Open(VaultPath, EnvStoreTests.MasterPassword);
        var authority = Authority(reopened);
        _channel.Answer = ApprovalAnswer.Denied;

        var reply = await RequestAsync("work/github", "password", authority: authority);

        Assert.Equal((AuditDecision.Denied, NothingGiven.Method, null), (reply.Decision, reply.Method, reply.Value));
        Assert.Equal("prompt", _log.LastMethod);
        Assert.Equal(1, _channel.Asked);
        Assert.Contains(record, reopened.ReadRecords(ReservedGroups.Agents, "acaf").Select(read => read.Value));
    }

    /// <summary>Letting an agent read every value doesn't let it run commands with them, which has an answer of its own.</summary>
    [Fact]
    public async Task A_run_is_decided_by_the_answer_for_commands_whatever_reading_is()
    {
        _channel.Answer = ApprovalAnswer.ApprovedOnce;

        _rules.Rules = AllowingEveryType();
        var asked = await RunAsync();
        _rules.Rules = AllowingEveryType().Saying(AccessActions.Commands, AccessRule.Block, agent: _agent);
        var never = await RunAsync();

        Assert.Equal((EnvOutcome.Resolved, AuditMethod.Prompt), (asked.Set.Outcome, asked.Method));
        Assert.Equal((EnvOutcome.Declined, AuditMethod.OutOfScope), (never.Set.Outcome, never.Method));
        Assert.Equal(1, _channel.Asked);
        Assert.EndsWith("[DATABASE_URL secret: the value]", _log.Lines().First().GetProperty("reason").GetString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_run_whose_set_holds_a_Blocked_field_is_refused_unasked()
    {
        _channel.Answer = ApprovalAnswer.ApprovedOnce;
        _rules.Rules = TestRules.Open.Saying(FieldType.Secret, AccessRule.Block);

        var reply = await RunAsync();

        Assert.Equal(AuditMethod.OutOfScope, reply.Method);
        Assert.Empty(reply.Set.Variables);
        Assert.Equal(0, _channel.Asked);
    }

    /// <summary>
    /// A card's own fields have fixed types by its kind: its number a Secret and its brand Text, so letting text be read releases the brand alone; a hand-made card of
    /// no kind keeps an untyped number, which counts as a Secret too, so nothing reads looser.
    /// </summary>
    [Fact]
    public async Task A_cards_own_fields_are_typed_by_its_kind()
    {
        Assert.Equal(FieldType.Text, TypeOf("cards/Visa", "Brand"));
        Assert.Equal(FieldType.Secret, TypeOf("cards/Visa", "Number"));
        Assert.Equal(FieldType.Secret, TypeOf("cards/Hand made", "Number"));
        Assert.Equal(ItemKind.Card, _vault.Find(new EntryName("cards", "Drawn"))!.Kind);
        Assert.Equal(FieldType.Secret, TypeOf("cards/Drawn", "Number"));
        _rules.Rules = TestRules.Open.Letting(FieldType.Text);
        _channel.Answer = ApprovalAnswer.Denied;

        var brand = await RequestAsync("cards/Visa", "Brand");
        var number = await RequestAsync("cards/Visa", "Number");

        Assert.Equal(("Visa", AuditMethod.Allowed), (brand.Value, brand.Method));
        Assert.Equal((AuditDecision.Denied, NothingGiven.Method), (number.Decision, number.Method));
        Assert.Equal("prompt", _log.LastMethod);
        Assert.Equal(1, _channel.Asked);
    }

    /// <summary>Rules that cannot be read refuse every agent request before anybody is asked.</summary>
    [Fact]
    public async Task Unreadable_rules_refuse_unasked()
    {
        _rules.Unreadable = "agents.toml: line 1: details is \"shown\" or \"hidden\"";
        _channel.Answer = ApprovalAnswer.ApprovedOnce;

        var reply = await RequestAsync("work/github", "username");

        Assert.Equal((AuditDecision.Denied, AuditMethod.Failed, null), (reply.Decision, reply.Method, reply.Value));
        Assert.Equal(0, _channel.Asked);
    }

    private ApproverHandler Handler(Vault vault) =>
        new(new VaultCredentialSource(() => _lifetime.IsLive ? vault : null, _clock), new VaultEntryNameLister(() => vault), _gate, _rules);

    private SessionAuthority Authority(Vault vault, ApproverHandler? handler = null)
    {
        handler ??= Handler(vault);

        return new SessionAuthority(
            VaultIdentity.Of(_directory, VaultPath),
            () => _lifetime,
            handler,
            () => _log.Log,
            new SessionEnvironments(_gate, lifetime => ReferenceEquals(lifetime, _lifetime) && lifetime.IsLive ? vault : null, _clock),
            clock: _clock);
    }

    private FieldType TypeOf(string entry, string field)
    {
        var name = EntryName.Parse(entry);
        return new ApproverHandler(new VaultCredentialSource(() => _vault), new VaultEntryNameLister(() => _vault), _gate, _rules).TypeOf(name, field);
    }

    private static AgentRules AllowingEveryType() => TestRules.Open.Saying(AccessActions.Read, AccessRule.Allow);

    private ValueTask<CredentialReply> RequestAttachmentAsync(string entry, string attachment) =>
        RequestAsync(entry, CredentialFields.Attachment, attachment: attachment);

    private async ValueTask<CredentialReply> RequestAsync(
        string entry,
        string field,
        bool attach = true,
        SessionAuthority? authority = null,
        ApproverHandler? handler = null,
        string? attachment = null,
        string? connection = null)
    {
        authority ??= handler is null ? _authority : Authority(_vault, handler);
        connection ??= $"conn-{Guid.NewGuid():N}";
        var session = "session-one";

        if (attach)
        {
            var attached = await authority.AttachAsync(new AttachRequest(VaultPath) { Client = new AttachClient("Claude Code", "2.1.0", _agent) }, connection, Token);
            Assert.True(attached.Attached, attached.Reason);
            session = attached.Session!;
        }

        return await authority.RequestAsync(
            new CredentialRequest
            {
                Entry = entry,
                Field = field,
                Attachment = attachment,
                Reason = "deploy the app",
                Exposure = ["**"],
                ClientName = "Claude Code",
                ClientLabel = _agent,
                Vault = VaultPath,
                Session = session,
            },
            connection,
            Token);
    }

    private async ValueTask<RunReply> RunAsync()
    {
        var connection = $"conn-{Guid.NewGuid():N}";
        var attached = await _authority.AttachAsync(new AttachRequest(VaultPath) { Client = new AttachClient("Claude Code", "2.1.0", _agent) }, connection, Token);

        return await _authority.ReleaseRunAsync(
            new RunRequest
            {
                Program = OperatingSystem.IsWindows() ? @"C:\tools\npm.exe" : "/usr/bin/npm",
                Command = ["npm", "run", "migrate"],
                Directory = _directory,
                Project = "acme-api",
                Reason = "run the pending migration",
                Exposure = ["**"],
                ClientName = "Claude Code",
                ClientLabel = _agent,
                Vault = VaultPath,
                Session = attached.Session!,
            },
            connection,
            Token);
    }

    private List<(string Decision, string Method)> Lines() =>
        [.. _log.Lines().Select(line => (line.GetProperty("decision").GetString()!, line.GetProperty("method").GetString()!))];
}
