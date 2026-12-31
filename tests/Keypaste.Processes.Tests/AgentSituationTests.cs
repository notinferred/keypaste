using Keypaste.Core;
using Keypaste.Model;
using Xunit;

namespace Keypaste.Processes.Tests;

/// <summary>
/// What an AI tool is told and what the person sees when a request doesn't go straight through, with the built keypaste between a real MCP
/// client and the app's own cards. The rules themselves are Core.Tests' and Mcp.Tests', in one process.
/// </summary>
[Trait("Level", "Process")]
public sealed class AgentSituationTests : IDisposable
{
    private const string _reason = "take a test payment";
    private const string _says = "Says, not verified: “take a test payment”";
    private const string _maker = "Any program can use this name";
    private const string _value = "SENTINELsituation5b09";

    private readonly AgentHome _home = new();

    public void Dispose() => _home.Dispose();

    [Fact]
    public async Task Two_items_with_one_name_are_told_apart_on_the_card_by_their_folders()
    {
        SetOnTwoItems();
        using var app = Connected();
        await using var tool = await ToolSession.StartAsync(_home);

        var asked = RunAsync(tool, "exit 0");
        var card = app.Card("Which one should it use?");
        Assert.True(
            card.Any(line => line.Contains("first shop", StringComparison.Ordinal)) && card.Any(line => line.Contains("second shop", StringComparison.Ordinal)),
            $"the card should name the folder of each item and shows:\n{string.Join('\n', card)}");
        app.Do("deny");
        await asked;
    }

    [Fact]
    public async Task A_pick_counts_for_one_run_unless_it_is_always_allowed()
    {
        SetOnTwoItems();
        using var app = Connected();
        await using var tool = await ToolSession.StartAsync(_home);
        const string Line = "printf %s \"${#STRIPE_KEY}\"";

        for (var time = 0; time < 2; time++)
        {
            var once = RunAsync(tool, Line);
            app.Card("Which one should it use?");
            app.Do("pick 2");
            app.Do("once");
            app.Card("Use your acme-shop dev keys?");
            app.Do("once");
            Assert.Equal("20", (await once).Ran.Stdout.Trim());
        }

        var kept = RunAsync(tool, Line);
        app.Card("Which one should it use?");
        app.Do("pick 1");
        app.Do("always");
        app.Do("keep");
        Assert.Equal("13", (await AnswerRunsAsync(app, kept)).Ran.Stdout.Trim());
        Assert.Equal("13", (await AnswerRunsAsync(app, RunAsync(tool, Line))).Ran.Stdout.Trim());
    }

    [Fact]
    public async Task A_request_nobody_answers_waits_on_the_list_and_the_same_call_brings_the_answer()
    {
        _home.Set("acme-shop", $"STRIPE_KEY={_value}");
        using var app = Connected();
        await using var tool = await ToolSession.StartAsync(_home);

        var asked = RunAsync(tool, "echo ran >> runs");
        app.Card("Use your acme-shop dev keys?");
        app.Do("clock 46");
        (await asked).Says("Make the same call again");
        app.NoCard();
        app.Do("clock 600");
        app.Waiting(1);

        app.Do("open Use acme-shop dev keys");
        app.Card("Use your acme-shop dev keys?", "Devin", " · ", _maker, "To run sh -c \"echo ran >> runs\"", "with STRIPE_KEY", _says, "Runs when Devin asks again", "Deny", "Allow once", "Always allow", "Details", "Asked 10 minutes ago");
        app.Do("once");
        app.NoCard();

        // Allowed from the list, it still starts only when the agent comes back for it, and once.
        Assert.False(File.Exists(Path.Combine(_home.Project, "runs")), "the command started before the agent asked again");
        Assert.Equal(0, (await RunAsync(tool, "echo ran >> runs")).Ran.Exit);
        Assert.Single(File.ReadAllLines(Path.Combine(_home.Project, "runs")));
        app.Waiting(0);
    }

    [Fact]
    public async Task A_lock_ends_what_waits_and_the_agent_asks_again_once_the_vault_is_open()
    {
        _home.Set("acme-shop", $"STRIPE_KEY={_value}");
        using var app = Connected();
        await using var tool = await ToolSession.StartAsync(_home);

        var onCard = RunAsync(tool, "echo ran > ran");
        app.Card("Use your acme-shop dev keys?");
        app.Do("lock");
        app.NoCard();
        var told = await onCard;

        app.Do("unlock");
        Assert.Empty(app.Waiting(0));
        Assert.False(File.Exists(Path.Combine(_home.Project, "ran")), "the command ran although the vault locked before anybody answered");
        var again = RunAsync(tool, "echo ran > ran");
        app.Card("Use your acme-shop dev keys?");
        app.Do("once");
        Assert.Equal(0, (await again).Ran.Exit);

        told.Says("Locked");
        told.Says("ask again");
    }

