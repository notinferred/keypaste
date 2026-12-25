using System.Diagnostics.CodeAnalysis;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using Keypaste.Core.Clients;
using Keypaste.Core.Home;
using Keypaste.Core.Install;
using Keypaste.Desktop.Resources;
using Keypaste.Desktop.Session;

namespace Keypaste.Desktop.ViewModels.Agents;

/// <summary>The AI tools of this computer, set up through the plans core composes and runs.</summary>
internal sealed class AgentTools : IAgentTools, IDisposable
{
    private static readonly JsonSerializerOptions _relaxed = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    private readonly AppVaultSession _session;
    private readonly ClientConnector _connector;
    private readonly Action _changed;
    private readonly CancellationTokenSource _closing = new();
    private bool _disposed;
    private readonly CancellationToken _closed;

    /// <param name="session">The open vault.</param>
    /// <param name="connector">The machine, the tools' own commands, the bridge and the check.</param>
    /// <param name="changed">Called once a tool's settings may have changed.</param>
    internal AgentTools(AppVaultSession session, ClientConnector connector, Action changed)
    {
        (_session, _connector, _changed) = (session, connector, changed);
        _closed = _closing.Token;
        Tools = For(connector.Machine.Platform);
    }

    public IReadOnlyList<AgentTool> Tools { get; }

    /// <summary>The tools that run on a system, as the catalog orders them.</summary>
    internal static IReadOnlyList<AgentTool> For(McpClientPlatform platform) =>
        [.. McpClientCatalog.For(platform).Select(client => new AgentTool(client.Id, client.DisplayName, client.LoadCommand))];

    public Task<(ToolPlan? Plan, string? Problem)> PlanAsync(AgentTool tool) => PlanAsync(McpClientCatalog.Find(tool.Id)!, repairs: false);

    public Task<(ToolPlan? Plan, string? Problem)> PlanRepairAsync(AgentTool tool) => PlanAsync(McpClientCatalog.Find(tool.Id)!, repairs: true);

    public (ToolPlan? Plan, string? Problem) PlanByHand(string name) => TryRegister(name, out var registration, out var link, out var problem)
        ? (ByHand(registration, link), null)
        : (null, problem);

    public async Task<ToolQuestion?> QuestionAsync(AgentTool tool)
    {
        var client = McpClientCatalog.Find(tool.Id)!;
        var machine = _connector.Machine;
        return await Task.Run(() => McpOwnQuestion.Read(client, machine)) is { } question
            ? new ToolQuestion(HomeFolder.Shorten(question.Path, machine.Home), question.IsStopped ? question.Removed : question.Lines, question.IsStopped, ChangeAsync)
            : null;

        async Task<string?> ChangeAsync()
        {
            var result = await Task.Run(() => McpClientSetup.Apply(new McpSetupPlan(client, McpSetupAction.Connect, [question.Edit(stops: !question.IsStopped)]), _connector.Runner));
            return result.OwnQuestionProblem is { } why ? SetupWords.Sentence(why) : null;
        }
    }

    public async Task<(ToolRemoval? Removal, string? Problem)> PlanRemovalAsync(AgentTool tool)
    {
        var client = McpClientCatalog.Find(tool.Id)!;
        var machine = _connector.Machine;
        var (detection, reading) = await Task.Run(() => (McpClientSetup.Detect(client, machine, _connector.Runner), McpClientConfig.Read(client, machine)));

        if (!detection.Found)
        {
            return (null, SetupWords.NotFound(client, detection));
        }

        if (detection.Problem is { } problem)
        {
            return (null, SetupWords.Sentence(problem));
        }

        var plan = McpClientSetup.Remove(client, detection, reading);
        return (plan.IsNotConnected ? null : Describe(plan, detection, reading, machine, () => RunAsync(plan)), null);
    }

    public void Dispose()
    {
        if (!_disposed)
        {
            _disposed = true;
            _closing.Cancel();
            _closing.Dispose();
        }
    }

