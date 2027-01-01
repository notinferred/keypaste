using Keypaste.Core.Agents;
using Keypaste.Core.Approval;
using Keypaste.Core.Home;
using Keypaste.Core.Launch;
using Keypaste.Core.Ownership;
using Keypaste.Messages.Ipc;
using Keypaste.Messages.Requests;
using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>
/// An agent's run over a real pipe: the owner releases the variables only to a connection of
/// its current session, only when this computer turns run on for the agent, only within what its bridge
/// can see and with no field in a Blocked category, after the person approves the exact program, command,
/// directory and names, every time.
/// </summary>
[Trait("Level", "Integration")]
public sealed class SessionAuthorityRunTests : IDisposable
{
    private const string _database = "postgres://app:SENTINEL-RUN-DB@db/app";
    private const string _stripe = "sk_live_SENTINEL_RUN_STRIPE";
    private const string _prod = "SENTINEL-RUN-PROD";
    private const string _github = "SENTINEL-RUN-GITHUB";
    private const string _label = "claude-code";
    private static readonly EntryName _deploy = new("env/acme-files", "deploy");
    private static readonly byte[] _deployKey = "SENTINEL-RUN-FILE"u8.ToArray();
    private static readonly TimeSpan _wait = TimeSpan.FromSeconds(10);

    private readonly string _directory = Directory.CreateTempSubdirectory("keypaste-authority-run-").FullName;
    private readonly ApproverFixture _fixture = new();
    private Vault _vault;
    private readonly List<string> _narration = [];
    private readonly OwnerLog _log;
    private SessionLifetime? _lifetime = new("session-one");

    public SessionAuthorityRunTests()
    {
        using (var created = ClaimedVault.Create(VaultPath, EnvStoreTests.MasterPassword))
        {
            ProjectVariables.Set(created, "acme-api", "DATABASE_URL", _database);
            ProjectVariables.Set(created, "acme-api", "STRIPE_SECRET_KEY", _stripe);
            ProjectVariables.Set(created, "acme-api", "prod", "DATABASE_URL", _prod);
            ProjectVariables.Set(created, "hijack", "PATH", "/tmp/evil");
            ProjectVariables.Set(created, "billing", "TOKEN", "billing-token");
            created.AddEntry(new VaultEntry { GroupPath = "personal", Title = "github", Username = _github, Password = "gh-password" });
            created.AddEntry(new VaultEntry { GroupPath = ".keypaste/tokens", Title = "t1", Password = "verifier" });
            created.AddEntry(new VaultEntry { GroupPath = _deploy.GroupPath, Title = _deploy.Title });
            Assert.True(created.AddAttachment(_deploy, "DEPLOY_KEY", new MemoryStream(_deployKey), out _));
            Assert.True(created.AddTag(_deploy, "env:acme-files"));

            foreach (var i in Enumerable.Range(0, 33))
            {
                ProjectVariables.Set(created, "big", $"KEY_{i}", $"v{i}");
                ProjectVariables.Set(created, "outside-big", $"KEY_{i}", $"v{i}");
            }

            // An entry each, so the run names thirty paths longer together than an agent's run line may name.
            foreach (var i in Enumerable.Range(0, 30))
            {
                var wide = new EntryName("env/wide", $"KEY_{i}_" + new string('W', 120));
                created.AddEntry(new VaultEntry { GroupPath = wide.GroupPath, Title = wide.Title });
                Assert.True(created.SetFields(wide, [new FieldWrite(wide.Title, $"w{i}")]));
                Assert.True(created.AddTag(wide, "env:wide"));
            }

            created.Save();
        }

        _vault = ClaimedVault.Open(VaultPath, EnvStoreTests.MasterPassword);
        _log = new OwnerLog(_directory);
        _fixture.Rules.Rules = Runs;
    }

    /// <summary>The rules the test's agent is held to: every use asked, and part of the vault in view.</summary>
    private static AgentRules Runs { get; } = TestRules.Open.Viewing("env/acme-api/**", "env/acme-files/**", "env/big/**", "env/hijack/**", "env/wide/**", "personal/**", ".keypaste/**");

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private string VaultPath => Path.Combine(_directory, "vault.kdbx");

    private static string Program => OperatingSystem.IsWindows() ? @"C:\tools\npm.exe" : "/usr/bin/npm";

    public void Dispose()
    {
        _lifetime?.Dispose();
        _log.Dispose();
        _vault.Dispose();
        _fixture.Dispose();
        Directory.Delete(_directory, recursive: true);
    }

    private RunRequest Run(string session = "session-one", string project = "acme-api", IReadOnlyList<string>? command = null) => new()
    {
        Program = Program,
        Command = command ?? ["npm", "run", "migrate"],
        Directory = _directory,
        Project = project,
        Reason = "run the pending migration",
        Exposure = ["**"],
        ClientName = "claude-code-cli",
        ClientVersion = "1.0",
        ClientLabel = _label,
        Vault = VaultPath,
        Session = session,
    };

    private RunRequest References(params (string Name, string Reference)[] pairs) =>
        Run() with { Project = null, References = [.. pairs.Select(pair => new RunReference(pair.Name, pair.Reference))] };

    private async Task<ApproverClient> AttachedAsync(ServedOwner owner, string? label = _label)
    {
        var client = await ApproverClient.TryConnectAsync(owner.PipeName, _wait, Token);
        Assert.NotNull(client);
        Assert.True((await client.AttachAsync(new AttachRequest(VaultPath) { Client = new AttachClient("claude-code-cli", "1.0", label) }, Token))?.Attached);
        return client;
    }

    private static void AssertNothingReleased(RunReply? reply)
    {
        Assert.NotNull(reply);
        Assert.NotEqual(EnvOutcome.Resolved, reply.Set.Outcome);
        Assert.Empty(reply.Set.Variables);
    }

