using Xunit;

namespace Keypaste.Processes.Tests;

/// <summary>
/// A person's whole session with an AI tool, from connecting it to the last answer: the built keypaste is started as the tool's settings
/// start it and spoken to by a real MCP client, and the app's own screen and cards are answered as a person answers them.
/// </summary>
[Trait("Level", "Process")]
public sealed class AgentSessionTests : IDisposable
{
    private const string _databaseUrl = "SENTINELdatabase81f2";
    private const string _paymentKey = "SENTINELpayment4c7d90";

    private readonly AgentHome _home = new();

    public void Dispose() => _home.Dispose();

    [Fact]
    public async Task A_missing_key_is_typed_saved_and_used_from_connecting_the_tool_to_an_answer_from_the_waiting_list()
    {
        _home.Set("acme-shop", $"DATABASE_URL={_databaseUrl}");
        using var app = AgentDeskApp.Open(_home);

        // The person connects the tool, and is told what to do next in it.
        var sheet = app.Do("connect Claude Code");
        Assert.Contains("mcp add", sheet, StringComparison.Ordinal);
        app.Agents("Claude Code");

        // The tool starts what its settings now name, and reads where to look before it asks for a pasted key.
        await using var tool = await ToolSession.StartAsync(_home);
        Assert.Contains("before asking the user to paste one", new string([.. (tool.Client.ServerInstructions ?? string.Empty).Take(512)]), StringComparison.Ordinal);
        Assert.Equal(["ask", "change", "find", "run", "save"], (await tool.Client.ListToolsAsync(cancellationToken: TestContext.Current.CancellationToken)).Select(each => each.Name).Order(StringComparer.Ordinal));
        app.Agents("Claude Code In session");

        // It finds the project, and learns that the payment key isn't there and how to get it.
        var found = await tool.FindAsync("acme-shop");
        Assert.Contains("DATABASE_URL", found.Text, StringComparison.Ordinal);
        Assert.DoesNotContain("STRIPE_KEY", found.Text, StringComparison.Ordinal);
        var missing = await tool.RunAsync(_home.Project, "acme-shop", "exit 0", "take a test payment", ["STRIPE_KEY"]);
        Assert.Contains("Call ask with kp://acme-shop/dev/STRIPE_KEY", missing.Text, StringComparison.Ordinal);

        // The card names the key, its project and the agent's own reason, and stays while the person is typing past its 45 seconds.
        var asked = tool.AskAsync("kp://acme-shop/dev/STRIPE_KEY", "take a test payment");
        var card = app.Card("Add STRIPE_KEY");
        Assert.Equal(["Claude Code", "Add STRIPE_KEY", "to acme-shop dev", "Stripe issues this one", "Says, not verified: “take a test payment”", "Generate", "Not now", "Save", "Details"], card);
        app.Do($"type {_paymentKey[..8]}");
        app.Do("clock 60");
        Assert.Contains("make the same call again", (await asked).Text, StringComparison.OrdinalIgnoreCase);
        app.Card("Add STRIPE_KEY");
        app.Do($"type {_paymentKey[8..]}");
        app.Do("once");

        // The person is told it was saved and where, and the same call tells the agent so.
        Assert.Equal(["Claude Code", "Saved STRIPE_KEY", "in acme-shop dev"], app.Saved());
        app.NoCard();
        var saved = (await tool.AskAsync("kp://acme-shop/dev/STRIPE_KEY", "take a test payment")).Json;
        Assert.Equal(("saved", "kp://acme-shop/dev/STRIPE_KEY"), (saved.GetProperty("status").GetString(), saved.GetProperty("id").GetString()));

        // A line break in the command is named with the way around it, and nobody is asked.
        var broken = await tool.RunAsync(_home.Project, "acme-shop", "echo one\necho two", "take a test payment", ["STRIPE_KEY"]);
        Assert.Contains("holds a line break", broken.Text, StringComparison.Ordinal);
        Assert.Contains("put that text in a file", broken.Text, StringComparison.Ordinal);
        Assert.Empty(app.Do("card"));

        // Taken around it, the command gets the key and the agent gets its name.
        File.WriteAllText(Path.Combine(_home.Project, "pay.sh"), "printf 'paid with %s characters\\n' \"${#STRIPE_KEY}\"\nprintf %s \"$STRIPE_KEY\"\n");
        var running = tool.RunAsync(_home.Project, "acme-shop", "sh pay.sh", "take a test payment", ["STRIPE_KEY"]);
        card = app.Card("Use your acme-shop dev keys?");
        Assert.Equal(["Claude Code", "Use your acme-shop dev keys?", "To run sh -c \"sh pay.sh\"", "with STRIPE_KEY", "Says, not verified: “take a test payment”", "Deny", "Allow once", "Always allow", "Details"], card);
        app.Do("once");
        var ran = (await running).Ran;
        Assert.Equal((0, $"paid with {_paymentKey.Length} characters\n[keypaste:STRIPE_KEY]"), (ran.Exit, ran.Stdout.Trim()));
        Assert.Equal(["STRIPE_KEY"], ran.Used);

        // Nobody is there for the next one: the agent is told to come back, and the request waits on Agents.
        var unseen = tool.RunAsync(_home.Project, "acme-shop", "sh pay.sh again", "take another", ["STRIPE_KEY"]);
        app.Card("Use your acme-shop dev keys?");
        app.Do("clock 46");
        Assert.Contains("make the same call again", (await unseen).Text, StringComparison.OrdinalIgnoreCase);
        app.NoCard();
        Assert.Contains("Use acme-shop dev keys", Assert.Single(app.Waiting(1)), StringComparison.Ordinal);

        // Answered from there, it runs once the agent asks again, with no second card.
        app.Do("open Use acme-shop dev keys");
        app.Card("Use your acme-shop dev keys?");
        app.Do("once");
        app.NoCard();
        Assert.Equal(0, (await tool.RunAsync(_home.Project, "acme-shop", "sh pay.sh again", "take another", ["STRIPE_KEY"])).Ran.Exit);
        app.Waiting(0);
        app.Agents("Claude Code In session");

        foreach (var value in new[] { _paymentKey, _databaseUrl })
        {
            Assert.DoesNotContain(value, tool.Heard, StringComparison.Ordinal);
            Assert.DoesNotContain(value, _home.Log, StringComparison.Ordinal);
            Assert.DoesNotContain(value, app.Transcript, StringComparison.Ordinal);
        }
    }
}