    /// <summary>Puts a plan into the words the sheet shows and copies.</summary>
    /// <param name="plan">The plan.</param>
    /// <param name="machine">Whose home folder.</param>
    /// <param name="run">Runs the same plan.</param>
    internal static ToolPlan Describe(McpSetupPlan plan, McpClientMachine machine, Func<Task<string?>> run)
    {
        var client = plan.Client;
        var edit = plan.Steps.OfType<McpConfigEdit>().FirstOrDefault();
        var link = plan.Steps.OfType<McpBridgeLink>().FirstOrDefault();
        var commands = plan.Steps.OfType<McpClientCommand>().ToList();
        var lines = edit is null ? string.Join('\n', commands.Select(command => command.Display)) : LinesOf(edit.ServersKey, edit.Entry!);
        var canCopy = link is null && commands.All(command => command.CanBePasted);

        return new ToolPlan(lines, edit is null ? null : HomeFolder.Shorten(edit.Path, machine.Home), run)
        {
            Shown = edit is null ? string.Join('\n', commands.Select(command => command.DisplayOverLines)) : lines,
            Link = link is { Change: McpLinkChange.Create } made ? made.Link.LinkPath : null,
            Also = string.Join('\n', plan.Steps.Where(step => step is McpBridgeLink { Change: not McpLinkChange.Create } or McpOwnQuestionEdit).Select(step => step.Display)),
            CanCopy = canCopy,
            Prompt = canCopy && client.CanSetItselfUp ? UseText.SetUpPrompt(lines, edit?.Path, client.LoadStep) : null,
            Next = client.LoadStep,
        };
    }

    /// <summary>Puts a removal into what the sheet shows and copies.</summary>
    /// <param name="plan">The plan.</param>
    /// <param name="detection">What was found of the tool.</param>
    /// <param name="reading">What its settings hold for keypaste.</param>
    /// <param name="machine">Whose home folder.</param>
    /// <param name="run">Runs the same plan.</param>
    internal static ToolRemoval Describe(McpSetupPlan plan, McpClientDetection detection, McpEntryReading reading, McpClientMachine machine, Func<Task<string?>> run)
    {
        var command = plan.Steps.OfType<McpClientCommand>().FirstOrDefault();
        List<RemovedLines> files = [];

        if (plan.Steps.OfType<McpConfigEdit>().FirstOrDefault() is { } edit)
        {
            files.Add(new RemovedLines(HomeFolder.Shorten(edit.Path, machine.Home), EntryOf(reading.Launch, plan.Client.TypedEntry)));
        }

        if (plan.Steps.OfType<McpOwnQuestionEdit>().Any() && detection.OwnQuestion is { } question)
        {
            files.Add(new RemovedLines(HomeFolder.Shorten(question.Path, machine.Home), question.Removed));
        }

        return new ToolRemoval(command?.Display, files, run) { CanCopy = command is null || command.CanBePasted };
    }

    /// <summary>What a tool keypaste doesn't know gets, for its person to add.</summary>
    /// <param name="registration">What it starts.</param>
    /// <param name="link">The link it starts keypaste through where that isn't made yet, or null.</param>
    internal static ToolPlan ByHand(McpServerRegistration registration, McpBridgeLink? link)
    {
        var lines = LinesOf("mcpServers", registration.FileEntry(typed: false));

        return new ToolPlan(lines, File: null, MakeLinkAsync)
        {
            Link = link?.Link.LinkPath,
            Prompt = UseText.SetUpPrompt(lines, Strings.YourSettings, Strings.RestartTheTool),
            Next = Strings.RestartTheTool,
        };

        async Task<string?> MakeLinkAsync() =>
            link is not null && await Task.Run(() => McpClientSetup.Apply(link)) is { Status: not McpSetupStatus.Done } failed ? SetupWords.LinkFailed(link, failed) : null;
    }

    private async Task<(ToolPlan? Plan, string? Problem)> PlanAsync(McpClient client, bool repairs)
    {
        if (!TryRegister(client.Id, out var registration, out var link, out var problem))
        {
            return (null, problem);
        }

        var machine = _connector.Machine;
        var (detection, holdsNone) = await Task.Run(() => (
            McpClientSetup.Detect(client, machine, _connector.Runner),
            !repairs && McpClientConfig.Read(client, machine).Presence == McpEntryPresence.Absent));

        if (!detection.Found)
        {
            return (null, SetupWords.NotFound(client, detection));
        }

        if (!McpClientSetup.TryConnect(client, detection, registration, link, out var whole, out var refusal))
        {
            return (null, SetupWords.Sentence(refusal));
        }

        var plan = holdsNone ? whole.WithoutClearing() : whole;
        return (Describe(plan, machine, () => RunAsync(plan)) with { CheckAsync = () => CheckAsync(client, registration) }, null);
    }

