using Keypaste.Core;
using Keypaste.Core.Agents;
using Keypaste.Core.Clients;
using Keypaste.Core.Linking;
using Keypaste.Core.Tests;
using Keypaste.Desktop.Resources;
using Keypaste.Desktop.Session;
using Keypaste.Desktop.ViewModels.Agents;
using Keypaste.Local;
using Xunit;

namespace Keypaste.Desktop.Tests.Views.Agents;

/// <summary>
/// What the screens for agents are answered by, with the drawings' sample: the real engine over sentences held in memory, a made-up vault,
/// and tools that only note what they were asked.
/// </summary>
internal sealed class AgentsSample : IAgentAccess, IAgentTools, IDisposable
{
    internal const string Services = "keypaste-services";
    internal const string Claude = McpClient.ClaudeCodeId;

    internal static readonly McpClientMachine Computer = McpClientMachine.From(name => name == "HOME" ? "/Users/sam" : null, McpClientPlatform.MacOS);

    /// <summary>The link the Linux download starts keypaste through, not made yet.</summary>
    internal static readonly McpBridgeLink LinkToMake = new(FakeCliLink.At(CliLinkState.Absent, location: "/home/sam/.local/bin/keypaste"), "/home/sam/keypaste.AppImage", McpLinkChange.Create, Was: null);

    /// <summary>The question Claude Code asks by itself, which nothing stops.</summary>
    internal static readonly ToolQuestion OwnQuestion = new(
        "~/.claude/settings.json",
        new McpOwnQuestion(McpOwnQuestionFormat.AllowedTools, "/Users/sam/.claude/settings.json", IsStopped: false).Lines,
        IsStopped: false,
        () => Task.FromResult<string?>(null));

    /// <summary>The same question while Claude Code's file stops it.</summary>
    internal static readonly ToolQuestion StoppedQuestion = OwnQuestion with
    {
        Lines = new McpOwnQuestion(McpOwnQuestionFormat.AllowedTools, "/Users/sam/.claude/settings.json", IsStopped: true).Removed,
        IsStopped = true,
    };

    internal static readonly DateTimeOffset Now = new(2026, 12, 24, 14, 20, 0, TimeSpan.Zero);

    private readonly List<ConnectedAgent> _agents = [];
    private readonly List<AgentDeed> _deeds = [];

    internal AgentsSample(params string[] otherProjects)
    {
        // As a new vault is, where no value is read into the conversation.
        Access.Keep(AccessSentences.Defaults);
        Database = Access.Key(Services, "dev", "DATABASE_URL");
        Access.Key(Services, "prod", "DATABASE_URL");

        foreach (var project in otherProjects)
        {
            Access.Key(project, "dev", "PORT");
        }

    }

    public event EventHandler? Changed;

    internal AccessVault Access { get; } = new();

    internal AskedKey Database { get; }

    internal ManualClock Clock { get; } = new(Now) { Zone = TimeZoneInfo.Utc };

    /// <summary>Why the next save fails, or null for one that works.</summary>
    internal string? SaveProblem { get; set; }

    /// <summary>Why running a plan fails, or null for one that works.</summary>
    internal string? ConnectProblem { get; set; }

    /// <summary>What the tools were asked, in order.</summary>
    internal List<string> Asked { get; } = [];

    public LinkedAccess Current => Access.Current;

    public IReadOnlyList<AskedPlace> Places => Access.Places;

    public IReadOnlyList<ConnectedAgent> Agents => _agents;

    public string RulesProblem { get; set; } = string.Empty;

    public AgentsRefusal? Refusal { get; set; }

    public MovedVault? Moved { get; set; }

    public string? WhyNotKept { get; set; }

    /// <summary>What the person said of a vault that moved, in order.</summary>
    internal List<bool> SaidMoved { get; } = [];

    public ValueTask<string?> SettleMoveAsync(bool isMoved)
    {
        SaidMoved.Add(isMoved);

        if (SaveProblem is null)
        {
            Moved = null;
            Changed?.Invoke(this, EventArgs.Empty);
        }

        return new(SaveProblem);
    }

    public IReadOnlyList<string> NotConnectedHere { get; set; } = [];

    public VaultContents Contents => VaultContents.Read(Access.Vault) with { KeysNotSecret = KeysNotSecret };

    /// <summary>How many keys are marked not secret.</summary>
    internal int KeysNotSecret { get; set; }

