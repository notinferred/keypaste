using KeePassLib.Security;
using Keypaste.Core.Agents;
using Keypaste.Core.Approval;
using Keypaste.Core.Editing;
using Keypaste.Core.Home;
using Keypaste.Core.Ownership;
using Keypaste.Messages.Ipc;
using Keypaste.Messages.Requests;
using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>The same through the vault's owner: a run, a set, a value asked for, a save and a change make text of what they give and no other protected value.</summary>
public sealed partial class OneValueReadTests
{
    private const string _nothingMade = "";
    private const string _supplied = "supplied-value";

    private static readonly string[] _all = ["**"];

    private string VaultPath => Path.Combine(_directory, "vault.kdbx");

    private VaultIdentity Identity => VaultIdentity.Of(_directory, VaultPath);

    [Theory]
    [InlineData("STRIPE_KEY", "store-stripe")]
    [InlineData("COPIED_KEY", "Bank-key")]
    [InlineData(null, "Bank-key, store-hidden, store-mail, store-stripe")]
    public async Task A_run_makes_text_of_the_variables_it_gives(string? key, string made)
    {
        using var owner = new Owner(this);

        var (reply, text) = await MadeTextBy(() => owner.RunAsync(run => run with { Project = "store", Keys = key is null ? null : [key] }));

        Assert.Equal(EnvOutcome.Resolved, reply.Set.Outcome);
        Assert.Equal(made, text);
    }

    [Theory]
    [InlineData("kp:///api/Stripe#API_KEY", "Stripe-key")]
    [InlineData("kp:///api/Stripe#password", "Stripe-password")]
    [InlineData("kp:///api/Stripe#COPY", "Bank-password")]
    [InlineData("kp://store/dev/STRIPE_KEY", "store-stripe")]
    [InlineData("kp://store/dev/COPIED_KEY", "Bank-key")]
    public async Task A_run_from_a_reference_makes_text_of_the_value_it_leads_to(string reference, string made)
    {
        using var owner = new Owner(this);

        var (reply, text) = await MadeTextBy(() => owner.RunAsync(run => run with { References = [new RunReference("TOKEN", reference)] }));

        Assert.Equal(made, Assert.Single(reply.Set.Variables).Value);
        Assert.Equal(made, text);
    }

    [Theory]
    [InlineData("kp:///api/Stripe#API_KEY")]
    [InlineData("kp:///api/Stripe#password")]
    [InlineData("kp:///api/Stripe#COPY")]
    [InlineData("kp://store/dev/STRIPE_KEY")]
    [InlineData("kp://store/dev/COPIED_KEY")]
    public async Task A_run_the_person_refuses_makes_no_text(string reference)
    {
        _channel.Answer = ApprovalAnswer.Denied;
        using var owner = new Owner(this);

        var (reply, text) = await MadeTextBy(() => owner.RunAsync(run => run with { References = [new RunReference("TOKEN", reference)] }));

        Assert.Equal((EnvOutcome.Declined, 1), (reply.Set.Outcome, _channel.Asked));
        Assert.Equal(_nothingMade, text);
    }

    [Theory]
    [InlineData("HIDDEN_KEY")]
    [InlineData("MISSING_KEY")]
    public async Task A_run_naming_a_hidden_or_missing_key_makes_no_text(string key)
    {
        Hide("HIDDEN_KEY");
        using var owner = new Owner(this);

        var (reply, text) = await MadeTextBy(() => owner.RunAsync(run => run with { Project = "store", Keys = [key] }));

        Assert.NotEqual(EnvOutcome.Resolved, reply.Set.Outcome);
        Assert.Equal(_nothingMade, text);
    }

    [Theory]
    [InlineData(ApprovalAnswer.ApprovedOnce, "Bank-key, Stripe-password")]
    [InlineData(ApprovalAnswer.Denied, _nothingMade)]
    public async Task A_set_makes_text_of_the_fields_it_gives(ApprovalAnswer answer, string made)
    {
        _channel.Answer = answer;
        var request = new SetRequest { Items = [new SetItem("api/Stripe", "password"), new SetItem("api/Stripe", "username"), new SetItem("api/Bank", "API_KEY")], Reason = "deploy", Exposure = _all, ClientName = ApproverFixture.Agent, ClientLabel = ApproverFixture.Agent };

        var (reply, text) = await MadeTextBy(async () => await _handler.RequestSetAsync(request, "conn-1", Token));

        Assert.Equal((answer == ApprovalAnswer.ApprovedOnce, 1), (reply.Decision == AuditDecision.Granted, _channel.Asked));
        Assert.Equal(made, text);
    }