    [Fact]
    public async Task AnApprovedRun_ReleasesTheSet_AndNamesItsEntries()
    {
        _fixture.Channel.Answer = ApprovalAnswer.ApprovedOnce;
        await using var owner = StartOwner();
        await using var client = await AttachedAsync(owner);

        var reply = await client.ReleaseRunAsync(Run(), Token);

        Assert.NotNull(reply);
        Assert.Equal(EnvOutcome.Resolved, reply.Set.Outcome);
        Assert.Equal([new EnvVariable("DATABASE_URL", _database), new EnvVariable("STRIPE_SECRET_KEY", _stripe)], reply.Set.Variables);
        Assert.Equal(["env/acme-api/variables"], reply.Entries);
        Assert.Equal(AuditMethod.Prompt, reply.Method);
        Assert.Equal("session-one", reply.Session);
    }

    /// <summary>An agent's run gets a File variable marked to be served, asked by the rule for files, and none under a Block for files.</summary>
    [Fact]
    public async Task AFileVariable_IsReleasedMarkedAsAFile_AndNotUnderABlockForFiles()
    {
        _fixture.Channel.Answer = ApprovalAnswer.ApprovedOnce;
        await using var owner = StartOwner();
        await using var client = await AttachedAsync(owner);

        var asked = await client.ReleaseRunAsync(Run(project: "acme-files"), Token);
        _fixture.Rules.Rules = Runs.Saying(FieldType.File, AccessRule.Block);
        var blocked = await client.ReleaseRunAsync(Run(project: "acme-files"), Token);

        Assert.NotNull(asked);
        Assert.Equal(EnvOutcome.Resolved, asked.Set.Outcome);
        var file = Assert.Single(asked.Set.Variables);
        Assert.Equal(("DEPLOY_KEY", true), (file.Key, file.IsFile));
        Assert.Equal(_deployKey, Convert.FromBase64String(file.Value));
        AssertNothingReleased(blocked);
        Assert.Equal(AuditMethod.OutOfScope, blocked!.Method);
        Assert.Equal(1, _fixture.Channel.Asked);
    }

    /// <summary>A Never on one of two items of one name holds for its File variable, also where the rest of the environment is used without asking.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ANeverOnAnItemThatSharesItsName_HoldsForItsFileVariable(bool isShared)
    {
        var id = _vault.EntryUuid(_deploy)!;
        _fixture.Rules.Rules = Runs.Saying(AccessActions.Commands, AccessRule.Allow).SayingIn(_vault, AccessActions.Commands, AccessRule.Block, new AccessPlace { Item = id }, _label);

        if (isShared)
        {
            _vault.AddEntry(new VaultEntry { GroupPath = _deploy.GroupPath, Title = _deploy.Title });
            _vault.Save();
        }

        await using var owner = StartOwner();
        await using var client = await AttachedAsync(owner);

        var reply = await client.ReleaseRunAsync(Run(project: "acme-files"), Token);

        AssertNothingReleased(reply);
        Assert.Equal((AuditMethod.OutOfScope, 0), (reply!.Method, _fixture.Channel.Asked));
    }

    /// <summary>The same for a variable, whether the run names it or takes the whole environment.</summary>
    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task ANeverOnAnItemThatSharesItsName_HoldsForItsVariable(bool isShared, bool isNamed)
    {
        EntryName twin = new("env/acme-files", "twin");
        _vault.CreateEntry(new VaultEntry { GroupPath = twin.GroupPath, Title = twin.Title }, [new FieldWrite("REGION", "eu", Protect: false, FieldType.Text)], ["env:twins"]);
        var id = _vault.EntryUuid(twin)!;

        if (isShared)
        {
            _vault.AddEntry(new VaultEntry { GroupPath = twin.GroupPath, Title = twin.Title });
        }

        _vault.Save();
        _fixture.Rules.Rules = Runs.Saying(AccessActions.Commands, AccessRule.Allow).SayingIn(_vault, AccessActions.Commands, AccessRule.Block, new AccessPlace { Item = id }, _label);
        await using var owner = StartOwner();
        await using var client = await AttachedAsync(owner);

        var reply = await client.ReleaseRunAsync(isNamed ? Run(project: "twins") with { Keys = ["REGION"] } : Run(project: "twins"), Token);

        AssertNothingReleased(reply);
        Assert.Equal((AuditMethod.OutOfScope, 0), (reply!.Method, _fixture.Channel.Asked));
    }

    /// <summary>A whole environment runs without its private key, which the person and the agent are told by name; the key named alone is refused.</summary>
    [Fact]
    public async Task AWholeEnvironment_RunsWithoutItsPrivateKey_AndNamesIt()
    {
        const string key = "SENTINEL-RUN-PRIVATE-KEY";
        _vault.CreateEntry(
            new VaultEntry { GroupPath = "env/acme-files", Title = "signing" },
            [new FieldWrite("SIGNING_KEY", key, Protect: true, FieldType.PrivateKey), new FieldWrite("REGION", "eu", Protect: false, FieldType.Text)],
            ["env:signed"]);
        _vault.Save();
        _fixture.Channel.Answer = ApprovalAnswer.ApprovedOnce;
        await using var owner = StartOwner();
        await using var client = await AttachedAsync(owner);

        var whole = await client.ReleaseRunAsync(Run(project: "signed"), Token);
        var named = await client.ReleaseRunAsync(Run(project: "signed") with { Keys = ["SIGNING_KEY"] }, Token);
        _fixture.Rules.Rules = TestRules.Open.Viewing("personal/**");
        var hidden = await client.ReleaseRunAsync(Run(project: "signed"), Token);

        Assert.Equal([new EnvVariable("REGION", "eu")], whole!.Set.Variables);
        Assert.Equal(["SIGNING_KEY"], whole.LeftOut);
        Assert.Contains("without SIGNING_KEY", whole.Reason, StringComparison.Ordinal);
        Assert.Equal(["REGION"], _fixture.Channel.LastAsk!.Keys.Select(key => key.Name));
        AssertNothingReleased(named);
        Assert.Equal(NothingGiven.Method, named!.Method);
        AssertNothingReleased(hidden);
        Assert.Empty(hidden!.LeftOut);
        Assert.DoesNotContain("SIGNING_KEY", hidden.Reason, StringComparison.Ordinal);
        Assert.Equal(1, _fixture.Channel.Asked);
    }