    public IReadOnlyList<AgentTool> Tools { get; } = AgentTools.For(McpClientPlatform.MacOS);

    /// <summary>Why a tool can't be added, or null where it can.</summary>
    internal string? PlanProblem { get; set; }

    public LinkedAccess Read(AccessSentences sentences) => Access.Read(sentences);

    public IReadOnlyList<AgentDeed> Today(string? agent) => _deeds;

    public ValueTask<string?> SaveAsync(Func<LinkedAccess, AccessSentences> change, AgentStanding? shown = null)
    {
        Shown = shown;

        if (SaveProblem is { } problem)
        {
            return new(problem);
        }

        Access.Keep(change(Current));
        Changed?.Invoke(this, EventArgs.Empty);
        return new((string?)null);
    }

    /// <summary>What the last change said the person was told of its agent.</summary>
    internal AgentStanding? Shown { get; private set; }

    /// <summary>The tools whose maker the made-up computer can check.</summary>
    internal HashSet<string> CheckedMakers { get; } = [Claude, "codex"];

    public bool CanCheckMaker(string agent) => CheckedMakers.Contains(agent);

    public ValueTask<string?> LetAnyProgramAsync(string agent, bool isAny)
    {
        if (SaveProblem is null)
        {
            var known = _agents.Single(each => each.Name == agent);
            Set(known with { Standing = known.Standing! with { IsAnyProgram = isAny, Allows = isAny ? AllowHolds.ForAnyProgram : AllowHolds.NotConnected } });
        }

        return new(SaveProblem);
    }

    public ValueTask<string?> ConnectAsync(string agent, Func<LinkedAccess, AccessSentences?> change)
    {
        if (change(Current) is not { } sentences)
        {
            return new(Strings.WhatItWouldGetHasChanged);
        }

        Connected.Add(agent);
        return SaveAsync(_ => sentences);
    }

    public bool HasUnnamed { get; set; }

    /// <summary>The agents connected in the vault, in order.</summary>
    internal List<string> Connected { get; } = [];

    /// <summary>The question a tool asks by itself, or null for one that can't be stopped.</summary>
    internal ToolQuestion? Question { get; set; }

    /// <summary>The link the tools are to start keypaste through and that isn't made yet, or null for none.</summary>
    internal McpBridgeLink? Link { get; init; }

    public Task<(ToolPlan? Plan, string? Problem)> PlanAsync(AgentTool tool) => PlanAsync(tool, repairs: false);

    public Task<(ToolPlan? Plan, string? Problem)> PlanRepairAsync(AgentTool tool) => PlanAsync(tool, repairs: true);

    public (ToolPlan? Plan, string? Problem) PlanByHand(string name) => (AgentTools.ByHand(Registration(name), Link), null);

    public Task<ToolQuestion?> QuestionAsync(AgentTool tool) => Reading ?? Task.FromResult(Question);

    /// <summary>A look at a tool's file that is still under way, or null for one that ends at once.</summary>
    internal Task<ToolQuestion?>? Reading { get; set; }

    // Made by the real engine for a made-up Mac with every tool on it, and running it only notes that it ran.
    private Task<(ToolPlan? Plan, string? Problem)> PlanAsync(AgentTool tool, bool repairs)
    {
        if (PlanProblem is { } problem)
        {
            return Task.FromResult<(ToolPlan?, string?)>((null, problem));
        }

        var client = McpClientCatalog.Find(tool.Id)!;
        Assert.True(McpClientSetup.TryConnect(client, Found(client), Registration(client.Id), Link, out var plan, out var error), error);
        return Task.FromResult<(ToolPlan?, string?)>((AgentTools.Describe(repairs ? plan : plan.WithoutClearing(), Computer, Run), null));

        Task<string?> Run()
        {
            Asked.Add($"{(repairs ? "repair" : "connect")} {tool.Name}");

            if (ConnectProblem is null)
            {
                Set(new ConnectedAgent(tool.Id, tool.Id, AgentPresence.NotLoaded));
            }

            return Task.FromResult(ConnectProblem);
        }
    }

    private McpServerRegistration Registration(string name)
    {
        McpServerCommand server = new(Link?.Link.LinkPath ?? "/usr/local/bin/keypaste", [McpServerLocator.BridgeArgument]);
        Assert.True(McpServerRegistration.TryCreate(server, McpServerPins.EveryVault, name, [], out var registration, out var error), error);
        return registration;
    }