    [Theory]
    [InlineData("STRIPE_KEY", "", "store-stripe")]
    [InlineData("MISSING_KEY", "", _nothingMade)]
    [InlineData("HIDDEN_KEY", "", _nothingMade)]
    [InlineData("password", "api/Stripe", "Stripe-password")]
    [InlineData("API_KEY", "api/Stripe", "Stripe-key")]
    [InlineData("MISSING_KEY", "api/Stripe", _nothingMade)]
    public async Task Asking_for_a_value_makes_text_of_the_one_held(string name, string item, string made)
    {
        Hide("HIDDEN_KEY");
        _channel.Type = _ => _supplied;
        using var owner = new Owner(this);
        ValueRequest request = new() { Reason = "verify", Exposure = _all };

        var (_, text) = await MadeTextBy(() => owner.ValueAsync(item.Length > 0 ? request with { Item = item, Field = name } : request with { Project = "store", Stage = "dev", Variable = name }));

        Assert.Equal(made, text);
    }

    [Theory]
    [InlineData("STRIPE_KEY", "", true)]
    [InlineData("MISSING_KEY", "", true)]
    [InlineData("HIDDEN_KEY", "", false)]
    [InlineData("password", "api/Stripe", true)]
    [InlineData("API_KEY", "api/Stripe", true)]
    [InlineData("MISSING_KEY", "api/Stripe", true)]
    [InlineData("password", "api/Missing", true)]
    public async Task A_save_makes_text_of_no_value_already_there(string name, string item, bool saves)
    {
        Hide("HIDDEN_KEY");
        using var owner = new Owner(this);
        SaveRequest request = new() { Value = _supplied, Reason = "rotate", Exposure = _all };

        var (reply, text) = await MadeTextBy(() => owner.SaveAsync(item.Length > 0 ? request with { Item = item, Field = name } : request with { Project = "store", Environment = "dev", Key = name }));

        Assert.Equal((saves, 1), (reply.Decision == AuditDecision.Granted, _channel.Asked));
        Assert.Equal(_nothingMade, text);
    }

    [Fact]
    public async Task A_change_to_an_item_makes_no_text()
    {
        using var owner = new Owner(this);

        var (reply, text) = await MadeTextBy(() => owner.ChangeAsync("api/Stripe"));

        Assert.Equal(AuditDecision.Granted, reply.Decision);
        Assert.Equal(_nothingMade, text);
    }

    [Fact]
    public async Task A_request_decided_again_by_a_changed_setting_makes_text_of_the_value_it_gives()
    {
        WaitUntilEverythingIsAllowed();

        var (reply, text) = await MadeTextBy(() => RequestAsync("API_KEY"));

        Assert.Equal((AuditMethod.Allowed, "Stripe-key", 1), (reply.Method, reply.Value, _channel.Asked));
        Assert.Equal("Stripe-key", text);
    }

    [Fact]
    public async Task A_run_decided_again_by_a_changed_setting_makes_text_of_the_variable_it_gives()
    {
        WaitUntilEverythingIsAllowed();
        using var owner = new Owner(this);

        var (reply, text) = await MadeTextBy(() => owner.RunAsync(run => run with { Project = "store", Keys = ["STRIPE_KEY"] }));

        Assert.Equal((AuditMethod.Allowed, EnvOutcome.Resolved, 1), (reply.Method, reply.Set.Outcome, _channel.Asked));
        Assert.Equal("store-stripe", text);
    }

    /// <summary>What another item's fields are and fill in from decides what an agent may do, and is told without making any of them text.</summary>
    [Theory]
    [InlineData("username", _nothingMade)]
    [InlineData("password", "Stripe-password")]
    [InlineData("API_KEY", "Stripe-key")]
    public async Task A_request_makes_no_text_of_another_items_codes_keys_or_placeholders(string field, string made)
    {
        var (first, firstText) = await MadeTextBy(() => RequestAsync(field));
        var (second, secondText) = await MadeTextBy(() => RequestAsync(field));

        Assert.Equal((AuditDecision.Granted, AuditDecision.Granted), (first.Decision, second.Decision));
        Assert.Equal((made, made), (firstText, secondText));
    }

