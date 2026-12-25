using Keypaste.Core;
using Keypaste.Core.Agents;
using Keypaste.Core.Home;
using Xunit;

namespace Keypaste.Processes.Tests;

/// <summary>Several keypaste processes changing one vault's agent rules at once each keep their change.</summary>
[Trait("Level", "Process")]
public sealed class AgentRulesWriteTests
{
    [Fact]
    public void Every_process_changing_the_rules_at_once_keeps_its_change()
    {
        using var workspace = new Workspace();
        var rules = AgentRulesFile.For(workspace.Home, VaultIdentity.Of(workspace.Home, workspace.Vault));
        Directory.CreateDirectory(Path.GetDirectoryName(rules.Path)!);
        string[] agents = [.. Enumerable.Range(1, 6).Select(number => $"agent-{number}")];
        List<RunningProcess> running = [];

        try
        {
            // Held until every process has had time to reach it, so their changes meet.
            using (new FileStream(rules.Path + ".lock", FileMode.OpenOrCreate, FileAccess.Write, FileShare.None))
            {
                running.AddRange(agents.Select(agent => RunningProcess.Start(Built.Keypaste, workspace.Environment, "agents", "set", agent, "note=block", "--vault", workspace.Vault)));
                Thread.Sleep(TimeSpan.FromSeconds(4));
                Assert.False(File.Exists(rules.Path), "a process wrote the rules while another held their lock");
            }

            Assert.All(running, run => Assert.True(run.WaitForExit() == 0, string.Join('\n', run.Error)));
        }
        finally
        {
            running.ForEach(run => run.Dispose());
        }

        Assert.True(rules.TryRead(out var held, out var problem), problem);
        Assert.All(agents, agent => Assert.Equal(AccessRule.Block, held.RuleFor(new RuledType(FieldType.Note), agent)));
    }
}
