using System.Reflection;
using KeePassLib;
using KeePassLib.Collections;
using KeePassLib.Security;
using Keypaste.Core.Approval;
using Keypaste.Core.Internal;
using Keypaste.Messages.Requests;
using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>
/// An agent's request makes text of the one value it releases. A second check beside the read counter looks at the open database itself,
/// which keeps a protected value as text for as long as the vault is open once anything reads it as a string.
/// </summary>
[Trait("Level", "Integration")]
public sealed partial class OneValueReadTests : IDisposable
{
    private const string _master = "correct horse battery staple";

    private static readonly EntryName _stripe = new("api", "Stripe");
    private static readonly EntryName _bank = new("api", "Bank");
    private static readonly EntryName _hidden = new("personal", "Hidden");
    private static readonly EntryName _plain = new("personal", "Plain");
    private static readonly string[] _exposure = ["api/**"];
    private static readonly (int WholeReads, string HeldAsText) _nothing = (0, string.Empty);

    private readonly string _directory = Directory.CreateTempSubdirectory("keypaste-one-value-").FullName;
    private readonly FakeChannel _channel = new() { Answer = ApprovalAnswer.ApprovedOnce };
    private readonly FakeAgentRules _rules = new() { Rules = TestRules.Open };
    private readonly Vault _vault;
    private readonly ApprovalGate _gate;
    private readonly ApproverHandler _handler;