    private void WaitUntilEverythingIsAllowed()
    {
        _channel.Hold = true;
        _channel.WhileAsking = () => Assert.True(_handler.TryChangeRules(rules => rules.Saying(AgentAccessTree.Every, AccessRule.Allow), out var problem), problem);
    }

    private static void AddAnotherProgramsItem(Vault vault)
    {
        EntryName other = new("elsewhere", "Other");
        vault.AddEntry(new VaultEntry { GroupPath = other.GroupPath, Title = other.Title, Password = "Other-password", Url = "https://other.example/?p={PASSWORD}" });

        foreach (var (field, value) in (ReadOnlySpan<(string, string)>)
        [
            ("otp", "otpauth://totp/Other:sam?secret=JBSWY3DPEHPK3PXP"),
            ("TOTP Seed", "GEZDGNBVGY3TQOJQ"),
            ("Seed phrase", "other recovery phrase"),
            ("Backup 2FA", "JBSW Y3DP EHPK 3PXQ"),
            ("SSH", "-----BEGIN OPENSSH PRIVATE KEY-----\nb3BlbnNzaC1rZXk\n-----END OPENSSH PRIVATE KEY-----"),
            ("SAFE", "x{PASSWORD}y{S:SSH}"),
        ])
        {
            StringsOf(vault, other).Set(field, new ProtectedString(true, value));
        }
    }

    private static void AddDatabase(Vault vault)
    {
        EntryName database = new("elsewhere", "Database");
        vault.CreateEntry(
            new VaultEntry { GroupPath = database.GroupPath, Title = database.Title, Username = "app", Password = "Database-password", Kind = ItemKind.Database },
            [
                new FieldWrite(DatabaseEngines.EngineField, "PostgreSQL", Protect: false),
                new FieldWrite(IndexedEntry.HostField, "db.example", Protect: false),
                new FieldWrite(KindFieldNames.Options, "sslpassword=Database-option", Protect: true),
                new FieldWrite(DatabaseEngines.UrlField, "postgresql://{USERNAME}:{PASSWORD}@{S:Host}/", Protect: true),
            ],
            []);
        Assert.Equal(ItemEditOutcome.Edited, vault.EditItem(database, new ItemEdit { AddressFollowsFields = true }).Outcome);
    }

    private static void AddProjects(Vault vault)
    {
        foreach (var (project, key, value) in (ReadOnlySpan<(string, string, string)>)[("store", "STRIPE_KEY", "store-stripe"), ("store", "MAIL_KEY", "store-mail"), ("store", "HIDDEN_KEY", "store-hidden"), ("billing", "LEDGER_KEY", "billing-ledger")])
        {
            Assert.Null(new EnvStore(vault).Set(project, "dev", key, value).Refusal);
        }

        var bank = _bank with { Uuid = vault.EntryUuid(_bank) };
        Assert.Null(new EnvStore(vault).Set("store", "dev", "COPIED_KEY", FieldReferences.To(bank, "API_KEY")).Refusal);
        Assert.True(vault.SetFields(_stripe, [new FieldWrite("COPY", FieldReferences.To(bank, "password"), Type: FieldType.Reference)]));
    }

    private void Hide(string title)
    {
        var place = new AccessPlace { Vault = LinkedAccess.Read(_vault, Identity, _rules.Rules.Sentences).Vault, Item = _vault.ReadItems().Single(item => item.Name.Title == title).Name.Uuid };
        _rules.Rules = _rules.Rules.Seeing(new SightSentence(AccessStatement.NewId(), Who.AllAgents, place, Sight.Unlisted));
    }

