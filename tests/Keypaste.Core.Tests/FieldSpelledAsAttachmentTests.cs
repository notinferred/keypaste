using Keypaste.Core.Agents;
using Keypaste.Core.Approval;
using Keypaste.Core.Audit;
using Keypaste.Core.Home;
using Keypaste.Core.Ipc;
using Keypaste.Core.Ownership;
using Keypaste.Core.Requests;
using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>
/// An item holding an attachment and a text field spelled <c>attachment:</c> and that attachment's name: an answer given for one never
/// decides the other, with a real vault, the owner's own authority and log, and only the person faked.
/// </summary>
[Trait("Level", "Integration")]
public sealed class FieldSpelledAsAttachmentTests : IDisposable
{
    private const string _agent = "claude-code";
    private const string _file = "notes.txt";
    private const string _field = "attachment:notes.txt";
    private const string _text = "SENTINEL-SPELLED-TEXT";
    private static readonly string _fileValue = Convert.ToBase64String("SENTINEL-SPELLED-FILE"u8);

    private readonly string _directory = Directory.CreateTempSubdirectory("keypaste-spelled-").FullName;
    private readonly ManualClock _clock = new();
    private readonly FakeChannel _channel = new();
    private readonly FakeAgentRules _rules = new();
    private readonly ApprovalGate _gate;
    private readonly Vault _vault;
    private readonly OwnerLog _log;
    private readonly SessionLifetime _lifetime = new("session-one");
    private readonly SessionAuthority _authority;