    /// <summary>
    /// A blocked key beside an allowed one that differs only in case is refused whole and unasked, as any set of such names is: Windows
    /// holds one variable for both, so a command run without the one would lack the other too.
    /// </summary>
    [Fact]
    public async Task AWholeEnvironment_WhosePrivateKeyDiffersFromAnotherOnlyInCase_IsRefusedUnasked()
    {
        _vault.CreateEntry(
            new VaultEntry { GroupPath = "env/acme-files", Title = "signing" },
            [new FieldWrite("SIGNING_KEY", "SENTINEL-RUN-PRIVATE-KEY", Protect: true, FieldType.PrivateKey)],
            ["env:signed"]);
        _vault.CreateEntry(
            new VaultEntry { GroupPath = "env/acme-files", Title = "signing_key" },
            [new FieldWrite("signing_key", "public-half", Protect: false, FieldType.Text)],
            ["env:signed"]);
        _vault.Save();
        _fixture.Channel.Answer = ApprovalAnswer.ApprovedOnce;
        await using var owner = StartOwner();
        await using var client = await AttachedAsync(owner);

        var reply = await client.ReleaseRunAsync(Run(project: "signed"), Token);

        AssertNothingReleased(reply);
        Assert.Equal(NothingGiven.Method, reply!.Method);
        Assert.Empty(reply.LeftOut);
        Assert.Equal(0, _fixture.Channel.Asked);
    }

    /// <summary>An expired variable is used once the person has seen when it expired, and the agent is told, whichever way the run names it.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AnExpiredVariable_IsUsedOnceThePersonHasSeenItsDate(bool byReference)
    {
        var expired = _fixture.Clock.GetUtcNow().AddDays(-3);
        _vault.CreateEntry(
            new VaultEntry { GroupPath = "env/acme-files", Title = "old" },
            [new FieldWrite("OLD_KEY", "SENTINEL-RUN-OLD", Protect: true, FieldType.Secret)],
            ["env:aging"]);
        _vault.SetExpiryUnchecked(new EntryName("env/acme-files", "old"), expired);
        _vault.Save();
        _fixture.Channel.Answer = ApprovalAnswer.ApprovedOnce;
        await using var owner = StartOwner();
        await using var client = await AttachedAsync(owner);

        var reply = await client.ReleaseRunAsync(byReference ? References(("OLD_KEY", "kp://aging/dev/OLD_KEY")) : Run(project: "aging"), Token);

        Assert.Equal([new EnvVariable("OLD_KEY", "SENTINEL-RUN-OLD")], reply!.Set.Variables);
        Assert.Equal(["OLD_KEY"], reply.Expired);
        Assert.Equal(expired.ToUnixTimeSeconds(), Assert.Single(_fixture.Channel.LastAsk!.Keys).Expires?.ToUnixTimeSeconds());
    }

    /// <summary>A text variable called <c>attachment</c> or <c>totp</c> is decided by its own type, not by what an agent's request means by the word.</summary>
    [Theory]
    [InlineData(CredentialFields.Attachment, FieldType.File)]
    [InlineData(CredentialFields.Totp, FieldType.OneTimeCode)]
    public async Task ATextVariableNamedLikeARequestWord_IsDecidedByItsOwnType(string word, FieldType meant)
    {
        const string text = "SENTINEL-RUN-NAMED-TEXT";
        _vault.CreateEntry(
            new VaultEntry { GroupPath = "env/acme-files", Title = word },
            [new FieldWrite(word, text, Protect: true, FieldType.Secret)],
            ["env:words"]);
        _vault.Save();
        _fixture.Channel.Answer = ApprovalAnswer.ApprovedOnce;
        await using var owner = StartOwner();
        await using var client = await AttachedAsync(owner);

        _fixture.Rules.Rules = Runs.Saying(meant, AccessRule.Block);
        var released = await client.ReleaseRunAsync(Run(project: "words"), Token);
        _fixture.Rules.Rules = Runs.Saying(FieldType.Secret, AccessRule.Block);
        var blocked = await client.ReleaseRunAsync(Run(project: "words"), Token);

        Assert.Equal([new EnvVariable(word, text)], released!.Set.Variables);
        AssertNothingReleased(blocked);
        Assert.Equal(AuditMethod.OutOfScope, blocked!.Method);
    }

    /// <summary>An answer remembered for an item's current code decides the code alone, never a text variable called <c>totp</c>.</summary>
    [Fact]
    public async Task AnAnswerForTheCode_NeverCoversATextVariableCalledTotp()
    {
        const string text = "SENTINEL-RUN-TOTP-TEXT";
        var item = new EntryName("env/acme-files", CredentialFields.Totp);
        _vault.CreateEntry(new VaultEntry { GroupPath = item.GroupPath, Title = item.Title }, [new FieldWrite(item.Title, text, Protect: true, FieldType.Secret)], ["env:words"]);
        _vault.Save();
        _fixture.Channel.Answer = ApprovalAnswer.ApprovedOnce;
        await using var owner = StartOwner();
        await using var client = await AttachedAsync(owner);
        AgentRules Answered(AgentRules rules, AccessRule rule) => rules.SayingIn(_vault, AccessActions.Commands, rule, new AccessPlace { Item = _vault.EntryUuid(item)!, Field = CredentialFields.Totp }, _label, FieldType.OneTimeCode);

        _fixture.Rules.Rules = Answered(Runs.Saying(FieldType.Secret, AccessRule.Block), AccessRule.Allow);
        var blocked = await client.ReleaseRunAsync(Run(project: "words"), Token);
        _fixture.Rules.Rules = Answered(Runs, AccessRule.Block);
        var released = await client.ReleaseRunAsync(Run(project: "words"), Token);

        AssertNothingReleased(blocked);
        Assert.Equal(AuditMethod.OutOfScope, blocked!.Method);
        Assert.Equal([new EnvVariable(CredentialFields.Totp, text)], released!.Set.Variables);
    }

