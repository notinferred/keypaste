using Keypaste.Core.Approval;
using Keypaste.Core.Home;
using Keypaste.Core.Ownership;
using Keypaste.Messages.Ipc;
using Keypaste.Messages.Requests;
using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>An address that fills in its item's password is decided for the password too, on every path a value leaves by.</summary>
[Trait("Level", "Integration")]
public sealed class FilledInFieldTests : IDisposable
{
    private const string _password = "SENTINEL-FILLED-PASSWORD-2f7a";
    private static readonly EntryName _database = new("env/shop", "database");
    private static readonly EntryName _link = new("env/shop", "link");
    private readonly string _directory = Directory.CreateTempSubdirectory("keypaste-filled-").FullName;
    private readonly ApproverFixture _fixture = new();
    private readonly SessionLifetime _lifetime = new("test-session");
    private readonly OwnerLog _log;
    private readonly Vault _vault;
    private readonly SessionAuthority _authority;

    public FilledInFieldTests()
    {
        _vault = ClaimedVault.Create(Path.Combine(_directory, "vault.kdbx"), "invented vault password", _fixture.Clock);
        _vault.AddEntry(new VaultEntry { GroupPath = _database.GroupPath, Title = _database.Title, Username = "app", Password = _password });
        _vault.SetFields(_database, [new FieldWrite("INNER", "{USERNAME}:{PASSWORD}", Protect: true), new FieldWrite("DATABASE_URL", "postgres://{S:INNER}@db.example/app", Protect: true), new FieldWrite("REGION", "eu", Protect: true)]);
        _vault.AddTag(_database, "env:shop:dev");
        _vault.AddEntry(new VaultEntry { GroupPath = _link.GroupPath, Title = _link.Title });
        _vault.SetFields(_link, [new FieldWrite("LINKED_URL", FieldReferences.To(_database with { Uuid = _vault.EntryUuid(_database) }, "DATABASE_URL"), Protect: true)]);
        _vault.AddTag(_link, "env:shop:dev");
        _vault.Save();
        _log = new OwnerLog(_directory);
        _fixture.Channel.Answer = ApprovalAnswer.ApprovedOnce;
        var handler = new ApproverHandler(new VaultCredentialSource(() => _vault, _fixture.Clock), new VaultEntryNameLister(() => _vault), _fixture.Gate, _fixture.Rules);
        _authority = new SessionAuthority(VaultIdentity.Of(_directory, _vault.Path), () => _lifetime, handler, () => _log.Log, new SessionEnvironments(_fixture.Gate, _ => _vault, _fixture.Clock), clock: _fixture.Clock);
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public void Dispose()
    {
        _lifetime.Dispose();
        _vault.Dispose();
        _log.Dispose();
        _fixture.Dispose();
        Directory.Delete(_directory, recursive: true);
    }

    /// <summary>Everything goes unasked, and what is set for the password alone decides the address: asked, refused and named to nobody, or given.</summary>
    [Theory]
    [InlineData("read", AccessRule.Ask)]
    [InlineData("read", AccessRule.Block)]
    [InlineData("read", AccessRule.Allow)]
    [InlineData("run", AccessRule.Ask)]
    [InlineData("run", AccessRule.Block)]
    [InlineData("run", AccessRule.Allow)]
    [InlineData("environment", AccessRule.Ask)]
    [InlineData("environment", AccessRule.Block)]
    [InlineData("reference", AccessRule.Ask)]
    [InlineData("reference", AccessRule.Block)]
    public async Task What_is_set_for_the_password_decides_the_address(string way, AccessRule answer)
    {
        var open = TestRules.Open with { Sentences = AccessSentences.Defaults.Reading().Shown() };
        _fixture.Rules.Rules = open.Saying(AccessActions.Read | AccessActions.Commands, AccessRule.Allow)
            .SayingIn(_vault, AccessActions.Read | AccessActions.Use, answer, new AccessPlace { Item = _vault.EntryUuid(_database), Field = RequestSubject.OfField("password") });
        var attached = await _authority.AttachAsync(new AttachRequest(_vault.Path) { Client = ApproverFixture.Client }, "connection", Token);
        Assert.True(attached.Attached, attached.Reason);

        var (given, method) = way switch
        {
            "read" => await ReadAsync(attached.Session!),
            "run" => await RunAsync(attached.Session!, ["DATABASE_URL"]),
            "environment" => await RunAsync(attached.Session!, null),
            _ => await RunAsync(attached.Session!, ["LINKED_URL"]),
        };

        Assert.Equal(answer == AccessRule.Ask ? 1 : 0, _fixture.Channel.Asked);
        Assert.Equal(answer != AccessRule.Block, given.Contains(_password, StringComparison.Ordinal));
        Assert.Equal(answer switch { AccessRule.Ask => AuditMethod.Prompt, AccessRule.Allow => AuditMethod.Allowed, _ => way == "environment" ? AuditMethod.Allowed : method }, method);

        if (answer == AccessRule.Block && way != "environment")
        {
            Assert.DoesNotContain(method, new[] { AuditMethod.Allowed, AuditMethod.Prompt });
            Assert.Contains("which this value fills in", _log.Text(), StringComparison.Ordinal);
        }
    }

    private async Task<(string Given, AuditMethod Method)> ReadAsync(string session)
    {
        var reply = await _authority.RequestAsync(
            new CredentialRequest { Entry = TestItems.HandleIn(_vault, _database), Field = "DATABASE_URL", Reason = "check", Exposure = ["**"], ClientName = "a tool", ClientLabel = ApproverFixture.Agent, Vault = _vault.Path, Session = session }, "connection", Token);
        return (reply.Value ?? string.Empty, reply.Method);
    }

    private async Task<(string Given, AuditMethod Method)> RunAsync(string session, IReadOnlyList<string>? keys)
    {
        var reply = await _authority.ReleaseRunAsync(
            new RunRequest { Program = Path.Combine(_directory, "build"), Command = ["build"], Directory = _directory, Project = "shop", Profile = "dev", Keys = keys, Reason = "check", Exposure = ["**"], ClientName = "a tool", ClientLabel = ApproverFixture.Agent, Vault = _vault.Path, Session = session }, "connection", Token);
        return (string.Join('\n', reply.Set.Variables.Select(variable => variable.Value)), reply.Method);
    }
}
