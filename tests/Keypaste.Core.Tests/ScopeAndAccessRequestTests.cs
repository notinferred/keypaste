using Keypaste.Core.Agents;
using Keypaste.Core.Approval;
using Keypaste.Core.Home;
using Keypaste.Core.Ownership;
using Keypaste.Core.Projects;
using Keypaste.Messages.Ipc;
using Keypaste.Messages.Requests;
using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>What a tool can discover and what a request can release under the same settings.</summary>
[Trait("Level", "Integration")]
public sealed class ScopeAndAccessRequestTests : IDisposable
{
    private const string _tool = ApproverFixture.Agent;
    private const string _password = "made-up-quartz-password";
    private const string _username = "orchid";
    private const string _site = "quartz.example.com";
    private static readonly TimeSpan _duration = TimeSpan.FromMinutes(5);
    private static readonly EntryName _login = new("services", "Quartz portal");
    private static readonly EntryName _projectLogin = new("services", "Quartz build");
    private static readonly EntryName _memo = new(string.Empty, "Quartz memo");
    private static readonly EntryName _middle = new("links", "Relay");
    private static readonly EntryName _shortcut = new("services", "Shortcut");
    private readonly string _directory = Directory.CreateTempSubdirectory("keypaste-scope-").FullName;
    private readonly ApproverFixture _fixture = new();
    private readonly Vault _vault;
    private readonly ApproverHandler _handler;