    [Fact]
    public async Task ATaggedField_IsNamedByItsEntryAndField()
    {
        var stripe = new EntryName("personal", "stripe");
        _vault.AddEntry(new VaultEntry { GroupPath = "personal", Title = "stripe", Password = "stripe-login" });
        Assert.True(_vault.SetFields(stripe, [new FieldWrite("STRIPE_WEBHOOK", "webhook-sentinel")]));
        Assert.True(_vault.AddTag(stripe, "env:acme-api"));
        Assert.True(_vault.AddTag(stripe, "env:acme-api:prod"));
        _vault.Save();

        _fixture.Channel.Answer = ApprovalAnswer.ApprovedOnce;
        await using var owner = StartOwner();
        await using var client = await AttachedAsync(owner);

        var reply = await client.ReleaseRunAsync(Run(), Token);

        Assert.NotNull(reply);
        Assert.Equal(EnvOutcome.Resolved, reply.Set.Outcome);
        Assert.Equal(["DATABASE_URL", "STRIPE_SECRET_KEY", "STRIPE_WEBHOOK"], reply.Set.Variables.Select(variable => variable.Key));
        Assert.Equal(["env/acme-api/variables", "personal/stripe"], reply.Entries);

        var tagged = _fixture.Channel.LastAsk!.Keys[2];
        Assert.Equal(("STRIPE_WEBHOOK", "personal", "stripe", RequestSubject.OfField("STRIPE_WEBHOOK")), (tagged.Name, tagged.Where, tagged.Title, tagged.Field));
        Assert.Equal("prod", Assert.Single(tagged.Elsewhere).Environment);
    }

