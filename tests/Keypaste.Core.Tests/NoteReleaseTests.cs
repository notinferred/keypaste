using Keypaste.Core.Agents;
using Keypaste.Core.Approval;
using Keypaste.Core.Audit;
using Keypaste.Core.Online;
using Keypaste.Core.Requests;
using Keypaste.Core.Upgrades;
using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>What an agent and a share get from a note, an item's own or a custom one, is fixed by its type: neither the file's protection of it nor a type keypaste only guessed changes any of it.</summary>
[Trait("Level", "Integration")]
public sealed class NoteReleaseTests : IDisposable
{
    private const string _master = "correct horse battery staple";
    private const string _custom = "Meeting notes";
    private const string _own = "own first line\nown second line";
    private const string _value = "custom first line\ncustom second line";

    private static readonly EntryName _item = new("work", "stripe");
    private static readonly EntryName _router = new("home", "Router");

    private readonly string _directory = Directory.CreateTempSubdirectory("keypaste-note-release-").FullName;

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    [Theory]
    [InlineData(false, false, false)]
    [InlineData(false, true, false)]
    [InlineData(true, false, false)]
    [InlineData(true, true, false)]
    [InlineData(false, true, true)]
    [InlineData(true, true, true)]
    public async Task An_agent_is_asked_for_a_note_and_given_it_whole_protected_or_guessed(bool isProtected, bool savedSince, bool isGuessed)
    {
        using var vault = Seeded(isProtected, savedSince, isGuessed);

        foreach (var (field, value) in new[] { ("notes", _own), (_custom, _value) })
        {
            Assert.Equal((AuditDecision.Granted, AuditMethod.Prompt, value, 1), await AskAsync(vault, _item, field, AgentRules.Defaults));
            Assert.Equal((AuditDecision.Granted, AuditMethod.Allowed, value, 0), await AskAsync(vault, _item, field, AgentRules.Defaults.Allowing(FieldType.Note)));
            Assert.Equal((AuditDecision.Granted, AuditMethod.Prompt, value, 1), await AskAsync(vault, _item, field, AgentRules.Defaults.Allowing(FieldType.Text)));
        }
    }

    [Theory]
    [InlineData(false, false, false)]
    [InlineData(false, true, false)]
    [InlineData(true, false, false)]
    [InlineData(true, true, false)]
    [InlineData(false, true, true)]
    [InlineData(true, true, true)]
    public async Task A_share_carries_a_note_as_a_note_protected_or_guessed(bool isProtected, bool savedSince, bool isGuessed)
    {
        using var vault = Seeded(isProtected, savedSince, isGuessed);

        Assert.Equal(
            [new ShareField("username", "sam", FieldType.Text), new ShareField("password", "p", FieldType.Secret), new ShareField("notes", _own, FieldType.Note), new ShareField(_custom, _value, FieldType.Note)],
            await SharedAsync(vault, _item));
    }

    /// <summary>Notes keypaste 1.0.2 masked, and one it showed, once the upgrade has typed them.</summary>
    [Fact]
    public async Task An_agent_and_a_share_get_a_note_102_masked_as_they_get_one_it_showed()
    {
        using var vault = ClaimedVault.Open(UpgradeFixture.CopyNotes(_directory), UpgradeFixture.Password);
        Assert.NotNull(VaultUpgrade.Run(vault));
        var shared = await SharedAsync(vault, _router);

        foreach (var field in new[] { "Recovery", "Steps", "Plan" })
        {
            var value = vault.ReadField(_router, field)!;
            Assert.Equal((AuditDecision.Granted, AuditMethod.Prompt, value, 1), await AskAsync(vault, _router, field, AgentRules.Defaults));
            Assert.Contains(new ShareField(field, value, FieldType.Note), shared);
        }
    }

    private static async Task<(AuditDecision, AuditMethod, string?, int)> AskAsync(Vault vault, EntryName item, string field, AgentRules rules)
    {
        FakeChannel channel = new() { Answer = ApprovalAnswer.ApprovedOnce };
        using ApprovalGate gate = new(channel, new ManualClock(), ApprovalLimits.Default);
        ApproverHandler handler = new(new VaultCredentialSource(() => vault), new VaultEntryNameLister(() => vault), gate, new FakeAgentRules { Rules = rules });

        var reply = await handler.RequestAsync(new CredentialRequest
        {
            Entry = $"{item.GroupPath}/{item.Title}",
            Field = field,
            Reason = "read the notes",
            Exposure = ["**"],
            ClientName = "claude-code",
            ClientLabel = "claude-code",
        }, "conn-1", Token);

        return (reply.Decision, reply.Method, reply.Value, channel.Asked);
    }

    private static async Task<IReadOnlyList<ShareField>> SharedAsync(Vault vault, EntryName item)
    {
        using ShareFixture fixture = new();
        var outcome = await fixture.Service().CreateAsync(vault, ShareFixture.Request(item, ShareContents.WholeWord), Token);
        Assert.True(outcome.Ok, outcome.Message);
        Assert.True(ShareAddress.TryRead(outcome.Link!, out var address));
        return (await new ShareOpener(new ShareClient(fixture.Server, ShareEndpoint.Default)).OpenAsync(address, ReadOnlyMemory<char>.Empty, null, Token)).Payload!.Fields;
    }

    /// <summary>An item with both notes, each protected by the file or not, read as it arrived or after a keypaste save.</summary>
    private Vault Seeded(bool isProtected, bool savedSince, bool isGuessed)
    {
        var path = Path.Combine(_directory, "vault.kdbx");

        using (var vault = ClaimedVault.Create(path, _master))
        {
            vault.AddEntry(new VaultEntry { GroupPath = _item.GroupPath, Title = _item.Title, Username = "sam", Password = "p", Notes = _own });
            Assert.True(vault.SetFields(_item, [new FieldWrite(_custom, _value, Protect: isProtected, Type: FieldType.Note, TypeGuessed: isGuessed)]));
            vault.Save();
        }

        if (isProtected)
        {
            ForeignEdit.ProtectNotes(path, _master);
        }

        var opened = ClaimedVault.Open(path, _master);
        Assert.Equal((isProtected, isProtected), (opened.NotesField(_item)!.IsProtected, opened.Fields(_item)!.Single().IsProtected));

        if (savedSince)
        {
            opened.AddEntry(new VaultEntry { GroupPath = "work", Title = "other" });
            opened.Save();
        }

        return opened;
    }
}