    /// <summary>Whether the tools' own question is stopped, which a removal starts again.</summary>
    internal bool IsQuestionStopped { get; init; }

    public Task<(ToolRemoval? Removal, string? Problem)> PlanRemovalAsync(AgentTool tool)
    {
        var client = McpClientCatalog.Find(tool.Id)!;
        var found = Found(client) with { OwnQuestion = IsQuestionStopped ? new McpOwnQuestion(client.OwnQuestion!.Value, client.OwnQuestionFile!(Computer)!, IsStopped: true) : null };
        List<string> line = [.. Registration(client.Id).CommandLine()];
        McpEntryReading reading = new(McpEntryPresence.Present, client.Configuration!.PathOn(Computer), Reason: null) { Launch = new McpEntryLaunch(line[0], line[1..]) };
        return Task.FromResult<(ToolRemoval?, string?)>((AgentTools.Describe(McpClientSetup.Remove(client, found, reading), found, reading, Computer, Run), null));

        Task<string?> Run()
        {
            Asked.Add($"disconnect {tool.Name}");
            return Task.FromResult(ConnectProblem);
        }
    }

    public ValueTask<string?> DisconnectAsync(string agent)
    {
        Disconnected.Add(agent);
        Drop(agent);
        return new((string?)null);
    }

    /// <summary>The agents disconnected, in order.</summary>
    internal List<string> Disconnected { get; } = [];

    private static McpClientDetection Found(McpClient client) => new(
        McpClientPlatform.MacOS,
        Found: true,
        client.Executable is { } command ? new McpClientProgram($"/usr/local/bin/{command}", []) : null,
        client.Executable is null ? client.Configuration!.PathOn(Computer) : null,
        Problem: null);

    /// <summary>One agent, in a session, as most of the drawings show it.</summary>
    internal AgentsSample WithClaude(AgentPresence presence = AgentPresence.InSession)
    {
        Set(new ConnectedAgent(Claude, McpClient.ClaudeCodeId, presence) { Folder = "~/code/keypaste-services" });
        return this;
    }

    /// <summary>The drawings' three agents, with production refused to one of them.</summary>
    internal AgentsSample WithThree()
    {
        WithClaude();
        Set(new ConnectedAgent("cursor", "cursor", AgentPresence.Seen));
        Set(new ConnectedAgent("codex", "codex", AgentPresence.Seen));
        return this;
    }

    /// <summary>What the drawings' agent did today.</summary>
    /// <param name="made">Whether making a secret is among it.</param>
    internal AgentsSample WithDeeds(bool made = false)
    {
        AgentDeed Used(string words, string name, int minutes) => new([new Word(words), new Word(name, IsName: true)], Now.AddMinutes(-minutes));
        _deeds.AddRange(
        [
            .. made ? [Used("Saved ", "STRIPE_KEY", 2), Used("3 commands used ", "DATABASE_URL", 8)] : (IEnumerable<AgentDeed>)[Used("3 commands used ", "DATABASE_URL", 2), Used("A web request used ", "RESEND_API_KEY", 8)],
            new([new Word("Denied "), new Word("VERCEL_TOKEN", IsName: true)], new DateTimeOffset(2026, 12, 24, 9, 38, 0, TimeSpan.Zero)),
        ]);
        return this;
    }

    /// <summary>Keeps an answer for keys in an environment.</summary>
    internal AgentsSample Keep(Who who, string environment, AccessRule answer, AccessEnd? end = null, string project = Services)
    {
        var place = Access.Place(project, environment);
        AccessPlace at = new() { Vault = Current.Vault, Project = place.ProjectId, Stage = place.EnvironmentId, Names = new ProjectNames(place.Project, place.Environment) };
        Access.Keep(Current.With(new AccessSentence(AccessStatement.NewId(), who, AccessActions.Use, at, null, answer) { End = end }));
        Changed?.Invoke(this, EventArgs.Empty);
        return this;
    }