    public ScopeAndAccessRequestTests()
    {
        _vault = ClaimedVault.Create(Path.Combine(_directory, "vault.kdbx"), "invented vault password", _fixture.Clock);
        Assert.Equal(GroupOutcome.Created, _vault.CreateGroup(string.Empty, _login.GroupPath, out _));
        var login = new VaultEntry { GroupPath = _login.GroupPath, Title = _login.Title, Kind = ItemKind.Login, Url = "https://" + _site };
        _vault.CreateEntry(login with { Username = _username, Password = _password },
            [new FieldWrite("Signing", "made-up-key", Type: FieldType.PrivateKey), new FieldWrite("Device", "made-up-passkey", Type: FieldType.Passkey)], []);
        _vault.CreateEntry(login with { Title = _projectLogin.Title, Password = "build-password" }, [], ["env:shop:prod"]);
        _vault.AddEntry(new VaultEntry { Title = "Quartz spare", Password = "spare-password" });
        _vault.AddEntry(new VaultEntry { Title = _memo.Title, Notes = "made-up note", Kind = ItemKind.SecureNote });
        _handler = new ApproverHandler(new VaultCredentialSource(() => _vault, _fixture.Clock), new VaultEntryNameLister(() => _vault), _fixture.Gate, _fixture.Rules);
        _fixture.Channel.Answer = ApprovalAnswer.ApprovedOnce;
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public void Dispose()
    {
        _vault.Dispose();
        _fixture.Dispose();
        Directory.Delete(_directory, recursive: true);
    }

    public enum Setting
    {
        Defaults,
        Everything,
        LoginsOnly,
        PickedFolder,
        PickedItem,
        PortalUsernameVisible,
        NeverPortal,
        PortalPasswordAllowedButLoginsOff,
        AllToolsLoginsOnlyThisToolNotesOnly,
        AllToolsPickPortalThisToolPicksMemo,
        AllToolsReadPortalPasswordWithoutAsking,
        NeverInProductionAllowShopCommands,
        NeverPortalButToolAllowsAllCommands,
        NeverPortalButToolAllowsPortalCommands,
        AllProjectCommands,
        AllowCommandsWithShopChosenThenChooseBlog,
        AllowAllCommandsThenTurnLoginsOffAndOn,
        AllCommandsWithToolPickingFolder,
        AllCommandsFollowingAllTools,
        AskForPasswordButToolAllowsAllCommands,
        WideRead,
        TimedPasswordOverNeverPortal,
        RelayOutsideScope,
        NeverRelay,
        AllowEachLink,
    }

    public enum Request
    {
        FindQuartz,
        FindPortal,
        Overview,
        RelatedToBuild,
        FindUsername,
        FindSite,
        FindWithoutName,
        ReadPassword,
        ReadMarkedValue,
        ReadPrivateKey,
        RunWithPassword,
        RunInProduction,
        RunInDevelopment,
        RunInAddedProject,
        RunInNewlyChosenProject,
        ReadAtExpiry,
        ReadShortcut,
        ReadWithoutName,
    }

    public enum Answer
    {
        Items,
        Fields,
        NoMatches,
        AsMissing,
        Ask,
        WithoutAsking,
        Never,
        ReadingOff,
    }

    [Theory]
    [InlineData(1, Setting.LoginsOnly, Request.FindQuartz, Answer.Items, "Quartz portal", "Quartz spare")]
    [InlineData(2, Setting.Defaults, Request.FindQuartz, Answer.Items, "Quartz build")]
    [InlineData(2, Setting.Everything, Request.ReadPassword, Answer.ReadingOff)]
    [InlineData(3, Setting.PickedFolder, Request.FindPortal, Answer.Fields, "password", "url", "username")]
    [InlineData(3, Setting.PickedItem, Request.FindPortal, Answer.Fields, "Device", "Signing", "password", "url", "username")]
    [InlineData(4, Setting.Everything, Request.Overview, Answer.Items, "Quartz build")]
    [InlineData(4, Setting.Everything, Request.RelatedToBuild, Answer.NoMatches)]
    [InlineData(4, Setting.Everything, Request.FindUsername, Answer.NoMatches)]
    [InlineData(4, Setting.PortalUsernameVisible, Request.FindUsername, Answer.Items, "Quartz portal")]
    [InlineData(4, Setting.Everything, Request.FindSite, Answer.Items, "Quartz build", "Quartz portal")]
    [InlineData(5, Setting.NeverPortal, Request.FindPortal, Answer.NoMatches)]
    [InlineData(5, Setting.PortalPasswordAllowedButLoginsOff, Request.ReadPassword, Answer.AsMissing)]
    [InlineData(6, Setting.Defaults, Request.ReadMarkedValue, Answer.ReadingOff)]
    [InlineData(6, Setting.Defaults, Request.RunInDevelopment, Answer.Ask)]
    [InlineData(7, Setting.AllToolsLoginsOnlyThisToolNotesOnly, Request.FindQuartz, Answer.Items, "Quartz memo")]
    [InlineData(7, Setting.AllToolsPickPortalThisToolPicksMemo, Request.FindQuartz, Answer.Items, "Quartz build", "Quartz memo")]
    [InlineData(8, Setting.AllToolsReadPortalPasswordWithoutAsking, Request.RunWithPassword, Answer.Ask)]
    [InlineData(9, Setting.NeverInProductionAllowShopCommands, Request.RunInProduction, Answer.AsMissing)]
    [InlineData(9, Setting.NeverInProductionAllowShopCommands, Request.RunInDevelopment, Answer.WithoutAsking)]
    [InlineData(10, Setting.NeverPortalButToolAllowsAllCommands, Request.RunWithPassword, Answer.AsMissing)]
    [InlineData(10, Setting.NeverPortalButToolAllowsPortalCommands, Request.RunWithPassword, Answer.WithoutAsking)]
    [InlineData(11, Setting.AllProjectCommands, Request.RunInAddedProject, Answer.WithoutAsking)]
    [InlineData(11, Setting.AllowCommandsWithShopChosenThenChooseBlog, Request.RunInNewlyChosenProject, Answer.Ask)]
    [InlineData(11, Setting.AllowAllCommandsThenTurnLoginsOffAndOn, Request.RunWithPassword, Answer.Ask)]
    [InlineData(12, Setting.AllCommandsWithToolPickingFolder, Request.RunWithPassword, Answer.Ask)]
    [InlineData(12, Setting.AllCommandsFollowingAllTools, Request.RunWithPassword, Answer.WithoutAsking)]
    [InlineData(13, Setting.AskForPasswordButToolAllowsAllCommands, Request.RunWithPassword, Answer.Ask)]
    [InlineData(14, Setting.WideRead, Request.ReadPrivateKey, Answer.Never)]
    [InlineData(15, Setting.TimedPasswordOverNeverPortal, Request.ReadAtExpiry, Answer.Never)]
    [InlineData(16, Setting.RelayOutsideScope, Request.ReadShortcut, Answer.AsMissing)]
    [InlineData(16, Setting.NeverRelay, Request.ReadShortcut, Answer.Never)]
    [InlineData(16, Setting.AllowEachLink, Request.ReadShortcut, Answer.WithoutAsking)]
    [InlineData(17, Setting.AllToolsReadPortalPasswordWithoutAsking, Request.FindWithoutName, Answer.NoMatches)]
    [InlineData(17, Setting.AllToolsReadPortalPasswordWithoutAsking, Request.ReadPassword, Answer.WithoutAsking)]
    [InlineData(17, Setting.AllToolsReadPortalPasswordWithoutAsking, Request.ReadWithoutName, Answer.Ask)]
    public async Task What_the_tool_gets(int rule, Setting setting, Request request, Answer answer, params string[] names)
    {
        Prepare(request);
        _fixture.Rules.Rules = Settings(rule, setting);

        if (request == Request.RunInAddedProject)
        {
            ProjectVariables.Set(_vault, "blog", "TOKEN", "blog-token");
            _vault.Save();
        }

        switch (request)
        {
            case Request.RunWithPassword:
                await CheckCommandAsync(KpReferences.For(_login, "password"), _password, Method(answer));
                break;
            case Request.RunInProduction:
                await CheckCommandAsync("kp://shop/prod/TOKEN", "prod-token", Method(answer));
                break;
            case Request.RunInDevelopment:
                await CheckCommandAsync("kp://shop/dev/TOKEN", "dev-token", Method(answer));
                break;
            case Request.RunInAddedProject:
            case Request.RunInNewlyChosenProject:
                await CheckCommandAsync("kp://blog/dev/TOKEN", "blog-token", Method(answer));
                break;
            case Request.ReadPassword or Request.ReadPrivateKey or Request.ReadMarkedValue:
            case Request.ReadShortcut or Request.ReadAtExpiry or Request.ReadWithoutName:
                await CheckReadAsync(request, Method(answer));
                break;
            default:
                await CheckSearchAsync(request, answer, names);
                Assert.Equal(0, _fixture.Channel.Asked);
                break;
        }

        Assert.Empty(_fixture.Channel.ToolQuestions);
    }

    private static AuditMethod Method(Answer answer) => answer switch
    {
        Answer.AsMissing => AuditMethod.OutOfScope,
        Answer.Ask => AuditMethod.Prompt,
        Answer.WithoutAsking => AuditMethod.Allowed,
        Answer.Never or Answer.ReadingOff => AuditMethod.Blocked,
        _ => throw new ArgumentOutOfRangeException(nameof(answer)),
    };

    private void Prepare(Request request)
    {
        switch (request)
        {
            case Request.ReadShortcut:
                Link(_middle, _login);
                Link(_shortcut, _middle);
                break;
            case Request.ReadMarkedValue:
                ProjectVariables.Set(_vault, "shop", "PORT", "4200");
                NotSecretKeys.Mark(_vault, "shop", "PORT");
                Assert.True(_vault.IsNotSecret(ProjectVariables.Home("shop"), "PORT"));
                break;
            case Request.RunInDevelopment:
            case Request.RunInProduction:
                ProjectVariables.Set(_vault, "shop", "dev", "TOKEN", "dev-token");
                ProjectVariables.Set(_vault, "shop", "prod", "TOKEN", "prod-token");
                break;
            case Request.RunInNewlyChosenProject:
                ProjectVariables.Set(_vault, "blog", "TOKEN", "blog-token");
                break;
        }

        _vault.Save();
    }

    private async Task CheckSearchAsync(Request search, Answer answer, string[] expected)
    {
        if (search == Request.Overview)
        {
            var overview = await _handler.ListAsync(new NamesRequest(["**"]) { ClientLabel = _tool }, "connection", Token);
            Assert.True(overview.VaultUnlocked, overview.Reason);
            Assert.Equal(expected, overview.Names.Select(entry => entry.Name.Title).Order(StringComparer.Ordinal));
            return;
        }

        var request = search switch
        {
            Request.FindQuartz or Request.FindWithoutName => new FindRequest(["**"], "Quartz", null, null, null),
            Request.FindPortal => new FindRequest(["**"], "portal", null, null, null),
            Request.FindUsername => new FindRequest(["**"], _username, null, null, null),
            Request.FindSite => new FindRequest(["**"], null, _site, null, null),
            Request.RelatedToBuild => new FindRequest(["**"], null, null, null, TestItems.HandleIn(_vault, _projectLogin)),
            _ => throw new ArgumentOutOfRangeException(nameof(search)),
        };
        var reply = await _handler.FindAsync(request with { ClientLabel = search == Request.FindWithoutName ? null : _tool }, "connection", Token);
        Assert.True(reply.VaultUnlocked, reply.Reason);
        Assert.Equal(reply.Found.Count, reply.Matched);
        if (answer == Answer.NoMatches)
        {
            Assert.Empty(reply.Found);
            Assert.Empty(reply.Projects);
            return;
        }

        var names = answer switch
        {
            Answer.Fields => Assert.Single(reply.Found).Entry.Listing.Fields,
            Answer.Items => reply.Found.Select(found => found.Entry.Listing.Name.Title),
            _ => throw new ArgumentOutOfRangeException(nameof(answer)),
        };
        Assert.Equal(expected, names.Order(StringComparer.Ordinal).ToArray());
    }

    private void Link(EntryName from, EntryName to) =>
        _vault.AddEntry(new VaultEntry { GroupPath = from.GroupPath, Title = from.Title, Password = FieldReferences.To(to with { Uuid = _vault.EntryUuid(to) }, "password") });

    private async Task CheckReadAsync(Request use, AuditMethod expected)
    {
        var (item, field) = use switch
        {
            Request.ReadMarkedValue => (ProjectVariables.Home("shop"), "PORT"),
            Request.ReadPrivateKey => (_login, "Signing"),
            Request.ReadShortcut => (_shortcut, "password"),
            Request.ReadPassword or Request.ReadAtExpiry or Request.ReadWithoutName => (_login, "password"),
            _ => throw new ArgumentOutOfRangeException(nameof(use)),
        };
        var request = new CredentialRequest
        {
            Entry = TestItems.HandleIn(_vault, item),
            Field = field,
            Exposure = ["**"],
            Reason = "check the build",
            ClientLabel = use == Request.ReadWithoutName ? null : _tool,
        };
        if (use == Request.ReadAtExpiry)
        {
            var before = await _handler.RequestAsync(request, "connection", Token);
            Assert.Equal((AuditDecision.Granted, AuditMethod.Allowed, _password), (before.Decision, before.Method, before.Value));
            _fixture.Clock.Advance(_duration);
        }

        var reply = await _handler.RequestAsync(request, "connection", Token);
        if (expected is AuditMethod.Prompt or AuditMethod.Allowed)
        {
            Assert.Equal((AuditDecision.Granted, expected, _password, expected == AuditMethod.Prompt ? 1 : 0),
                (reply.Decision, reply.Method, reply.Value, _fixture.Channel.Asked));
            return;
        }

        Assert.Equal((AuditDecision.Denied, expected, (string?)null, 0), (reply.Decision, reply.Method, reply.Value, _fixture.Channel.Asked));
        Assert.Null(reply.HandOver);
        if (expected == AuditMethod.OutOfScope)
        {
            var missing = await _handler.RequestAsync(request with { Entry = TestItems.HandleOf(new EntryName("services", "missing")) }, "connection", Token);
            Assert.Equal((missing.Decision, missing.Method, missing.Reason, missing.Entry, missing.Value, missing.CodeSeconds, missing.HandOver),
                (reply.Decision, reply.Method, reply.Reason, reply.Entry, reply.Value, reply.CodeSeconds, reply.HandOver));
            Assert.Equal(0, _fixture.Channel.Asked);
        }
    }

    private async Task CheckCommandAsync(string reference, string value, AuditMethod expected)
    {
        // A command asks the session for variables without starting the program here.
        using var lifetime = new SessionLifetime("test-session");
        using var log = new OwnerLog(_directory);
        var authority = new SessionAuthority(VaultIdentity.Of(_directory, _vault.Path), () => lifetime, _handler, () => log.Log,
            new SessionEnvironments(_fixture.Gate, _ => _vault, _fixture.Clock), clock: _fixture.Clock);
        var attached = await authority.AttachAsync(new AttachRequest(_vault.Path) { Client = ApproverFixture.Client }, "connection", Token);
        Assert.True(attached.Attached, attached.Reason);
        var reply = await authority.ReleaseRunAsync(new RunRequest
        {
            Program = Path.Combine(_directory, "build"),
            Command = ["build"],
            Directory = _directory,
            References = [new RunReference("INPUT", reference)],
            Reason = "check the build",
            Exposure = ["**"],
            ClientLabel = _tool,
            ClientName = _tool,
            Vault = _vault.Path,
            Session = attached.Session!,
        }, "connection", Token);
        Assert.Equal((expected, expected == AuditMethod.Prompt ? 1 : 0, expected is AuditMethod.Blocked or AuditMethod.OutOfScope ? 0 : 1),
            (reply.Method, _fixture.Channel.Asked, reply.Set.Variables.Count));
        if (expected is AuditMethod.Blocked or AuditMethod.OutOfScope)
        {
            Assert.NotEqual(EnvOutcome.Resolved, reply.Set.Outcome);
            Assert.Empty(reply.Set.Variables);
            Assert.Null(reply.HandOver);
        }
        else
        {
            Assert.Equal(EnvOutcome.Resolved, reply.Set.Outcome);
            Assert.Equal([new EnvVariable("INPUT", value)], reply.Set.Variables);
        }
    }

    private AgentRules Settings(int rule, Setting setting)
    {
        const string vault = "v1";
        const AccessActions allUses = AccessActions.Read | AccessActions.Use | AccessActions.Save | AccessActions.Make
            | AccessActions.Edit | AccessActions.Replace | AccessActions.DeleteForever;
        var known = AccessMaps.Known(_vault, vault, VaultIdentity.Of(_directory, _vault.Path));
        var defaults = AgentRules.Defaults with { Agents = [TestRules.Theirs(_tool)], Sentences = AccessSentences.Defaults with { Vaults = [known] } };
        var all = defaults.Seeing(new SightSentence("everything", Who.AllAgents, AccessPlace.Everywhere, Sight.Shown));
        var portal = new AccessPlace { Vault = vault, Item = _vault.EntryUuid(_login) };
        var password = portal with { Field = RequestSubject.OfField("password") };
        var commands = all.Saying(AccessActions.Commands, AccessRule.Allow);
        var neverRun = all.Saying(AccessActions.Commands, AccessRule.Block, portal);
        var folder = new AccessPlace { Vault = vault, Folder = _vault.ReadAccessPlaces().Folders.Single(pair => pair.Value.Name == _login.GroupPath).Key };
        var neverRead = all.Saying(AccessActions.Read, AccessRule.Block, portal);
        var timed = new AccessSentence("timed", Who.Agent(_tool), AccessActions.Read, password, null, AccessRule.Allow)
        {
            End = AccessEnd.At(_fixture.Clock.GetUtcNow() + _duration),
        };

        AgentRules Links(AccessRule middle) => all.Saying(AccessActions.Read, AccessRule.Allow, password)
            .Saying(AccessActions.Read, AccessRule.Allow, password with { Item = _vault.EntryUuid(_shortcut) })
            .Saying(AccessActions.Read, middle, password with { Item = _vault.EntryUuid(_middle) });

        Func<LinkedAccess, AccessSentences>[] loginsOnly =
        [
            access => Scope(access).Turn(ScopeKind.Projects, isOn: false)(access),
            access => Scope(access).Turn(ScopeKind.Logins, isOn: true)(access),
        ];

        return setting switch
        {
            Setting.Defaults => defaults,
            Setting.Everything => all,
            Setting.PickedFolder => defaults.Seeing(new SightSentence("folder", Who.AllAgents, folder, Sight.Shown)),
            Setting.PickedItem => Pressed(defaults, access => Scope(access).Pick([], [portal.Item!])(access)),
            Setting.PortalUsernameVisible => all.Saying(AccessActions.Read, AccessRule.Allow, portal with { Field = RequestSubject.OfField("username") }),
            Setting.NeverPortal => all.Saying(allUses, AccessRule.Block, portal),
            Setting.PortalPasswordAllowedButLoginsOff => defaults.Saying(AccessActions.Read, AccessRule.Allow, password),
            Setting.AllToolsPickPortalThisToolPicksMemo => Pressed(defaults,
                access => Scope(access).Pick([], [portal.Item!])(access),
                access => Scope(access, Who.Agent(_tool)).Pick([], [_vault.EntryUuid(_memo)!])(access),
                access => Scope(access, Who.Agent(_tool)) is var own ? own.Remove(own.Picks.Single(pick => pick.Id == portal.Item))(access) : access.Sentences),
            Setting.AllToolsReadPortalPasswordWithoutAsking => all.Saying(AccessActions.Read, AccessRule.Allow, password),
            Setting.NeverInProductionAllowShopCommands => defaults.Saying(AccessActions.Commands, AccessRule.Block, new AccessPlace { Stages = StageKind.Production })
                .Saying(AccessActions.Commands, AccessRule.Allow, AccessMaps.PlaceIn(_vault, vault, "shop")),
            Setting.NeverPortalButToolAllowsAllCommands => neverRun.Saying(AccessActions.Commands, AccessRule.Allow, agent: _tool),
            Setting.NeverPortalButToolAllowsPortalCommands => neverRun.Saying(AccessActions.Commands, AccessRule.Allow, portal, agent: _tool),
            Setting.AllProjectCommands => defaults.Saying(AccessActions.Commands, AccessRule.Allow, new AccessPlace { Stages = StageKind.Any }),
            Setting.AllCommandsWithToolPickingFolder => commands.Seeing(new SightSentence("own", Who.Agent(_tool), folder, Sight.Shown)),
            Setting.AllCommandsFollowingAllTools => commands,
            Setting.AskForPasswordButToolAllowsAllCommands => all.Saying(AccessActions.Commands, AccessRule.Ask, password)
                .Saying(AccessActions.Commands, AccessRule.Allow, agent: _tool),
            Setting.WideRead => all.Saying(AccessActions.Read, AccessRule.Allow),
            Setting.TimedPasswordOverNeverPortal => neverRead with
            {
                Sentences = neverRead.Sentences with { Access = [.. neverRead.Sentences.Access, timed] },
            },
            Setting.RelayOutsideScope => Links(AccessRule.Allow).Viewing("services/**"),
            Setting.NeverRelay => Links(AccessRule.Block),
            Setting.AllowEachLink => Links(AccessRule.Allow),
            Setting.LoginsOnly => Pressed(defaults, loginsOnly),
            Setting.AllToolsLoginsOnlyThisToolNotesOnly => Pressed(defaults, [.. loginsOnly,
                access => Scope(access, Who.Agent(_tool)).Turn(ScopeKind.Logins, isOn: false)(access),
                access => Scope(access, Who.Agent(_tool)).Turn(ScopeKind.Notes, isOn: true)(access)]),
            Setting.AllowCommandsWithShopChosenThenChooseBlog => Pressed(defaults,
                access => Scope(access).Choose([IdOf(access, "shop")])(access),
                access => Allowed(access, AccessNodeKind.Projects),
                access => Scope(access).Choose([IdOf(access, "shop"), IdOf(access, "blog")])(access)),
            Setting.AllowAllCommandsThenTurnLoginsOffAndOn => Pressed(defaults,
                access => Scope(access).Turn(ScopeKind.Logins, isOn: true)(access),
                access => Allowed(access, AccessNodeKind.Everything),
                access => Scope(access).Turn(ScopeKind.Logins, isOn: false)(access),
                access => Scope(access).Turn(ScopeKind.Logins, isOn: true)(access)),
            _ => throw new ArgumentOutOfRangeException(nameof(setting)),
        };
    }

    // What the person presses on the two pages, one press after another.
    private AgentRules Pressed(AgentRules rules, params Func<LinkedAccess, AccessSentences>[] presses) =>
        presses.Aggregate(rules, (held, press) => held with { Sentences = press(LinkedAccess.Read(_vault, VaultIdentity.Of(_directory, _vault.Path), held.Sentences)) });

    private AgentScopePage Scope(LinkedAccess access, Who? who = null) => new(access, who ?? Who.AllAgents, VaultContents.Read(_vault));

    private AccessSentences Allowed(LinkedAccess access, AccessNodeKind row)
    {
        AgentAccessTree tree = new(access, Who.AllAgents, VaultContents.Read(_vault), _fixture.Clock.GetUtcNow());
        return tree.Change(tree.Top().Single(node => node.Kind == row), AccessRule.Allow).Write(access);
    }

    private static string IdOf(LinkedAccess access, string project) => access.Places.First(place => place.Project == project).ProjectId;
}