    [Fact]
    public async Task TheQuestion_CarriesAgentCommandFolderEnvironmentKeysAndReason()
    {
        _fixture.Channel.Answer = ApprovalAnswer.Denied;
        await using var owner = StartOwner();
        await using var client = await AttachedAsync(owner);

        await client.ReleaseRunAsync(Run(command: ["npm", "run", "migrate --to staging"]), Token);

        var asked = _fixture.Channel.LastAsk!;
        Assert.Equal((AskedFor.Command, _label), (asked.For, asked.Agent));
        Assert.Equal("npm run \"migrate --to staging\"", asked.What);
        Assert.Equal(HomeFolder.Shorten(_directory), asked.Folder);
        Assert.Equal(("acme-api", "dev"), (asked.In!.Project, asked.In.Environment));
        Assert.Equal([("DATABASE_URL", "variables"), ("STRIPE_SECRET_KEY", "variables")], asked.Keys.Select(key => (key.Name, key.Title)));
        Assert.Equal("run the pending migration", asked.Reason);
        Assert.DoesNotContain(_database, asked.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task AllowOnce_StoresNothing()
    {
        _fixture.Channel.Answer = ApprovalAnswer.ApprovedOnce;
        await using var owner = StartOwner();
        await using var client = await AttachedAsync(owner);

        await client.ReleaseRunAsync(Run(), Token);
        await client.ReleaseRunAsync(Run(), Token);

        Assert.Equal(2, _fixture.Channel.Asked);
    }

    [Fact]
    public async Task AProductionProfile_IsAskedEveryTime()
    {
        _fixture.Channel.Answer = ApprovalAnswer.ApprovedOnce;
        await using var owner = StartOwner();
        await using var client = await AttachedAsync(owner);

        var first = await client.ReleaseRunAsync(Run() with { Profile = "prod" }, Token);
        var second = await client.ReleaseRunAsync(Run() with { Profile = "prod" }, Token);

        Assert.Equal(_prod, first!.Set.Variables.Single().Value);
        Assert.Equal(EnvOutcome.Resolved, second!.Set.Outcome);
        Assert.Equal(2, _fixture.Channel.Asked);
    }

    [Fact]
    public async Task AReferenceIntoAProductionProfile_IsAsked()
    {
        _fixture.Channel.Answer = ApprovalAnswer.ApprovedOnce;
        await using var owner = StartOwner();
        await using var client = await AttachedAsync(owner);

        var reply = await client.ReleaseRunAsync(References(("DB", "kp://acme-api/prod/DATABASE_URL"), ("GH", "kp:///personal/github#username")), Token);

        Assert.Equal([new EnvVariable("DB", _prod), new EnvVariable("GH", _github)], reply!.Set.Variables);
        Assert.Equal(["env/acme-api/variables prod", "personal/github"], reply.Entries);
    }

    [Fact]
    public async Task AReferenceToAnEntryTaggedIntoProduction_IsAsked()
    {
        Assert.True(_vault.AddTag(new EntryName("personal", "github"), "env:acme-api:prod"));
        _vault.Save();
        _fixture.Channel.Answer = ApprovalAnswer.ApprovedOnce;
        await using var owner = StartOwner();
        await using var client = await AttachedAsync(owner);

        var reply = await client.ReleaseRunAsync(References(("GH", "kp:///personal/github#username")), Token);

        Assert.Equal([new EnvVariable("GH", _github)], reply!.Set.Variables);
    }

    [Fact]
    public async Task AnEntryOutsideTheExposure_IsRefusedUnasked()
    {
        _fixture.Channel.Answer = ApprovalAnswer.ApprovedOnce;
        await using var owner = StartOwner();
        await using var client = await AttachedAsync(owner);

        List<RunReply?> replies =
        [
            await client.ReleaseRunAsync(Run(project: "billing"), Token),
            await client.ReleaseRunAsync(References(("T", "kp://billing/dev/TOKEN")), Token),
        ];
        _fixture.Rules.Rules = TestRules.Open.Viewing("env/acme-api/variables prod");
        replies.Add(await client.ReleaseRunAsync(Run(), Token));

        foreach (var reply in replies)
        {
            AssertNothingReleased(reply);
            Assert.Equal(AuditMethod.OutOfScope, reply!.Method);
        }

        Assert.Equal(0, _fixture.Channel.Asked);
    }

    /// <summary>
    /// Under the default, a project runs whatever group its tagged entries sit in, and a
    /// reference to a tagged entry's password is refused unasked.
    /// </summary>
    [Fact]
    public async Task UnderTheDefault_ATaggedProjectRunsFromAnyGroup_AndATaggedEntrysPasswordDoesNot()
    {
        var sentry = new EntryName("services", "Sentry");
        _vault.AddEntry(new VaultEntry { GroupPath = sentry.GroupPath, Title = sentry.Title, Password = "sentry-password" });
        Assert.True(_vault.SetFields(sentry, [new FieldWrite("SENTRY_DSN", "https://dsn.example")]));
        Assert.True(_vault.AddTag(sentry, "env:acme-api"));
        _vault.Save();

        _fixture.Channel.Answer = ApprovalAnswer.ApprovedOnce;
        await using var owner = StartOwner();
        await using var client = await AttachedAsync(owner);

        _fixture.Rules.Rules = TestRules.Open.Viewing(EntryExposure.DefaultGlob);
        var set = await client.ReleaseRunAsync(Run(), Token);

        Assert.NotNull(set);
        Assert.Equal(EnvOutcome.Resolved, set.Set.Outcome);
        Assert.Contains(new EnvVariable("SENTRY_DSN", "https://dsn.example"), set.Set.Variables);
        Assert.Contains("services/Sentry", set.Entries!);

        var password = await client.ReleaseRunAsync(
            References(("P", "kp:///services/Sentry#password")),
            Token);

        AssertNothingReleased(password);
        Assert.Equal(AuditMethod.OutOfScope, password!.Method);
        Assert.Equal(1, _fixture.Channel.Asked);
    }

    /// <summary>An agent's run takes no lower-case field from an item in a KeePassXC-made <c>Env/acme-api</c>, which is no project's home.</summary>
    [Fact]
    public async Task AnAgentsRun_TakesNoLowerCaseFieldFromAnEnvGroupInAnotherCase()
    {
        var item = new EntryName("Env/acme-api", ".env");
        _vault.AddGroupUnchecked(string.Empty, "Env");
        _vault.AddGroupUnchecked("Env", "acme-api");
        _vault.AddEntry(new VaultEntry { GroupPath = item.GroupPath, Title = item.Title });
        _vault.SetFieldsUnchecked(item, [new FieldWrite("sentry_dsn", "lower-value"), new FieldWrite("SENTRY_DSN", "https://dsn.example")]);
        Assert.True(_vault.AddTag(item, "env:acme-api"));
        _vault.Save();

        _fixture.Channel.Answer = ApprovalAnswer.ApprovedOnce;
        await using var owner = StartOwner();
        await using var client = await AttachedAsync(owner);

        _fixture.Rules.Rules = TestRules.Open.Viewing(EntryExposure.DefaultGlob);
        var reply = await client.ReleaseRunAsync(Run(), Token);

        Assert.NotNull(reply);
        Assert.Equal(EnvOutcome.Resolved, reply.Set.Outcome);
        Assert.Contains(new EnvVariable("SENTRY_DSN", "https://dsn.example"), reply.Set.Variables);
        Assert.DoesNotContain(reply.Set.Variables, variable => variable.Value == "lower-value");
    }

    [Fact]
    public async Task AMissingProjectAndAnOutOfScopeOne_LookTheSameToTheAgent()
    {
        await using var owner = StartOwner();
        await using var client = await AttachedAsync(owner);

        var missing = await client.ReleaseRunAsync(Run(project: "no-such-project"), Token);
        var outside = await client.ReleaseRunAsync(Run(project: "billing"), Token);

        Assert.Equal(AuditMethod.OutOfScope, missing!.Method);
        Assert.Equal(AuditMethod.OutOfScope, outside!.Method);
        Assert.Equal(0, _fixture.Channel.Asked);
    }

    [Fact]
    public async Task AReservedReference_IsRefused()
    {
        _fixture.Channel.Answer = ApprovalAnswer.ApprovedOnce;
        await using var owner = StartOwner();
        await using var client = await AttachedAsync(owner);

        var reply = await client.ReleaseRunAsync(References(("T", "kp:///.keypaste/tokens/t1")), Token);

        AssertNothingReleased(reply);
        Assert.Equal(AuditMethod.OutOfScope, reply!.Method);
        Assert.Equal(0, _fixture.Channel.Asked);
    }

    [Fact]
    public async Task MoreThan32Variables_IsRefusedUnasked_ButOutsideTheExposureIsOutOfScopeFirst()
    {
        _fixture.Channel.Answer = ApprovalAnswer.ApprovedOnce;
        await using var owner = StartOwner();
        await using var client = await AttachedAsync(owner);

        var big = await client.ReleaseRunAsync(Run(project: "big"), Token);
        var outside = await client.ReleaseRunAsync(Run(project: "outside-big"), Token);

        Assert.Equal(AuditMethod.InvalidRequest, big!.Method);
        Assert.Equal(AuditMethod.OutOfScope, outside!.Method);
        Assert.Equal(0, _fixture.Channel.Asked);
    }

    [Fact]
    public async Task AWholeSetNamingPath_IsRefusedUnasked()
    {
        _fixture.Channel.Answer = ApprovalAnswer.ApprovedOnce;
        await using var owner = StartOwner();
        await using var client = await AttachedAsync(owner);

        var reply = await client.ReleaseRunAsync(Run(project: "hijack"), Token);

        AssertNothingReleased(reply);
        Assert.Equal(AuditMethod.InvalidRequest, reply!.Method);
        Assert.Equal(0, _fixture.Channel.Asked);
    }

    /// <summary>
    /// A set whose entries take more than an agent's run line may name is refused before anybody is
    /// asked, because the reply carries
    /// them back to the bridge in one ordinary frame, which is the reason it gives; the refusal leaves
    /// them out, so its own line is written.
    /// </summary>
    [Fact]
    public async Task EntriesOverAnAgentRunsBudget_AreRefusedUnasked_AndTheRefusalIsRecorded()
    {
        const string Reason = "the run names more items than an agent's run can carry back in one reply";

        _fixture.Channel.Answer = ApprovalAnswer.ApprovedOnce;
        await using var owner = StartOwner();
        await using var client = await AttachedAsync(owner);

        var reply = await client.ReleaseRunAsync(Run(project: "wide"), Token);

        AssertNothingReleased(reply);
        Assert.Equal(AuditMethod.InvalidRequest, reply!.Method);
        Assert.Equal(Reason, reply.Reason);
        Assert.Equal(0, _fixture.Channel.Asked);
        Assert.Empty(reply.Entries);
        Assert.True(reply.Recorded);

        var line = Assert.Single(_log.Lines());
        Assert.Equal(("run", "denied", "invalid-request"), (line.GetProperty("tool").GetString(), line.GetProperty("decision").GetString(), line.GetProperty("method").GetString()));
        Assert.Equal(Reason, line.GetProperty("reason").GetString());
    }

    /// <summary>
    /// A release naming variables the request did not name is refused as failed before it is recorded,
    /// so its line records no release and its reply carries no value; the resolver cannot produce one
    /// today, which is why the check is driven directly.
    /// </summary>
    [Fact]
    public void AReleaseNamingOtherVariables_IsRefusedAsFailedBeforeItIsRecorded()
    {
        var asked = new RunArguments(["npm", "run", "migrate"], _directory, "acme-api", "dev", ["DATABASE_URL"], null, "run the pending migration", RunRequestRules.DefaultTimeoutSeconds);
        RunReply Released(string key, string value) =>
            new(EnvResolved.Released("acme-api", [new EnvVariable(key, value)]), AuditMethod.Prompt, "a person approved this one run")
            {
                Entries = ["env/acme-api/variables"],
                Session = "session-one",
            };

        var other = SessionAuthority.Deliverable(asked, Released("STRIPE_SECRET_KEY", _stripe));
        var named = Released("DATABASE_URL", _database);

        Assert.Equal(EnvOutcome.Unreadable, other.Set.Outcome);
        Assert.Empty(other.Set.Variables);
        Assert.Equal(AuditMethod.Failed, other.Method);
        Assert.Equal("the resolved variables are not the ones the request named", other.Reason);
        Assert.Equal("session-one", other.Session);
        Assert.Same(named, SessionAuthority.Deliverable(asked, named));
    }

    [Fact]
    public async Task AnUnreadableRulesFile_RefusesUnasked()
    {
        _fixture.Rules.Unreadable = "agents.toml: line 1: [[client]] is not a section keypaste reads here";
        _fixture.Channel.Answer = ApprovalAnswer.ApprovedOnce;
        await using var owner = StartOwner();
        await using var client = await AttachedAsync(owner);

        var reply = await client.ReleaseRunAsync(Run(), Token);

        AssertNothingReleased(reply);
        Assert.Equal(AuditMethod.Failed, reply!.Method);
        Assert.Equal(0, _fixture.Channel.Asked);
    }

    [Fact]
    public async Task ADenial_CoolsDownEveryRunOfThatConnection()
    {
        _fixture.Channel.Answer = ApprovalAnswer.Denied;
        await using var owner = StartOwner();
        await using var client = await AttachedAsync(owner);

        var denied = await client.ReleaseRunAsync(Run(), Token);
        _fixture.Channel.Answer = ApprovalAnswer.ApprovedOnce;
        var altered = await client.ReleaseRunAsync(Run(command: ["npm", "run", "migrate", "--verbose"]), Token);

        Assert.Equal(NothingGiven.Method, denied!.Method);
        Assert.Equal(AuditMethod.Cooldown, altered!.Method);
        Assert.Equal(1, _fixture.Channel.Asked);
    }

    /// <summary>
    /// A refusal also holds back the same secrets from another connection, so an agent that starts a
    /// new bridge is refused without a second prompt; other secrets from that new connection are still
    /// asked about (T-11).
    /// </summary>
    [Fact]
    public async Task ADenial_CoolsTheSameSecretsDownForANewConnection()
    {
        _fixture.Channel.Answer = ApprovalAnswer.Denied;
        await using var owner = StartOwner();

        await using (var client = await AttachedAsync(owner))
        {
            Assert.Equal(NothingGiven.Method, (await client.ReleaseRunAsync(Run(), Token))!.Method);
        }

        _fixture.Channel.Answer = ApprovalAnswer.ApprovedOnce;
        await using var renewed = await AttachedAsync(owner);
        _fixture.Clock.Advance(TimeSpan.FromSeconds(20));
        var again = await renewed.ReleaseRunAsync(Run(command: ["npm", "run", "migrate", "--verbose"]), Token);
        var other = await renewed.ReleaseRunAsync(Run() with { Profile = "prod" }, Token);

        Assert.Equal((AuditMethod.Cooldown, ApproverFixture.RefusedLately), (again!.Method, again.Reason));
        Assert.NotEqual(AuditMethod.Cooldown, other!.Method);
        Assert.Equal(2, _fixture.Channel.Asked);
    }

    /// <summary>
    /// The cooldown names the entries and fields a run reaches, not how it spells them, so renaming a
    /// variable or reordering references from a new bridge is still the same question (T-11).
    /// </summary>
    [Fact]
    public async Task ADenial_CoolsTheSameSecretsHoweverANewConnectionNamesThem()
    {
        _fixture.Channel.Answer = ApprovalAnswer.Denied;
        await using var owner = StartOwner();

        await using (var client = await AttachedAsync(owner))
        {
            var refused = await client.ReleaseRunAsync(
                References(("DB", "kp://acme-api/prod/DATABASE_URL"), ("GH", "kp:///personal/github#username")), Token);
            Assert.Equal(NothingGiven.Method, refused!.Method);
        }

        _fixture.Channel.Answer = ApprovalAnswer.ApprovedOnce;
        await using var renewed = await AttachedAsync(owner);
        var respelled = await renewed.ReleaseRunAsync(
            References(("GITHUB_USER", "kp:///personal/github#username"), ("DATABASE", "kp://acme-api/prod/DATABASE_URL")), Token);

        Assert.Equal(AuditMethod.Cooldown, respelled!.Method);
        Assert.Equal(1, _fixture.Channel.Asked);
    }

    /// <summary>
    /// A refusal holds back each field the run asked for, so a set from a new connection that adds a
    /// variable to it is refused unasked, and a set sharing none of its fields is still asked about (T-11).
    /// </summary>
    [Fact]
    public async Task ADenial_CoolsEverySetSharingAFieldFromANewConnection()
    {
        _fixture.Channel.Answer = ApprovalAnswer.Denied;
        await using var owner = StartOwner();

        await using (var client = await AttachedAsync(owner))
        {
            Assert.Equal(NothingGiven.Method, (await client.ReleaseRunAsync(Run() with { Keys = ["DATABASE_URL"] }, Token))!.Method);
        }

        _fixture.Channel.Answer = ApprovalAnswer.ApprovedOnce;
        await using var renewed = await AttachedAsync(owner);
        var wider = await renewed.ReleaseRunAsync(Run(), Token);
        var other = await renewed.ReleaseRunAsync(Run() with { Keys = ["STRIPE_SECRET_KEY"] }, Token);

        Assert.Equal(AuditMethod.Cooldown, wider!.Method);
        Assert.Equal(AuditMethod.Prompt, other!.Method);
        Assert.Equal(2, _fixture.Channel.Asked);
    }

    /// <summary>
    /// A run and a credential request reaching the same field are the same question: refusing either
    /// holds the other back from any connection (T-11).
    /// </summary>
    [Fact]
    public async Task A_refused_field_holds_back_a_run_and_a_refused_run_holds_back_a_credential_request()
    {
        _fixture.Channel.Answer = ApprovalAnswer.Denied;
        await using var owner = StartOwner();

        await using (var client = await AttachedAsync(owner))
        {
            Assert.Equal(NothingGiven.Method, (await client.RequestAsync(Credential("env/acme-api/variables", "DATABASE_URL"), Token))!.Method);
            Assert.Equal(NothingGiven.Method, (await client.ReleaseRunAsync(References(("GH", "kp:///personal/github#username")), Token))!.Method);
        }

        _fixture.Channel.Answer = ApprovalAnswer.ApprovedOnce;
        await using var renewed = await AttachedAsync(owner);
        var run = await renewed.ReleaseRunAsync(Run() with { Keys = ["DATABASE_URL"] }, Token);
        var credential = await renewed.RequestAsync(Credential("personal/github", "username"), Token);

        Assert.Equal(AuditMethod.Cooldown, run!.Method);
        Assert.Equal(AuditMethod.Cooldown, credential!.Method);
        Assert.Equal(2, _fixture.Channel.Asked);
    }

    private CredentialRequest Credential(string entry, string field) => new()
    {
        Entry = entry,
        Field = field,
        Reason = "deploy",
        Exposure = ["env/acme-api/**", "personal/**"],
        ClientName = "claude-code-cli",
        ClientLabel = _label,
        Vault = VaultPath,
        Session = "session-one",
    };

    [Fact]
    public async Task LockWhileAsked_ReleasesNothing()
    {
        _fixture.Channel.Hold = true;
        await using var owner = StartOwner();
        await using var client = await AttachedAsync(owner);

        var pending = client.ReleaseRunAsync(Run(), Token).AsTask();
        await _fixture.Channel.Waiting.WaitAsync(_wait, Token);
        _lifetime!.End();
        var reply = await pending.WaitAsync(_wait, Token);

        AssertNothingReleased(reply);
        Assert.Equal(AuditMethod.VaultLocked, reply!.Method);
        Assert.True(_fixture.Channel.Withdrawn);
    }

    [Fact]
    public async Task ChangedOnDisk_WaitsForTheReload_AndIsAskedAboutTheReloadedSet()
    {
        _fixture.Channel.Answer = ApprovalAnswer.ApprovedOnce;
        await using var owner = StartOwner();
        await using var client = await AttachedAsync(owner);
        await client.ReleaseRunAsync(Run(), Token);

        using (var other = ClaimedVault.Open(VaultPath, EnvStoreTests.MasterPassword))
        {
            ProjectVariables.Set(other, "acme-api", "NEW_KEY", "x");
            other.Save();
        }

        var waiting = client.ReleaseRunAsync(Run(), Token).AsTask();
        await Eventually.HoldsAsync(() => owner.Authority.Line.WaitingForReload.Count == 1, _wait, "the run never waited for the reload");
        Assert.Equal(1, _fixture.Channel.Asked);

        var reloaded = _vault.Reload();
        _vault.Dispose();
        _vault = reloaded;
        _fixture.Clock.Advance(TimeSpan.FromSeconds(1));
        var reply = await waiting.WaitAsync(_wait, Token);

        Assert.Equal((AuditMethod.Prompt, EnvOutcome.Resolved), (reply!.Method, reply.Set.Outcome));
        Assert.Contains(reply.Set.Variables, variable => variable.Key == "NEW_KEY");
        Assert.Equal(2, _fixture.Channel.Asked);
    }

    [Fact]
    public async Task AnotherSessionsRequest_IsRefused()
    {
        _fixture.Channel.Answer = ApprovalAnswer.ApprovedOnce;
        await using var owner = StartOwner();
        await using var client = await AttachedAsync(owner);

        var stale = await client.ReleaseRunAsync(Run(session: "session-zero"), Token);

        AssertNothingReleased(stale);
        Assert.Equal(AuditMethod.NoSession, stale!.Method);
        Assert.Equal(0, _fixture.Channel.Asked);
    }

    /// <summary>A never for commands, set for all agents, refuses a run before anybody is asked.</summary>
    [Fact]
    public async Task ANeverForCommands_IsRefusedUnasked()
    {
        _fixture.Rules.Rules = Runs.Saying(AccessActions.Commands, AccessRule.Block);
        _fixture.Channel.Answer = ApprovalAnswer.ApprovedOnce;
        await using var owner = StartOwner();
        await using var client = await AttachedAsync(owner);

        var named = await client.ReleaseRunAsync(Run(), Token);

        AssertNothingReleased(named);
        Assert.Equal(AuditMethod.OutOfScope, named!.Method);
        Assert.Equal(0, _fixture.Channel.Asked);
    }

    /// <summary>A tool without a name, and one nobody connected, is asked about for each command, also where all agents run commands without asking, and is told no key's name.</summary>
    [Theory]
    [InlineData(null)]
    [InlineData("a-new-tool")]
    public async Task A_tool_keypaste_does_not_recognize_asks_for_each_command(string? label)
    {
        _fixture.Rules.Rules = Runs.Saying(AccessActions.Commands, AccessRule.Allow);
        _fixture.Channel.Answer = ApprovalAnswer.ApprovedOnce;
        await using var owner = StartOwner();
        await using var client = await AttachedAsync(owner);
        await using var other = await AttachedAsync(owner, label: label);

        var named = await client.ReleaseRunAsync(Run(), Token);
        var first = await other.ReleaseRunAsync(Run() with { ClientLabel = label }, Token);
        var second = await other.ReleaseRunAsync(Run() with { ClientLabel = label }, Token);

        Assert.Equal((AuditMethod.Allowed, false), (named!.Method, named.NamesNothing));
        Assert.All([first, second], reply => Assert.Equal((AuditMethod.Prompt, EnvOutcome.Resolved, true), (reply!.Method, reply.Set.Outcome, reply.NamesNothing)));
        Assert.Equal(2, _fixture.Channel.Asked);

        _fixture.Rules.Rules = Runs.Saying(AccessActions.Commands, AccessRule.Block);
        AssertNothingReleased(await other.ReleaseRunAsync(Run() with { ClientLabel = label }, Token));
        Assert.Equal(2, _fixture.Channel.Asked);
    }

    [Fact]
    public async Task Activity_ListsTheWaitingRun()
    {
        _fixture.Channel.Hold = true;
        await using var owner = StartOwner();
        await using var client = await AttachedAsync(owner);

        var pending = client.ReleaseRunAsync(Run(), Token).AsTask();
        await _fixture.Channel.Waiting.WaitAsync(_wait, Token);

        var waiting = Assert.Single(owner.Authority.Activity.Waiting);
        Assert.Equal((AskedFor.Command, "npm run migrate"), (waiting.Ask.For, waiting.Ask.What));

        _fixture.Clock.Advance(ApprovalLimits.Default.Window);
        await pending.WaitAsync(_wait, Token);

    }

    [Fact]
    public async Task EveryCommittedRelease_IsInTheLedger_AndANewLifetimeStartsEmpty()
    {
        _fixture.Channel.Answer = ApprovalAnswer.ApprovedOnce;
        await using var owner = StartOwner();
        await using var client = await AttachedAsync(owner);

        var reply = await client.ReleaseRunAsync(Run(), Token);
        Assert.True((await client.HandOverAsync(new HandOverRequest(reply!.HandOver!) { Vault = VaultPath, Session = "session-one" }, Token))?.Allowed);

        var released = owner.Authority.Released;
        Assert.Equal(["env/acme-api/variables"], released.Select(seen => seen.Entry));
        Assert.All(released, seen => Assert.Equal(("claude-code", "run"), (seen.Client, seen.How)));

        _lifetime!.End();
        _lifetime = new SessionLifetime("session-two");

        Assert.Empty(owner.Authority.Released);
    }

    [Fact]
    public async Task AttachedBridges_AreListedWithTheirIdentity()
    {
        await using var owner = StartOwner();
        await using var client = await AttachedAsync(owner);
        await using var runner = await ApproverClient.TryConnectAsync(owner.PipeName, _wait, Token);
        await runner!.AttachAsync(new AttachRequest(VaultPath), Token);

        var listed = Assert.Single(owner.Authority.Clients);
        Assert.Equal(("claude-code-cli", _label), (listed.Name, listed.Label));
    }

    /// <summary>A real owner of the test's vault on its own pipe.</summary>
    private ServedOwner StartOwner()
    {
        var handler = ServedOwner.VaultHandler(() => _vault, _fixture.Gate, _fixture.Rules);

        return ServedOwner.Serve(new SessionAuthority(
            VaultIdentity.Of(_directory, VaultPath),
            () => _lifetime,
            handler,
            audit: () => _log.Log,
            new SessionEnvironments(
                _fixture.Gate,
                lifetime => ReferenceEquals(lifetime, _lifetime) && lifetime.IsLive ? _vault : null,
                _fixture.Clock,
                _narration.Add),
            clock: _fixture.Clock));
    }
}
