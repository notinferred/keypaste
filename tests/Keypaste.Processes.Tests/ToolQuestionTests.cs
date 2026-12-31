using System.Text.Json.Nodes;
using Keypaste.Access;
using Keypaste.Core.Agents;
using Keypaste.Core.Home;
using Keypaste.Core.Tests;
using Xunit;

namespace Keypaste.Processes.Tests;

/// <summary>A tool an earlier keypaste connected by its name alone asks through a built <c>keypaste mcp</c>, and the app's own window asks once whether it is still the person's.</summary>
[Trait("Level", "Process")]
public sealed class ToolQuestionTests
{
    private const string _helper = "my-helper";
    private const string _entry = "env/ci/DEPLOY_KEY";
    private const string _secret = "SENTINEL-QUESTION-PASSWORD-91c2";

    [Theory]
    [InlineData("yes")]
    [InlineData("no")]
    public void The_first_request_asks_once_and_the_answer_is_kept(string answer)
    {
        using var workspace = new Workspace();
        workspace.Add(_entry, _secret);
        ConnectByNameAlone(workspace);
        using var app = HeldApp.Hold(workspace);
        using var bridge = McpBridge.Start(workspace, label: _helper);

        var first = Ask();
        Assert.Contains($"title=Is this still your {_helper}? about=Any program can use this name.", app.WaitFor("^tool-question title="), StringComparison.Ordinal);
        app.Send(answer);
        app.WaitFor("^tool-question withdrawn");

        // A yes lets that very request go on to its card. A no refuses it, and the next asks as any other does.
        if (answer == "no")
        {
            Assert.DoesNotContain(_secret, bridge.Reply(first).ToString(), StringComparison.Ordinal);
            first = Ask();
        }

        app.WaitFor("^agent-card client=");
        app.Send("once");
        Assert.Contains(_secret, bridge.Reply(first).ToString(), StringComparison.Ordinal);
        Assert.Single(app.Driver.Output, line => line.StartsWith("tool-question title=", StringComparison.Ordinal));
        Assert.Contains(
            Workspace.Lines(workspace.OwnerLog),
            line => line.GetProperty("actor").GetString() == "person" && line.GetProperty("reason").GetString()!.StartsWith(answer == "yes" ? "the person said this is still their tool" : "the person said this isn't their tool", StringComparison.Ordinal));

        int Ask() => bridge.Send("ask", new JsonObject { ["ids"] = new JsonArray($"{_entry}#password"), ["reason"] = "Deploy the build" });
    }

    private static void ConnectByNameAlone(Workspace workspace)
    {
        using var vault = ClaimedVault.Open(workspace.Vault, Workspace.Master);
        SealedAgentRules rules = new(AgentRulesFile.For(workspace.Home, VaultIdentity.Of(workspace.Home, workspace.Vault)), () => vault, new RulesWrite(), edit =>
        {
            edit(vault);
            vault.Save();
            return AgentSave.Saved;
        });
        Assert.True(rules.TryChange(Connected, out var problem), problem);

        static AgentRules Connected(AgentRules held)
        {
            var connected = held.Connecting(_helper);
            return connected with { Sentences = connected.Sentences with { Seen = [.. connected.Sentences.Seen, new SightSentence(AccessStatement.NewId(), Who.AllAgents, AccessPlace.Everywhere, Sight.Shown)], Reading = [new ReadingSentence(AccessStatement.NewId(), Who.AllAgents, IsOn: true)] } };
        }
    }
}