    public FieldSpelledAsAttachmentTests()
    {
        using (var created = ClaimedVault.Create(VaultPath, EnvStoreTests.MasterPassword))
        {
            foreach (var (title, username) in new[] { ("github", "octocat"), ("Mail", "alice"), ("Mail", "bob") })
            {
                created.AddEntry(new VaultEntry { GroupPath = "work", Title = title, Username = username });
            }

            foreach (var held in created.ReadEntries())
            {
                var item = new EntryName(held.GroupPath, held.Title) { Uuid = held.Uuid };
                Assert.True(created.SetFields(item, [new FieldWrite(_field, _text)]));
                Assert.True(created.AddAttachment(item, _file, new MemoryStream(Convert.FromBase64String(_fileValue)), out _));
            }

            created.Save();
        }

        _vault = ClaimedVault.Open(VaultPath, EnvStoreTests.MasterPassword);
        _log = new OwnerLog(_directory);
        _gate = new ApprovalGate(_channel, _clock, ApprovalLimits.Default);
        _authority = new SessionAuthority(
            VaultIdentity.Of(_directory, VaultPath),
            () => _lifetime,
            new ApproverHandler(new VaultCredentialSource(() => _lifetime.IsLive ? _vault : null, _clock), new VaultEntryNameLister(() => _vault), _gate, _rules),
            () => _log.Log,
            clock: _clock);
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

    [Theory]
    [InlineData(true, AlwaysAllowLasts.UntilLocked)]
    [InlineData(true, AlwaysAllowLasts.UntilRemoved)]
    [InlineData(false, AlwaysAllowLasts.UntilLocked)]
    [InlineData(false, AlwaysAllowLasts.UntilRemoved)]
    public async Task An_Always_allow_for_one_releases_it_unasked_and_the_other_is_asked(bool file, AlwaysAllowLasts lasts)
    {
        _rules.Rules = TestRules.Open with { AlwaysAllowLasts = lasts };
        _channel.Answer = ApprovalAnswer.AlwaysAllowed;
        await RequestAsync("work/github", file);
        _channel.Answer = ApprovalAnswer.Denied;

        var same = await RequestAsync("work/github", file);
        var other = await RequestAsync("work/github", !file);

        Assert.Equal((AuditDecision.Granted, file ? _fileValue : _text), (same.Decision, same.Value));
        Assert.NotEqual(AuditMethod.Prompt, same.Method);
        Assert.Equal((AuditDecision.Denied, AuditMethod.Prompt, null), (other.Decision, other.Method, other.Value));
        Assert.Equal(2, _channel.Asked);
    }

    [Theory]
    [InlineData(true, AlwaysAllowLasts.UntilLocked)]
    [InlineData(true, AlwaysAllowLasts.UntilRemoved)]
    [InlineData(false, AlwaysAllowLasts.UntilLocked)]
    [InlineData(false, AlwaysAllowLasts.UntilRemoved)]
    public async Task An_Always_allow_on_a_pick_for_one_releases_it_of_that_item_unasked_and_the_other_is_asked(bool file, AlwaysAllowLasts lasts)
    {
        _rules.Rules = TestRules.Open with { AlwaysAllowLasts = lasts };
        _channel.Pick = prompt => prompt.Candidates.ToList().FindIndex(candidate => candidate.Username == "bob");
        _channel.Answer = ApprovalAnswer.AlwaysAllowed;
        await RequestAsync("work/Mail", file);
        _channel.Answer = ApprovalAnswer.Denied;

        var bob = TestItems.HandleOf(new EntryName("work", "Mail") { Uuid = _vault.ReadEntries().Single(entry => entry.Username == "bob").Uuid });
        var same = await RequestAsync(bob, file);
        var other = await RequestAsync(bob, !file);

        Assert.Equal((AuditDecision.Granted, file ? _fileValue : _text), (same.Decision, same.Value));
        Assert.Equal((AuditDecision.Denied, null), (other.Decision, other.Value));
        Assert.Equal(2, _channel.Asked);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_refusal_of_one_leaves_the_other_to_be_asked(bool file)
    {
        _channel.Answer = ApprovalAnswer.Denied;
        await RequestAsync("work/github", file);

        var again = await RequestAsync("work/github", file);
        _channel.Answer = ApprovalAnswer.ApprovedOnce;
        var other = await RequestAsync("work/github", !file);

        Assert.Equal(AuditMethod.Cooldown, again.Method);
        Assert.Equal((AuditDecision.Granted, file ? _text : _fileValue), (other.Decision, other.Value));
    }

    /// <summary>A type recorded for the field never decides the attachment, whose type is always a file's.</summary>
    [Fact]
    public async Task A_type_recorded_for_the_field_never_decides_the_attachment()
    {
        _rules.Rules = TestRules.Open.Confirming(new ConfirmedType(_vault.EntryUuid(new EntryName("work", "github"))!, _field, FieldType.PrivateKey));
        _channel.Answer = ApprovalAnswer.ApprovedOnce;

        var field = await RequestAsync("work/github", file: false);
        var file = await RequestAsync("work/github", file: true);

        Assert.Equal((AuditMethod.Blocked, AuditDecision.Granted), (field.Method, file.Decision));
    }

    [Fact]
    public async Task The_prompt_names_which_one_is_asked_for()
    {
        await RequestAsync("work/github", file: true);
        var file = _channel.LastPrompt!.Field;
        await RequestAsync("work/github", file: false);

        Assert.Equal(("attachment notes.txt", "field attachment:notes.txt"), (file, _channel.LastPrompt!.Field));
    }

    private async Task<CredentialReply> RequestAsync(string entry, bool file)
    {
        var connection = $"conn-{Guid.NewGuid():N}";
        var attached = await _authority.AttachAsync(new AttachRequest(VaultPath) { Client = new AttachClient("Claude Code", "2.1.0", _agent) }, connection, Token);
        Assert.True(attached.Attached, attached.Reason);

        return await _authority.RequestAsync(
            new CredentialRequest
            {
                Entry = entry,
                Field = file ? CredentialFields.Attachment : _field,
                Attachment = file ? _file : null,
                Reason = "deploy the app",
                Exposure = ["**"],
                ClientName = "Claude Code",
                ClientLabel = _agent,
                Vault = VaultPath,
                Session = attached.Session!,
            },
            connection,
            Token);
    }
}
