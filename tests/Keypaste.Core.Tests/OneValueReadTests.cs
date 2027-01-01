using System.Reflection;
using KeePassLib;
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
public sealed class OneValueReadTests : IDisposable
{
    private const string _master = "correct horse battery staple";

    private static readonly EntryName _stripe = new("api", "Stripe");
    private static readonly EntryName _bank = new("api", "Bank");
    private static readonly string[] _exposure = ["api/**"];
    private static readonly (int WholeReads, string HeldAsText) _nothing = (0, string.Empty);

    private readonly string _directory = Directory.CreateTempSubdirectory("keypaste-one-value-").FullName;
    private readonly FakeChannel _channel = new() { Answer = ApprovalAnswer.ApprovedOnce };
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

            vault.AddEntry(new VaultEntry { GroupPath = "elsewhere", Title = "Other", Password = "Other-password" });
            vault.Save();
        }

        // Opened afresh: a value this process wrote is text already.
        _vault = ClaimedVault.Open(path, _master);
        _gate = new ApprovalGate(_channel, new ManualClock(), ApprovalLimits.Default);
        _handler = new ApproverHandler(new VaultCredentialSource(() => _vault), new VaultEntryNameLister(() => _vault), _gate, new FakeAgentRules { Rules = TestRules.Open });
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public void Dispose()
    {
        _gate.Dispose();
        _vault.Dispose();
        Directory.Delete(_directory, recursive: true);
    }

    [Theory]
    [InlineData("password", "Stripe-password", "Stripe Password")]
    [InlineData("notes", "Stripe-notes", "Stripe Notes")]
    [InlineData("API_KEY", "Stripe-key", "Stripe API_KEY")]
    public async Task A_request_for_one_value_reads_no_other_password_or_note(string field, string expected, string asked)
    {
        var before = ReadSoFar();

        var reply = await RequestAsync(field);

        Assert.Equal((AuditDecision.Granted, expected), (reply.Decision, reply.Value));
        Assert.Equal(1, _channel.Asked);
        Assert.Equal(_nothing, Since(before, asked));
    }

    [Fact]
    public async Task Listing_and_finding_names_reads_no_password_or_note()
    {
        var before = ReadSoFar();

        var listed = await _handler.ListAsync(new NamesRequest(_exposure) { ClientLabel = ApproverFixture.Agent }, "conn-1", Token);
        var found = await _handler.FindAsync(new FindRequest(_exposure, "Stripe", null, null, null) { ClientLabel = ApproverFixture.Agent }, "conn-1", Token);

        Assert.Equal(2, listed.Names.Count);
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

    [Theory]
    [InlineData("password", false)]
    [InlineData("password", true)]
    [InlineData("API_KEY", false)]
    [InlineData("API_KEY", true)]
    public async Task An_item_renamed_or_moved_and_saved_while_the_person_decides_gives_nothing(string field, bool isMoved)
    {
        _channel.WhileAsking = () =>
        {
            var outcome = isMoved ? _vault.MoveEntry(_stripe, "elsewhere", out _) : _vault.RenameEntry(_stripe, "Renamed", out _);
            Assert.Equal(isMoved ? OrganizeOutcome.Moved : OrganizeOutcome.Renamed, outcome);
            _vault.Save();
        };

        var reply = await RequestAsync(field);

        Assert.Equal(1, _channel.Asked);
        Assert.NotEqual(AuditDecision.Granted, reply.Decision);
        Assert.Null(reply.Value);
    }

    private async Task<CredentialReply> RequestAsync(string field) => await _handler.RequestAsync(
        new CredentialRequest
        {
            Entry = "api/Stripe",
            Field = field,
            Reason = "call the service",
            Exposure = _exposure,
            ClientName = ApproverFixture.Agent,
            ClientLabel = ApproverFixture.Agent,
        },
        "conn-1",
        Token);

    private (int WholeReads, List<string> HeldAsText) ReadSoFar() => (_vault.WholeReads.Secrets, ProtectedValuesHeldAsText());

    /// <summary>How many times every password and note was read since, and which protected values but the one asked for became text.</summary>
    private (int WholeReads, string HeldAsText) Since((int WholeReads, List<string> HeldAsText) before, string? asked = null) =>
        (_vault.WholeReads.Secrets - before.WholeReads, string.Join(", ", ProtectedValuesHeldAsText().Except(before.HeldAsText).Where(held => held != asked)));

    private List<string> ProtectedValuesHeldAsText()
    {
        var interop = Field(typeof(Vault), "_interop").GetValue(_vault)!;
        var database = (PwDatabase)Field(typeof(KeePassInterop), "_database").GetValue(interop)!;
        var sealedText = Field(typeof(ProtectedString), "m_pbUtf8");

        return
        [
            .. from entry in database.RootGroup.GetEntries(true)
               from held in entry.Strings
               where held.Value.IsProtected && sealedText.GetValue(held.Value) is null
               select $"{entry.Strings.ReadSafe(PwDefs.TitleField)} {held.Key}",
        ];

        static FieldInfo Field(Type type, string name) => type.GetField(name, BindingFlags.NonPublic | BindingFlags.Instance)!;
    }
}
