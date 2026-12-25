using Keypaste.Core.Clients;
using Keypaste.Core.Home;
using Keypaste.Desktop.Resources;
using Keypaste.Desktop.Session;

namespace Keypaste.Desktop.ViewModels.Agents;

/// <summary>The AI tools of this computer, added through the plan that <see cref="ConnectClientViewModel"/> composes and runs.</summary>
internal sealed class AgentTools : IAgentTools, IDisposable
{
    private readonly AppVaultSession _session;
    private readonly ClientConnector _connector;
    private readonly Action _changed;
    private readonly Action<ConnectedAgent> _repair;
    private readonly Action<ConnectedAgent> _disconnect;
    private ConnectClientViewModel? _connecting;

    /// <param name="session">The vault the tools are connected to.</param>
    /// <param name="connector">The machine, the tools' own commands, the bridge and the check.</param>
    /// <param name="changed">Called once a tool's settings may have changed.</param>
    /// <param name="repair">Opens what checks and mends a connection.</param>
    /// <param name="disconnect">Opens what takes keypaste out of a tool.</param>
    internal AgentTools(AppVaultSession session, ClientConnector connector, Action changed, Action<ConnectedAgent> repair, Action<ConnectedAgent> disconnect)
    {
        (_session, _connector, _changed, _repair, _disconnect) = (session, connector, changed, repair, disconnect);
        Tools = For(connector.Machine.Platform);
    }

    public IReadOnlyList<AgentTool> Tools { get; }

    /// <summary>The tools that run on a system, as the catalog orders them.</summary>
    internal static IReadOnlyList<AgentTool> For(McpClientPlatform platform) =>
        [.. McpClientCatalog.For(platform).Select(client => new AgentTool(client.Id, client.DisplayName, client.LoadCommand))];

    public async Task<(ToolPlan? Plan, string? Problem)> PlanAsync(AgentTool tool)
    {
        _connecting?.Dispose();
        ConnectClientViewModel connecting = new(_session, _connector, McpClientCatalog.Find(tool.Id)!, removes: false, _changed) { ClearsOnlyWhatIsThere = true };
        _connecting = connecting;
        await connecting.PreviewAsync();

        return connecting.Plan is { } plan
            ? (Describe(plan, _connector.Machine, connecting.OwnQuestion, stops => RunAsync(connecting, stops)), null)
            : (null, connecting.Message);
    }

    public string LinesFor(string name) => ConnectSheetViewModel.ServerLines(name);

    public void Repair(ConnectedAgent agent) => _repair(agent);

    public void Disconnect(ConnectedAgent agent) => _disconnect(agent);

    public void Dispose() => _connecting?.Dispose();

    /// <summary>Puts a plan into the words the connect sheet shows and copies.</summary>
    /// <param name="plan">The plan.</param>
    /// <param name="machine">Whose home folder.</param>
    /// <param name="question">Where the tool's own question can be stopped, or null.</param>
    /// <param name="run">Runs the same plan.</param>
    internal static ToolPlan Describe(McpSetupPlan plan, McpClientMachine machine, McpOwnQuestion? question, Func<bool, Task<ToolSetUp>> run)
    {
        var client = plan.Client;
        var edit = plan.Steps.OfType<McpConfigEdit>().FirstOrDefault();
        var link = plan.Steps.OfType<McpBridgeLink>().FirstOrDefault();
        var commands = plan.Steps.OfType<McpClientCommand>().ToList();
        var lines = edit is null ? string.Join('\n', commands.Select(command => command.Display)) : LinesOf(edit);
        var copyProblem = link is not null ? UseText.OnlyKeypasteCanMake(HomeFolder.Shorten(link.Link.LinkPath, machine.Home))
            : commands.All(command => command.CanBePasted) ? null
            : Strings.TerminalsReadThisCommandDifferently;

        return new ToolPlan(lines, edit is null ? null : HomeFolder.Shorten(edit.Path, machine.Home), run)
        {
            Also = string.Join('\n', plan.Steps.Where(step => step is McpBridgeLink or McpOwnQuestionEdit).Select(step => step.Display)),
            CopyProblem = copyProblem,
            Prompt = copyProblem is null && client.CanSetItselfUp ? UseText.SetUpPrompt(lines, edit?.Path, client.LoadStep) : null,
            Next = client.LoadStep,
            OwnQuestion = question is { IsStopped: false } ? new ToolQuestion(McpOwnQuestion.Offer([client.DisplayName]), question.Edit(stops: true).Display) : null,
        };
    }

    private static string LinesOf(McpConfigEdit edit) =>
        $"\"{edit.ServersKey}\": {{\n  \"{McpClientCatalog.ServerName}\": {ConnectSheetViewModel.OneLine(edit.Entry)}\n}}";

    private static async Task<ToolSetUp> RunAsync(ConnectClientViewModel connecting, bool stopsOwnQuestion)
    {
        connecting.StopsOwnQuestion = stopsOwnQuestion;
        await connecting.ConfirmCommand.ExecuteAsync(null);

        return new ToolSetUp(
            connecting.Registered is null ? connecting.Message : connecting.Reaches ? null : connecting.CheckMessage,
            connecting.OwnQuestionProblem);
    }
}