    // What a tool is told to start, reaching every vault wherever keypaste keeps its usual home and pipes; elsewhere only a vault named reaches its app.
    private bool TryRegister(string name, [NotNullWhen(true)] out McpServerRegistration? registration, out McpBridgeLink? link, [NotNullWhen(false)] out string? problem)
    {
        (registration, link) = (null, null);
        var found = _connector.FindServer();

        if (found.Target is not { } target)
        {
            problem = SetupWords.Sentence(found.Error ?? $"{CliProgram.FileName} was not found");
            return false;
        }

        IReadOnlyList<string> opened = _session.VaultPath is { } vault ? [vault] : [];

        if (!McpServerLocator.TryPinAllVaults(_connector.Machine, _session.Home, _connector.ApproverOverride, out var pins)
            && !McpServerLocator.TryPin(_connector.Machine, _session.Home, _connector.ApproverOverride, opened, chosenVault: null, out pins))
        {
            problem = Strings.VaultIsLocked;
            return false;
        }

        if (!McpServerRegistration.TryCreate(target.Server, pins, name, [], out registration, out var error))
        {
            problem = SetupWords.Sentence(error);
            return false;
        }

        (link, problem) = (target.Link, null);
        return true;
    }

    private async Task<string?> RunAsync(McpSetupPlan plan)
    {
        var result = await Task.Run(() => McpClientSetup.Apply(plan, _connector.Runner));
        _changed();
        return result.Status == McpSetupStatus.Done ? result.OwnQuestionProblem is { } why && plan.Action == McpSetupAction.Remove ? SetupWords.Sentence(why) : null
            : SetupWords.WhyNot(plan, result);
    }

    private async Task<string?> CheckAsync(McpClient client, McpServerRegistration registration)
    {
        await using var check = await Task.Run(() => _connector.StartCheck(registration));

        if (check is null)
        {
            return SetupWords.CantStart(client, registration);
        }

        try
        {
            return (await check.ListAsync(_closed)).Problem is { } problem ? SetupWords.CantReach(client, problem) : null;
        }
        catch (OperationCanceledException) when (_closed.IsCancellationRequested)
        {
            return null;
        }
    }

    private static string EntryOf(McpEntryLaunch? launch, bool typed) => launch is null
        ? $"\"{McpClientCatalog.ServerName}\": {{ … }}"
        : EntryLines(
        [
            .. typed ? [KeyValuePair.Create("type", (JsonNode?)"stdio")] : (IEnumerable<KeyValuePair<string, JsonNode?>>)[],
            KeyValuePair.Create("command", (JsonNode?)launch.Command),
            KeyValuePair.Create("args", (JsonNode?)new JsonArray([.. launch.Arguments.Select(argument => (JsonNode?)argument)])),
        ]);

    private static string LinesOf(string serversKey, JsonObject entry) =>
        $"\"{serversKey}\": {{\n  {EntryLines(entry).Replace("\n", "\n  ", StringComparison.Ordinal)}\n}}";

    // Each option after the first starts a line of its own under the first argument.
    private static string EntryLines(IEnumerable<KeyValuePair<string, JsonNode?>> entry)
    {
        List<string> members = [];

        foreach (var (key, value) in entry)
        {
            var name = $"  {Quoted(key)}: ";
            members.Add(name + (value is JsonArray words ? OverLines(words, name.Length + 1) : value!.ToJsonString(_relaxed)));
        }

        return $"\"{McpClientCatalog.ServerName}\": {{\n{string.Join(",\n", members)}\n}}";
    }

    private static string Quoted(string text) => $"\"{JsonEncodedText.Encode(text, JavaScriptEncoder.UnsafeRelaxedJsonEscaping).Value}\"";

    private static string OverLines(JsonArray words, int indent)
    {
        List<List<string>> lines = [[]];
        var hasOption = false;

        foreach (var word in words.Select(word => (string)word!))
        {
            if (word.StartsWith("--", StringComparison.Ordinal))
            {
                if (hasOption)
                {
                    lines.Add([]);
                }

                hasOption = true;
            }

            lines[^1].Add(Quoted(word));
        }

        return $"[{string.Join(",\n" + new string(' ', indent), lines.Select(line => string.Join(", ", line)))}]";
    }
}