    public OneValueReadTests()
    {
        var path = Path.Combine(_directory, "vault.kdbx");

        using (var vault = ClaimedVault.Create(path, _master))
        {
            foreach (var name in (EntryName[])[_stripe, _bank])
            {
                vault.AddEntry(new VaultEntry { GroupPath = name.GroupPath, Title = name.Title, Username = "alex", Password = $"{name.Title}-password", Notes = $"{name.Title}-notes" });
                Assert.True(vault.SetFields(name, [new FieldWrite("API_KEY", $"{name.Title}-key", Type: FieldType.Secret), new FieldWrite("PIN", $"{name.Title}-pin", Type: FieldType.Secret)]));
                Assert.True(vault.AddTag(name, "env:shop"));
                using var content = new MemoryStream([1, 2, 3]);
                Assert.True(vault.AddAttachment(name, "key.bin", content, out _));
            }

            vault.AddEntry(new VaultEntry { GroupPath = _hidden.GroupPath, Title = _hidden.Title, Username = "sam", Password = "Hidden-password", Url = "https://bank.example/{USERNAME}" });
            vault.AddEntry(new VaultEntry { GroupPath = _plain.GroupPath, Title = _plain.Title, Username = "sam", Password = "Plain-password", Url = "https://bank.example/" });

            foreach (var (field, source) in (ReadOnlySpan<(string, EntryName)>)[("LOGIN", _bank), ("HIDDEN_LOGIN", _hidden), ("PLAIN_LOGIN", _plain)])
            {
                Assert.True(vault.SetFields(_stripe, [new FieldWrite(field, FieldReferences.To(source with { Uuid = vault.EntryUuid(source) }, "username"), Type: FieldType.Reference)]));
            }

            // As another program writes one: with no type kept.
            StringsOf(vault, _stripe).Set("UNTYPED", new ProtectedString(true, "Stripe-untyped"));
            vault.AddEntry(new VaultEntry { GroupPath = "elsewhere", Title = "Other", Password = "Other-password" });
            AddProjects(vault);
            vault.Save();
        }

        // Opened afresh: a value this process wrote is text already.
        _vault = ClaimedVault.Open(path, _master);
        _gate = new ApprovalGate(_channel, new ManualClock(), ApprovalLimits.Default);
        _handler = new ApproverHandler(new VaultCredentialSource(() => _vault), new VaultEntryNameLister(() => _vault), _gate, _rules);
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public void Dispose()
    {
        _gate.Dispose();
        _vault.Dispose();
        Directory.Delete(_directory, recursive: true);
    }

    [Theory]
    [InlineData("password", "Stripe-password")]
    [InlineData("notes", "Stripe-notes")]
    [InlineData("API_KEY", "Stripe-key")]
    [InlineData("UNTYPED", "Stripe-untyped")]
    public async Task A_request_for_one_value_reads_no_other_password_or_note(string field, string expected)
    {
        var before = ReadSoFar();

        var reply = await RequestAsync(field);

        Assert.Equal((AuditDecision.Granted, expected), (reply.Decision, reply.Value));
        Assert.Equal(1, _channel.Asked);
        Assert.Equal(_nothing, Since(before));
    }

    [Fact]
    public async Task Listing_and_finding_names_reads_no_password_or_note()
    {
        var before = ReadSoFar();

        var listed = await _handler.ListAsync(new NamesRequest(_exposure) { ClientLabel = ApproverFixture.Agent }, "conn-1", Token);
        var found = await _handler.FindAsync(new FindRequest(_exposure, "ledger", null, null, null) { ClientLabel = ApproverFixture.Agent }, "conn-1", Token);

        Assert.Equal(["api", "env/store", "env/billing"], listed.Names.Select(listing => listing.Name.GroupPath).Distinct());
        Assert.Single(found.Found);
        Assert.Equal(_nothing, Since(before));
    }

    [Fact]
    public void Reading_an_attachment_reads_no_password_or_note()
    {
        var source = new VaultCredentialSource(() => _vault);
        var before = ReadSoFar();

        Assert.True(source.TryResolve("api/Stripe", out var name, out _));
        Assert.True(source.TryReadAttachment(name, "key.bin", out var value, out _));

        using (value)
        {
            Assert.Equal(Convert.ToBase64String([1, 2, 3]), value.Value.ToString());
        }

        Assert.Equal(_nothing, Since(before));
    }

    [Fact]
    public void Working_out_what_an_agent_may_do_makes_no_value_text_but_what_a_placeholder_leads_through()
    {
        // A field with no type is read to tell its type, and a reference to tell that it still is one.
        foreach (var field in (string[])["UNTYPED", "LOGIN", "HIDDEN_LOGIN", "PLAIN_LOGIN"])
        {
            Assert.True(StringsOf(_vault, _stripe).Remove(field));
        }

        var source = new VaultCredentialSource(() => _vault);
        var before = ReadSoFar();
        var made = 0;
        HeldValue.MadeText = value => made += value.Meets(FieldReferences.MayBeReference) ? 0 : 1;

        Assert.True(source.TryLink(TestRules.Open.Sentences, out _, out _));

        // The address that holds {USERNAME}, read to find it and to follow it, and the username it names.
        Assert.Equal(3, made);
        Assert.Equal(_nothing, Since(before));
    }

    [Fact]
    public async Task A_reference_keeps_nothing_of_its_source_when_the_person_refuses()
    {
        _channel.Answer = ApprovalAnswer.Denied;
        var before = ReadSoFar();

        var reply = await RequestAsync("LOGIN");

        Assert.Equal((1, AuditDecision.Denied), (_channel.Asked, reply.Decision));
        Assert.Equal(_nothing, Since(before));
    }

    [Fact]
    public async Task A_reference_gives_its_sources_field_once_the_person_agrees()
    {
        var before = ReadSoFar();

        var reply = await RequestAsync("LOGIN");

        Assert.Equal((AuditDecision.Granted, "alex"), (reply.Decision, reply.Value));
        Assert.Equal(_nothing, Since(before));
    }

    /// <summary>What an item the agent can't see holds changes nothing it is told, and nothing of it is kept.</summary>
    [Fact]
    public async Task A_hidden_item_with_a_placeholder_answers_as_one_without()
    {
        _rules.Rules = TestRules.Open.Viewing(_exposure);
        var before = ReadSoFar();

        var throughHidden = await RequestAsync("HIDDEN_LOGIN");
        var throughPlain = await RequestAsync("PLAIN_LOGIN");
        var hidden = await RequestAsync("url", "personal/Hidden");
        var plain = await RequestAsync("url", "personal/Plain");

        Assert.Equal(Told(throughPlain), Told(throughHidden));
        Assert.Equal(Told(plain), Told(hidden));
        Assert.Equal(0, _channel.Asked);
        Assert.Equal(_nothing, Since(before));

        static (AuditDecision, AuditMethod, string, string?) Told(CredentialReply reply) => (reply.Decision, reply.Method, reply.Reason, reply.Value);
    }

    [Theory]
    [InlineData("password", false)]
    [InlineData("password", true)]
    [InlineData("API_KEY", false)]
    [InlineData("API_KEY", true)]
    public void The_item_decided_on_is_not_read_once_it_is_renamed_or_moved(string field, bool isMoved)
    {
        var source = new VaultCredentialSource(() => _vault);
        Assert.True(source.TryResolve("api/Stripe", out var name, out _));
        RenameOrMove(isMoved);

        var read = source.TryRead(name, field, ReleaseForm.Value, out var value, out var failure, out _);
        var readFile = source.TryReadAttachment(name, "key.bin", out var file, out var fileFailure);

        using (value)
        using (file)
        {
            Assert.Equal((false, CredentialFailure.NotFound), (read, failure));
            Assert.Equal((false, CredentialFailure.NotFound), (readFile, fileFailure));
        }
    }

    [Theory]
    [InlineData("password", false)]
    [InlineData("password", true)]
    [InlineData("API_KEY", false)]
    [InlineData("API_KEY", true)]
    public async Task An_item_renamed_or_moved_and_saved_while_the_person_decides_gives_nothing(string field, bool isMoved)
    {
        _channel.WhileAsking = () => RenameOrMove(isMoved);

        var reply = await RequestAsync(field);

        Assert.Equal(1, _channel.Asked);
        Assert.NotEqual(AuditDecision.Granted, reply.Decision);
        Assert.Null(reply.Value);
    }

    [Fact]
    public async Task An_item_deleted_while_its_card_is_written_is_never_said_to_hold_a_secret()
    {
        var name = new EntryName("api", "Empty");
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(Token);
        var source = new VaultCredentialSource(() => _vault);

        var changing = Task.Run(
            () =>
            {
                while (!stop.IsCancellationRequested)
                {
                    _vault.AddEntry(new VaultEntry { GroupPath = name.GroupPath, Title = name.Title });
                    _vault.RemoveEntry(name);
                }
            },
            Token);

        try
        {
            for (var i = 0; i < 500; i++)
            {
                Assert.Empty(source.Facts(name).Secrets);
            }
        }
        finally
        {
            await stop.CancelAsync();
            await changing;
        }
    }

    private void RenameOrMove(bool isMoved)
    {
        var outcome = isMoved ? _vault.MoveEntry(_stripe, "elsewhere", out _) : _vault.RenameEntry(_stripe, "Renamed", out _);
        Assert.Equal(isMoved ? OrganizeOutcome.Moved : OrganizeOutcome.Renamed, outcome);
        _vault.Save();
    }

    private async Task<CredentialReply> RequestAsync(string field, string entry = "api/Stripe") => await _handler.RequestAsync(
        new CredentialRequest
        {
            Entry = entry,
            Field = field,
            Reason = "call the service",
            Exposure = _exposure,
            ClientName = ApproverFixture.Agent,
            ClientLabel = ApproverFixture.Agent,
        },
        "conn-1",
        Token);

    private (int WholeReads, List<string> HeldAsText) ReadSoFar() => (_vault.WholeReads.Secrets, ProtectedValuesHeldAsText());

    /// <summary>How many times every password and note was read since, and which protected values the open vault now holds as text, the one asked for among them.</summary>
    private (int WholeReads, string HeldAsText) Since((int WholeReads, List<string> HeldAsText) before) =>
        (_vault.WholeReads.Secrets - before.WholeReads, string.Join(", ", ProtectedValuesHeldAsText().Except(before.HeldAsText)));

    private List<string> ProtectedValuesHeldAsText() => [.. ProtectedStringsHeldAsText(_vault).Select(held => $"{held.Item} {held.Field}")];

    private static List<(string Item, string Field, ProtectedString Value)> ProtectedStringsHeldAsText(Vault vault)
    {
        var sealedText = Field(typeof(ProtectedString), "m_pbUtf8");

        return
        [
            .. from entry in DatabaseOf(vault).RootGroup.GetEntries(true)
               from held in entry.Strings
               where held.Value.IsProtected && sealedText.GetValue(held.Value) is null
               select (entry.Strings.ReadSafe(PwDefs.TitleField), held.Key, held.Value),
        ];
    }

    private static ProtectedStringDictionary StringsOf(Vault vault, EntryName name) =>
        DatabaseOf(vault).RootGroup.GetEntries(true).Single(entry => entry.Strings.ReadSafe(PwDefs.TitleField) == name.Title).Strings;

    private static PwDatabase DatabaseOf(Vault vault) =>
        (PwDatabase)Field(typeof(KeePassInterop), "_database").GetValue(Field(typeof(Vault), "_interop").GetValue(vault))!;

    private static FieldInfo Field(Type type, string name) => type.GetField(name, BindingFlags.NonPublic | BindingFlags.Instance)!;
}
