using Keypaste.Core.Agents;
using Keypaste.Core.Home;
using Xunit;

namespace Keypaste.Processes.Tests;

/// <summary>Several keypaste processes disconnecting agents at once each keep their change.</summary>
[Trait("Level", "Process")]
public sealed class AgentRulesWriteTests
{
    [Fact]
    public void Every_process_disconnecting_an_agent_at_once_keeps_its_change()
    {
        using var workspace = new Workspace();
        var ids = Path.Combine(Path.GetDirectoryName(KeypasteHome.HomeIdPath(workspace.Home))!, "agent-connections.json");
        Directory.CreateDirectory(Path.GetDirectoryName(ids)!);
        string[] agents = [.. Enumerable.Range(1, 6).Select(number => $"agent-{number}")];
        List<RunningProcess> running = [];

        try
        {
            // Held until every process has had time to reach it, so their changes meet.
            using (new FileStream(ids + ".lock", FileMode.OpenOrCreate, FileAccess.Write, FileShare.None))
            {
                running.AddRange(agents.Select(agent => RunningProcess.Start(Built.Keypaste, workspace.Environment, "agents", "rm", agent)));
                Thread.Sleep(TimeSpan.FromSeconds(4));
                Assert.False(File.Exists(ids), "a process wrote the IDs while another held their lock");
            }

            Assert.All(running, run => Assert.True(run.WaitForExit() == 0, string.Join('\n', run.Error)));
        }
        finally
        {
            running.ForEach(run => run.Dispose());
        }

        var connections = AgentConnections.In(workspace.Home);
        Assert.All(agents, agent => Assert.True(connections.Knows(agent), agent));
    }
}