    [Fact]
    public async Task A_card_for_production_names_it()
    {
        _home.Set("acme-shop", $"STRIPE_KEY={_value}", "--stage", "prod");
        using var app = Connected();
        await using var tool = await ToolSession.StartAsync(_home);

        var asked = tool.RunAsync(_home.Project, "acme-shop", "exit 0", _reason, environment: "prod");
        app.Card("Use your acme-shop prod keys?", "Devin", " · ", _maker, "To run sh -c \"exit 0\"", "with STRIPE_KEY", _says, "Deny", "Allow once", "Always allow", "Details");
        app.Do("deny");
        (await asked).Says("denied this request");
    }

    [Fact]
    public async Task A_whole_environment_runs_without_its_private_key_and_names_it()
    {
        _home.Set("acme-shop", $"STRIPE_KEY={_value}");
        _home.Set("acme-shop", "SIGNING_KEY=SENTINELsigning77", "--type", "private-key");
        using var app = Connected();
        await using var tool = await ToolSession.StartAsync(_home);

        File.WriteAllText(Path.Combine(_home.Project, "show.sh"), "printf '%s %s' \"${#STRIPE_KEY}\" \"${SIGNING_KEY-absent}\"\n");
        var asked = RunAsync(tool, "sh show.sh");
        app.Card("Use your acme-shop dev keys?", "Devin", " · ", _maker, "To run sh -c \"sh show.sh\"", "with STRIPE_KEY", _says, "Deny", "Allow once", "Always allow", "Details");
        app.Do("once");
        var answer = await asked;
        Assert.Equal($"{_value.Length} absent", answer.Ran.Stdout.Trim());
        Assert.Equal(["STRIPE_KEY"], answer.Ran.Used);
        Assert.Equal(["SIGNING_KEY"], answer.Json.GetProperty("left_out").EnumerateArray().Select(name => name.GetString()));
        Assert.Contains("private key", answer.Json.GetProperty("why").GetString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_command_running_when_access_ends_finishes_and_the_next_is_refused()
    {
        _home.Set("acme-shop", $"STRIPE_KEY={_value}");
        using var app = Connected();
        await using var tool = await ToolSession.StartAsync(_home);
        var started = Path.Combine(_home.Project, "started");

        var running = RunAsync(tool, "echo up > started; until [ -f finish ]; do sleep 0.1; done; echo finished");
        app.Card("Use your acme-shop dev keys?");
        app.Do("once");
        Core.Tests.Eventually.Holds(() => File.Exists(started), RunningProcess.Wait, "the allowed command never started");
        app.Do("disconnect Devin");
        Assert.DoesNotContain("Devin", app.Do("agents"), StringComparison.Ordinal);
        File.WriteAllText(Path.Combine(_home.Project, "finish"), string.Empty);
        Assert.Equal((0, "finished"), ((await running).Ran.Exit, (await running).Ran.Stdout.Trim()));

        var next = await RunAsync(tool, "echo ran > next");
        Assert.True(next.IsError, $"the next command should be refused and is told:\n{next.Text}");
        next.Says("isn't connected in this vault");
        next.Says("in keypaste under Agents");
        Assert.False(File.Exists(Path.Combine(_home.Project, "next")), "a command started after access ended");
        Assert.Empty(app.Do("card"));
    }

    [Fact]
    public async Task A_command_that_waits_for_typing_reads_nothing_and_ends()
    {
        _home.Set("acme-shop", $"STRIPE_KEY={_value}");
        using var app = Connected();
        await using var tool = await ToolSession.StartAsync(_home);
        Assert.Contains("nothing can be typed into it", (await tool.Client.ListToolsAsync(cancellationToken: TestContext.Current.CancellationToken)).Single(each => each.Name == "run").Description, StringComparison.Ordinal);

        var asked = RunAsync(tool, "printf 'Continue? '; read -r answer || { echo 'nothing typed'; exit 7; }; echo \"$answer\"");
        app.Card("Use your acme-shop dev keys?");
        app.Do("once");
        var ran = (await asked).Ran;
        Assert.Equal((7, "Continue? nothing typed"), (ran.Exit, ran.Stdout.Trim()));
    }

    [Fact]
    public async Task Two_agents_at_once_take_turns_on_one_card_that_names_each()
    {
        _home.Set("acme-shop", $"STRIPE_KEY={_value}");
        using var app = Connected("Devin", "VS Code");
        await using var devin = await ToolSession.StartAsync(_home);
        await using var vsCode = await ToolSession.StartAsync(_home, "vscode");

        var first = RunAsync(devin, "echo devin");
        app.Card("Use your acme-shop dev keys?", "Devin", " · ", _maker, "To run sh -c \"echo devin\"", "with STRIPE_KEY", _says, "Deny", "Allow once", "Always allow", "Details");
        var second = RunAsync(vsCode, "echo vscode");
        Core.Tests.Eventually.Holds(() => app.Do("card").Contains("1 of 2", StringComparison.Ordinal), RunningProcess.Wait, () => $"the card never said another request waits:\n{app.Do("card")}");
        app.Do("once");
        Assert.Equal("devin", (await first).Ran.Stdout.Trim());

        app.Card("Use your acme-shop dev keys?", "VS Code", " · ", _maker, "To run sh -c \"echo vscode\"", "with STRIPE_KEY", _says, "Deny", "Allow once", "Always allow", "Details");
        app.Do("deny");
        (await second).Says("denied this request");
        app.NoCard();
    }

    [Fact]
    public async Task A_second_worker_of_a_tool_has_what_the_tool_was_allowed_and_is_no_second_agent()
    {
        _home.Set("acme-shop", $"STRIPE_KEY={_value}");
        using var app = Connected();
        await using var main = await ToolSession.StartAsync(_home);
        await using var worker = await ToolSession.StartAsync(_home);

        var asked = RunAsync(main, "echo main");
        app.Card("Use your acme-shop dev keys?");
        app.Do("always");
        app.Do("keep");
        Assert.Equal("main", (await asked).Ran.Stdout.Trim());

        Assert.Equal("worker", (await RunAsync(worker, "echo worker")).Ran.Stdout.Trim());
        Assert.Empty(app.Do("card"));
        Assert.Single(app.Agents("Devin"));
    }

    [Fact]
    public async Task A_program_that_calls_itself_Claude_Code_is_told_no_names_and_gets_no_Always_allow()
    {
        Assert.SkipUnless(OperatingSystem.IsMacOS() || OperatingSystem.IsWindows(), "Only macOS and Windows check who made Claude Code.");
        _home.Set("acme-shop", $"STRIPE_KEY={_value}");
        using var app = AgentDeskApp.Open(_home);
        app.Do("connect Claude Code");
        await using var tool = await ToolSession.StartAsync(_home, "claude-code");

        var found = await tool.FindAsync("acme-shop");
        found.Says("keypaste can't tell that this program is the tool it says it is, so it shows it no names.");
        Assert.DoesNotContain("STRIPE_KEY", found.Text, StringComparison.Ordinal);

        var asked = RunAsync(tool, "exit 0");
        app.Card("Use your acme-shop dev keys?", "Claude Code", " · ", "Not signed by Anthropic. It may be something else.", "To run sh -c \"exit 0\"", "with STRIPE_KEY", _says, "Deny", "Allow once", "Details");
        app.Do("deny");
        Assert.True((await asked).IsError);
    }

    [Fact]
    public async Task A_script_that_asks_for_more_than_it_was_allowed_is_asked_about()
    {
        _home.Set("acme-shop", $"STRIPE_KEY={_value}");
        _home.Set("acme-shop", $"STRIPE_KEY={_value}", "--stage", "prod");
        _home.Set("acme-bank", $"BANK_KEY={_value}");
        using var app = Connected();
        await using var tool = await ToolSession.StartAsync(_home);

        var allowed = RunAsync(tool, "echo allowed");
        app.Card("Use your acme-shop dev keys?");
        app.Do("always");
        app.Do("keep");
        Assert.Equal("allowed", (await allowed).Ran.Stdout.Trim());

        foreach (var (project, environment) in new[] { ("acme-shop", "prod"), ("acme-bank", "dev") })
        {
            var more = tool.RunAsync(_home.Project, project, "echo ran > more", _reason, environment: environment);
            app.Card($"Use your {project} {environment} keys?");
            app.Do("deny");
            (await more).Says("denied this request");
            Assert.False(File.Exists(Path.Combine(_home.Project, "more")), $"a command got {project} {environment} without being allowed");

            // A denial holds back the agent's next run for a minute.
            app.Do("clock 61");
        }
    }

    // One variable of the project on two items of one name, whose values differ in length so a run shows which it got.
    private void SetOnTwoItems()
    {
        _home.Set("acme-shop", "PORT=8080");
        _home.Seed(vault =>
        {
            foreach (var (folder, value) in new[] { ("first shop", "SENTINELfirst"), ("second shop", "SENTINELsecondlonger") })
            {
                var name = new EntryName(folder, "Stripe");
                vault.AddEntry(new VaultEntry { GroupPath = folder, Title = "Stripe" });
                Assert.True(vault.SetFields(name, [new FieldWrite("STRIPE_KEY", value)]));
                Assert.True(vault.AddTag(name, "env:acme-shop:dev"));
            }
        });
    }

    private AgentDeskApp Connected(params string[] tools)
    {
        var app = AgentDeskApp.Open(_home);

        foreach (var tool in tools is [] ? ["Devin"] : tools)
        {
            app.Do($"connect {tool}");
        }

        return app;
    }

    private Task<ToolAnswer> RunAsync(ToolSession tool, string line) => tool.RunAsync(_home.Project, "acme-shop", line, _reason);

    // Allows the run's own card, if one follows the pick, and never a second pick.
    private static async Task<ToolAnswer> AnswerRunsAsync(AgentDeskApp app, Task<ToolAnswer> run)
    {
        Core.Tests.Eventually.Holds(() => run.IsCompleted || app.Do("card").Length > 0, RunningProcess.Wait, "the run was neither answered nor asked about");

        if (!run.IsCompleted)
        {
            app.Card("Use your acme-shop dev keys?");
            app.Do("once");
        }

        return await run;
    }
}