    /// <summary>What a request answers, and each protected value the vault held before it that the request made text, kept or not.</summary>
    private async Task<(T Reply, string Made)> MadeTextBy<T>(Func<Task<T>> request)
    {
        var secrets = DatabaseOf(_vault).RootGroup.GetEntries(true)
            .SelectMany(entry => entry.Strings)
            .Where(held => held.Value.IsProtected && !held.Value.IsEmpty)
            .Select(held => new string(held.Value.ReadChars()))
            .Where(value => !FieldReferences.IsReference(value))
            .ToHashSet(StringComparer.Ordinal);
        var wholeReads = _vault.WholeReads.Secrets;
        System.Collections.Concurrent.ConcurrentBag<string> made = [];
        HeldValue.MadeText = value => value.Meets(text =>
        {
            made.Add(new string(text));
            return true;
        });

        var reply = await request();

        HeldValue.MadeText = null;
        Assert.Equal(wholeReads, _vault.WholeReads.Secrets);
        Assert.DoesNotContain(ProtectedStringsHeldAsText(_vault), held => secrets.Contains(held.Value.ReadString()));
        return (reply, string.Join(", ", made.Where(secrets.Contains).Distinct().Order(StringComparer.Ordinal)));
    }

    /// <summary>The open vault's owner, as the app composes it, with the person faked.</summary>
    private sealed class Owner : IDisposable
    {
        private const string _connection = "conn-owner";
        private readonly SessionLifetime _lifetime = new("session-one");
        private readonly OneValueReadTests _test;
        private readonly OwnerLog _log;
        private readonly SessionAuthority _authority;

        internal Owner(OneValueReadTests test)
        {
            _test = test;
            _log = new OwnerLog(test._directory);
            _authority = new SessionAuthority(
                test.Identity,
                () => _lifetime,
                test._handler,
                () => _log.Log,
                new SessionEnvironments(test._gate, _ => test._vault, TimeProvider.System),
                clock: TimeProvider.System,
                saver: new SessionSaver(test._gate, _ => test._vault, Write, TimeProvider.System, narrate: null),
                changer: new SessionItemChanger(test._gate, _ => test._vault, Write, TimeProvider.System, narrate: null),
                values: new SessionValues(test._gate, Write, narrate: null));
        }

        public void Dispose()
        {
            _lifetime.Dispose();
            _log.Dispose();
        }

        internal async Task<RunReply> RunAsync(Func<RunRequest, RunRequest> with)
        {
            var session = await AttachAsync();
            return await _authority.ReleaseRunAsync(with(new RunRequest { Program = OperatingSystem.IsWindows() ? @"C:\tools\npm.exe" : "/usr/bin/npm", Command = ["npm", "test"], Directory = _test._directory, Reason = "test", Exposure = _all, ClientName = ApproverFixture.Agent, ClientLabel = ApproverFixture.Agent, Vault = _test.VaultPath, Session = session }), _connection, Token);
        }

        internal async Task<ValueReply> ValueAsync(ValueRequest request)
        {
            var session = await AttachAsync();
            return await _authority.RequestValueAsync(request with { ClientName = ApproverFixture.Agent, ClientLabel = ApproverFixture.Agent, Vault = _test.VaultPath, Session = session }, _connection, Token);
        }

        internal async Task<SaveReply> SaveAsync(SaveRequest request)
        {
            var session = await AttachAsync();
            return await _authority.SaveAsync(request with { ClientName = ApproverFixture.Agent, ClientLabel = ApproverFixture.Agent, Vault = _test.VaultPath, Session = session }, _connection, Token);
        }

        internal async Task<ItemChangeReply> ChangeAsync(string entry)
        {
            var session = await AttachAsync();
            return await _authority.ChangeItemAsync(new ItemChangeRequest { Entry = entry, Change = ItemChangeRules.MoveToRecycleBin, Reason = "unused", Exposure = _all, ClientName = ApproverFixture.Agent, ClientLabel = ApproverFixture.Agent, Vault = _test.VaultPath, Session = session }, _connection, Token);
        }

        private AgentSave Write(SessionLifetime lifetime, Func<Vault, bool> apply) => OwnersWrite.To(_test._vault, apply);

        private async Task<string> AttachAsync()
        {
            var attached = await _authority.AttachAsync(new AttachRequest(_test.VaultPath) { Client = new AttachClient(ApproverFixture.Agent, "1.0", ApproverFixture.Agent) }, _connection, Token);
            Assert.True(attached.Attached, attached.Reason);
            return attached.Session!;
        }
    }
}