    /// <summary>One agent whose maker nobody can check, as the vault's rules say of it.</summary>
    /// <param name="name">Its name.</param>
    /// <param name="allows">What an Allow set now would hold for.</param>
    /// <param name="confirmed">What the person said of it.</param>
    internal AgentsSample WithHelper(AllowHolds allows = AllowHolds.ForThisRun, AgentConfirmation confirmed = AgentConfirmation.Yes, string name = "my-helper")
    {
        var runs = allows switch { AllowHolds.NotConnected => 0, AllowHolds.SeveralConnected => 2, _ => 1 };
        Set(new ConnectedAgent(name, null, runs > 0 ? AgentPresence.InSession : AgentPresence.Seen)
        {
            Folder = "~/code/keypaste-services",
            Maker = AgentMaker.Unknown,
            Standing = new AgentStanding(name, confirmed, allows) { CanBeAnyProgram = true, IsAnyProgram = allows == AllowHolds.ForAnyProgram, Connected = runs, Run = allows == AllowHolds.ForThisRun ? 4001 : null, NextRun = allows == AllowHolds.ForThisRun ? new InputPeer(4001, 1, null) : null },
        });
        return this;
    }

    /// <summary>Puts an agent in the list, or what is known of it now in its place.</summary>
    internal void Set(ConnectedAgent agent)
    {
        var at = _agents.FindIndex(known => known.Name == agent.Name);

        if (at < 0)
        {
            _agents.Add(agent);
        }
        else
        {
            _agents[at] = agent;
        }

        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>An item in no project, which its rows name.</summary>
    internal AskedKey Northwind(string folder = "Work") => Access.Login(folder, "Northwind");

    /// <summary>Adds items outside projects, of one kind and in one folder.</summary>
    internal AgentsSample Holding(ItemKind kind, string folder, params string[] titles)
    {
        foreach (var title in titles)
        {
            Access.Vault.AddEntry(new VaultEntry { GroupPath = folder, Title = title, Password = "made up", Kind = kind });
        }

        Access.Keep(Current.Sentences);
        return this;
    }

    /// <summary>The drawings' vault: its folders, a kind of each, and items up to 341.</summary>
    internal AgentsSample Filled()
    {
        Holding(ItemKind.Login, "Host", [.. Enumerable.Range(1, 7).Select(number => $"host-{number}.example"), "northwind.dev"]);
        Holding(ItemKind.SecureNote, "CV", [.. Enumerable.Range(1, 9).Select(number => $"CV {number}")]);
        Holding(ItemKind.Login, "imports", [.. Enumerable.Range(1, 7).Select(number => $"import-{number}.example")]);
        Holding(ItemKind.Card, string.Empty, "Travel card");
        Holding(ItemKind.Database, string.Empty, "Postgres - Default");
        Holding(ItemKind.SshKey, string.Empty, "Deploy key");
        return Holding(ItemKind.Login, string.Empty, [.. Enumerable.Range(1, 341 - Contents.Items.Count).Select(number => $"login-{number}.example")]);
    }

    /// <summary>Changes what an agent, or all of them, can find, as its page does.</summary>
    internal AgentsSample Scope(Who who, Func<AgentScopePage, Func<LinkedAccess, AccessSentences>> change)
    {
        Access.Keep(change(new AgentScopePage(this, who, Contents))(Current));
        Changed?.Invoke(this, EventArgs.Empty);
        return this;
    }

    /// <summary>Changes the answer of a row that always shows, as its page does.</summary>
    internal AgentsSample Answer(Who who, AccessNodeKind kind, AccessRule answer, AccessEnd? end = null)
    {
        AgentAccessTree tree = new(this, who, Contents, Now);
        Access.Keep(tree.Change(tree.Top().First(row => row.Kind == kind), answer, end).Write(Current));
        Changed?.Invoke(this, EventArgs.Empty);
        return this;
    }

    /// <summary>Sets everything to Never for names nothing may be connected by, or for every tool with no name.</summary>
    internal AgentsSample Refusing(params Who[] tools)
    {
        foreach (var who in tools)
        {
            Access.Keep(Current.With(new AccessSentence(AccessStatement.NewId(), who, AgentAccessTree.Every, new AccessPlace { Vault = Current.Vault }, null, AccessRule.Block)));
        }

        Changed?.Invoke(this, EventArgs.Empty);
        return this;
    }

    /// <summary>Takes an agent out.</summary>
    internal void Drop(string name)
    {
        _agents.RemoveAll(agent => agent.Name == name);
        Changed?.Invoke(this, EventArgs.Empty);
    }

    public void Dispose() => Access.Dispose();
}
