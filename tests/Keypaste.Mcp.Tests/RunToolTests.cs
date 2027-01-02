using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using Keypaste.Core;
using Keypaste.Core.Activity;
using Keypaste.Core.Agents;
using Keypaste.Core.Approval;
using Keypaste.Core.Audit;
using Keypaste.Core.Home;
using Keypaste.Core.Ownership;
using Keypaste.Core.Projects;
using Keypaste.Core.Tests;
using Keypaste.Mcp.Tools;
using Keypaste.Messages.Ipc;
using Keypaste.Messages.Requests;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using Xunit;
using static Keypaste.Mcp.Tests.Answers;

namespace Keypaste.Mcp.Tests;

/// <summary>
/// The shipped <c>run</c> tool against a real vault's owner and a real child: a person's
/// answer decides whether anything starts, the owner's audit line is written first, the child gets the
/// values and nothing of the protocol, and what comes back holds no value in any form the scrubber knows.
/// </summary>
[Trait("Level", "Integration")]
public sealed class RunToolTests : IDisposable
{
    /// <summary>The part of the injected value any printed form of it still holds.</summary>
    private const string _core = "SENTINEL-RUN-7f3a";

    /// <summary>A value holding every character the common dumps escape differently.</summary>
    private const string _value = "p\"a's\\" + _core + "$w\nnext-line-é%40end";

    private readonly string _directory = Directory.CreateTempSubdirectory("keypaste-run-tool-").FullName;

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private string VaultPath => Path.Combine(_directory, "vault.kdbx");

    private string WorkPath => Path.Combine(_directory, "work");

    public RunToolTests()
    {
        Directory.CreateDirectory(WorkPath);
    }

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    private Dictionary<string, object?> Run(params string[] steps) => new()
    {
        ["command"] = new[] { Reporter.Path }.Concat(steps).ToArray(),
        ["directory"] = WorkPath,
        ["project"] = "acme-api",
        ["reason"] = "run the pending migration",
    };

    private static string? Field(string line, string name)
    {
        using var parsed = JsonDocument.Parse(line);
        return parsed.RootElement.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
    }

    private static void AssertNoValue(string text)
    {
        Assert.DoesNotContain(_core, text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task TheValue_NeverAppearsInTheResult()
    {
        await using var owner = Owner.Start(this, ApprovalAnswer.ApprovedOnce);
        await using var harness = new McpHarness(owner.PipeName, VaultPath);
        var client = await harness.StartAsync("--expose", "env/**");

        List<string> steps = ["--stdout", "DATABASE_URL", "--forms", "DATABASE_URL", "--env"];

        if (OperatingSystem.IsWindows())
        {
            steps.AddRange(["--utf16", "DATABASE_URL"]);
        }

        var result = await client.CallToolAsync(ToolText.RunToolName, Run([.. steps]), cancellationToken: Token);

        Assert.False(result.IsError, TextOf(result));
        Assert.Contains("[keypaste:DATABASE_URL]", TextOf(result), StringComparison.Ordinal);
        AssertNoValue(TextOf(result));
        AssertNoValue(harness.Transcript);
        AssertNoValue(harness.AuditText);
        AssertNoValue(owner.Log.Text());
        Assert.Equal(0, JsonOf(result).GetProperty("exit").GetInt32());
        Assert.True(JsonOf(result).GetProperty("hidden").GetInt32() >= 10);
    }

    /// <summary>A text a placeholder filled into a value is scrubbed wherever it is printed on its own, under that value's name.</summary>
    [Fact]
    public async Task ATextFilledIntoAValue_ComesBackAsThatValuesMarker()
    {
        const string part = "deploy-" + _core;
        await using var owner = Owner.Start(this, ApprovalAnswer.ApprovedOnce, variables: [("DATABASE_URL", "pre-{S:DEPLOY_KEY}-post"), ("DEPLOY_KEY", part)]);
        await using var harness = new McpHarness(owner.PipeName, VaultPath);
        var client = await harness.StartAsync("--expose", "env/**");
        var run = Run("--print", part, "--stderr", part);
        run["keys"] = new[] { "DATABASE_URL" };

        var result = await client.CallToolAsync(ToolText.RunToolName, run, cancellationToken: Token);

        Assert.False(result.IsError, TextOf(result));
        Assert.Equal(["DATABASE_URL"], Strings(JsonOf(result), "used"));
        Assert.Equal("[keypaste:DATABASE_URL]", StdoutOf(result).Trim());
        Assert.Equal("[keypaste:DATABASE_URL]", StderrOf(result).Trim());
        AssertNoValue(TextOf(result));
    }

    /// <summary>
    /// A File variable reaches the child as a path it reads whole on each open, served from memory and gone once the run ends, and what
    /// the child prints of its content comes back as the variable's marker (docs/security-model.md law 4).
    /// </summary>
    [Fact]
    public async Task AFileVariable_IsServedAtAPath_ReadTwice_AndScrubbed()
    {
        await using var owner = Owner.Start(this, ApprovalAnswer.ApprovedOnce, files: [("DEPLOY_KEY", System.Text.Encoding.UTF8.GetBytes("key-" + _core))]);
        await using var harness = new McpHarness(owner.PipeName, VaultPath);
        var client = await harness.StartAsync("--expose", "env/**");
        var run = Run("--cat-twice", "DEPLOY_KEY");
        run["keys"] = new[] { "DEPLOY_KEY" };

        var result = await client.CallToolAsync(ToolText.RunToolName, run, cancellationToken: Token);

        Assert.False(result.IsError, TextOf(result));
        var stdout = StdoutOf(result).ReplaceLineEndings("\n");
        Assert.Contains("[keypaste:DEPLOY_KEY]\nsame=yes\n", stdout, StringComparison.Ordinal);
        var path = stdout.Split('\n').Single(line => line.StartsWith("path=", StringComparison.Ordinal))["path=".Length..];
        Assert.DoesNotContain(Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes("key-" + _core)), stdout, StringComparison.Ordinal);
        // On Linux the path is a descriptor's number, which may since name another file.
        Assert.False(OperatingSystem.IsWindows() ? Directory.GetFiles(@"\\.\pipe\").Contains(path, StringComparer.OrdinalIgnoreCase)
            : OperatingSystem.IsLinux() ? new FileInfo(path).LinkTarget?.StartsWith("/memfd:keypaste-file", StringComparison.Ordinal) == true
            : Path.Exists(path));
        AssertNoValue(TextOf(result));
        AssertNoValue(owner.Log.Text());
    }

    /// <summary>How it ended and what it used come first, and what the command printed after, marked as its own words.</summary>
    [Fact]
    public async Task ExitCodeAndBothStreams_ComeBack()
    {
        await using var owner = Owner.Start(this, ApprovalAnswer.ApprovedOnce);
        await using var harness = new McpHarness(owner.PipeName, VaultPath);
        var client = await harness.StartAsync("--expose", "env/**");

        var result = await client.CallToolAsync(ToolText.RunToolName, Run("--print", "hello", "--stderr", "oops", "--exit", "3"), cancellationToken: Token);

        Assert.False(result.IsError);
        Assert.StartsWith("""{"exit":3,"used":["DATABASE_URL","TOKEN"]}""" + "\n" + ToolText.OutputFollows + "\n", TextOf(result), StringComparison.Ordinal);
        Assert.Equal(("hello", "oops"), (StdoutOf(result).Trim(), StderrOf(result).Trim()));
    }

    [Fact]
    public async Task ADeniedRun_StartsNothing()
    {
        await using var owner = Owner.Start(this, ApprovalAnswer.Denied);
        await using var harness = new McpHarness(owner.PipeName, VaultPath);
        var client = await harness.StartAsync("--expose", "env/**");
        var marker = Path.Combine(_directory, "ran");

        var result = await client.CallToolAsync(ToolText.RunToolName, Run("--touch", marker), cancellationToken: Token);

        Assert.Equal(NothingGiven.Reason, TextOf(result));
        Assert.False(File.Exists(marker));
        Assert.Equal(1, owner.Asked);

        var line = Assert.Single(owner.Log.Lines());
        Assert.Equal(("run", "denied", "prompt"), (line.GetProperty("tool").GetString(), line.GetProperty("decision").GetString(), line.GetProperty("method").GetString()));
        Assert.Empty(harness.AuditLines());
    }

    [Fact]
    public async Task TheOwnersLine_IsWrittenBeforeTheChildStarts_AndNamesWhatRan()
    {
        await using var owner = Owner.Start(this, ApprovalAnswer.ApprovedOnce);
        await using var harness = new McpHarness(owner.PipeName, VaultPath);
        var client = await harness.StartAsync("--expose", "env/**");

        var result = await client.CallToolAsync(ToolText.RunToolName, Run("--has-line", owner.Log.Path, "\"tool\":\"run\""), cancellationToken: Token);

        Assert.Contains("audit=found", StdoutOf(result), StringComparison.Ordinal);
        Assert.Empty(harness.AuditLines());

        var root = Assert.Single(owner.Log.Lines());
        Assert.Equal("granted", root.GetProperty("decision").GetString());
        Assert.Equal(["env/acme-api/variables", "env/acme-api/TOKEN"], root.GetProperty("entries").EnumerateArray().Select(entry => entry.GetString()));
        Assert.StartsWith(Reporter.Path, root.GetProperty("command").GetString(), StringComparison.Ordinal);
        Assert.Equal(64, root.GetProperty("command_sha256").GetString()!.Length);
        Assert.Equal(VaultIdentity.Of(KeypasteHome.Resolve(null), VaultPath).Key, root.GetProperty("vault").GetString());
        Assert.Equal(owner.Session, root.GetProperty("session").GetString());
    }

    /// <summary>A run the owner cannot record is not released, so nothing starts, and the bridge records the refusal it was handed.</summary>
    [Fact]
    public async Task AnOwnerThatCannotRecord_StartsNothing()
    {
        await using var owner = Owner.Start(this, ApprovalAnswer.ApprovedOnce);
        await using var harness = new McpHarness(owner.PipeName, VaultPath);
        var client = await harness.StartAsync("--expose", "env/**");
        var marker = Path.Combine(_directory, "ran");

        using (new FileStream(owner.Log.Path + ".lock", FileMode.OpenOrCreate, FileAccess.Write, FileShare.None))
        {
            var result = await client.CallToolAsync(ToolText.RunToolName, Run("--touch", marker), cancellationToken: Token);

            Assert.True(result.IsError);
            Assert.Equal(ToolText.AuditUnavailable, TextOf(result));
        }

        Assert.False(File.Exists(marker));
        Assert.Empty(owner.Log.Lines());
        Assert.Equal("failed", Field(Assert.Single(harness.AuditLines()), "method"));
    }

    [Fact]
    public async Task TheChild_ReadsNothingFromTheProtocolStream()
    {
        await using var owner = Owner.Start(this, ApprovalAnswer.ApprovedOnce);
        await using var harness = new McpHarness(owner.PipeName, VaultPath);
        var client = await harness.StartAsync("--expose", "env/**");

        var result = await client.CallToolAsync(ToolText.RunToolName, Run("--read-stdin"), cancellationToken: Token);

        Assert.Equal("stdin=0", StdoutOf(result).Trim());
    }

    [Fact]
    public async Task TheChild_HasTheValues_AndNoKeypasteVariable()
    {
        await using var owner = Owner.Start(this, ApprovalAnswer.ApprovedOnce);
        await using var harness = new McpHarness(owner.PipeName, VaultPath);
        var client = await harness.StartAsync("--expose", "env/**");
        Environment.SetEnvironmentVariable("KEYPASTE_RUN_TOOL_PROBE", "inherited");

        try
        {
            var result = await client.CallToolAsync(ToolText.RunToolName, Run("--stdout", "TOKEN", "KEYPASTE_RUN_TOOL_PROBE"), cancellationToken: Token);

            var stdout = StdoutOf(result).ReplaceLineEndings("\n");
            Assert.Contains("TOKEN=[keypaste:TOKEN]\n", stdout, StringComparison.Ordinal);
            Assert.Contains("KEYPASTE_RUN_TOOL_PROBE=\n", stdout, StringComparison.Ordinal);
        }
        finally
        {
            Environment.SetEnvironmentVariable("KEYPASTE_RUN_TOOL_PROBE", null);
        }
    }

    /// <summary>
    /// A key the run was left without is absent from the child even where the bridge's own environment holds that name, as the reply
    /// and the line say. Windows takes a name in any case for the same variable; elsewhere another case is another variable, and stays.
    /// </summary>
    [Fact]
    public async Task TheChild_LacksAKeyItWasLeftWithout_ThoughTheBridgeInheritedIt()
    {
        const string key = "RUN_TOOL_SIGNING_KEY";
        const string otherCase = "run_tool_signing_key";
        const string region = "RUN_TOOL_REGION";
        const string unrelated = "RUN_TOOL_UNRELATED";
        await using var owner = Owner.Start(this, ApprovalAnswer.ApprovedOnce);
        owner.Typed(
            new FieldEdit(null, key, "vault-" + _core, Protect: true, FieldType.PrivateKey),
            new FieldEdit(null, region, "project-region", Protect: false, FieldType.Text));
        await using var harness = new McpHarness(owner.PipeName, VaultPath);
        var client = await harness.StartAsync("--expose", "env/**");
        string[] inherited = OperatingSystem.IsWindows() ? [otherCase, region, unrelated] : [key, otherCase, region, unrelated];

        try
        {
            foreach (var name in inherited)
            {
                Environment.SetEnvironmentVariable(name, "inherited");
            }

            // Only this test's names are printed, so neither a failure nor the transcript shows the environment it ran in.
            var result = await client.CallToolAsync(ToolText.RunToolName, Run("--held", key, otherCase, region, unrelated), cancellationToken: Token);

            Assert.False(result.IsError, TextOf(result));
            Assert.Equal(
                [
                    $"{key} unset",
                    OperatingSystem.IsWindows() ? $"{otherCase} unset" : $"{otherCase}=inherited",
                    $"{region}=[keypaste:{region}]",
                    $"{unrelated}=inherited",
                ],
                StdoutOf(result).ReplaceLineEndings("\n").TrimEnd('\n').Split('\n'));
            Assert.Equal([key], owner.LastRun!.LeftOut);
            Assert.Contains($"\"left_out\":[\"{key}\"]", TextOf(result), StringComparison.Ordinal);
            Assert.Contains($"without {key}", Assert.Single(owner.Log.Lines()).GetProperty("reason").GetString(), StringComparison.Ordinal);

            var named = Run("--held", key);
            named["keys"] = new[] { key };
            Assert.Equal(NothingGiven.Reason, TextOf(await client.CallToolAsync(ToolText.RunToolName, named, cancellationToken: Token)));
            Assert.NotEqual(EnvOutcome.Resolved, owner.LastRun!.Set.Outcome);
        }
        finally
        {
            foreach (var name in inherited)
            {
                Environment.SetEnvironmentVariable(name, null);
            }
        }
    }

    [Fact]
    public async Task AMissingOrRelativeDirectory_IsRefusedUnasked()
    {
        await using var owner = Owner.Start(this, ApprovalAnswer.ApprovedOnce);
        await using var harness = new McpHarness(owner.PipeName, VaultPath);
        var client = await harness.StartAsync("--expose", "env/**");

        foreach (var directory in new[] { Path.Combine(_directory, "absent"), "relative/dir" })
        {
            var run = Run("--print", "x");
            run["directory"] = directory;

            var result = await client.CallToolAsync(ToolText.RunToolName, run, cancellationToken: Token);

            Assert.True(result.IsError);
            Assert.Contains("Nobody was asked: directory must", TextOf(result), StringComparison.Ordinal);
        }

        Assert.Equal(0, owner.Asked);
        Assert.All(harness.AuditLines(), line => Assert.Equal("invalid-request", Field(line, "method")));
    }

    /// <summary>The refusal named neither the line break nor a way around it, and the agent tried the same command again.</summary>
    [Fact]
    public async Task ALineBreakInTheCommand_IsNamed_WithTheWayAroundIt()
    {
        await using var owner = Owner.Start(this, ApprovalAnswer.ApprovedOnce);
        await using var harness = new McpHarness(owner.PipeName, VaultPath);
        var client = await harness.StartAsync("--expose", "env/**");

        var result = await client.CallToolAsync(ToolText.RunToolName, Run("--print", "first\nsecond"), cancellationToken: Token);

        Assert.True(result.IsError);
        Assert.Contains("line break", TextOf(result), StringComparison.Ordinal);
        Assert.Contains("put that text in a file and pass its path", TextOf(result), StringComparison.Ordinal);
        Assert.Equal(0, owner.Asked);
    }

    /// <summary>A key named slightly wrong comes back with the right one, and one the project lacks as one the agent may not have.</summary>
    [Theory]
    [InlineData("TOKENS", true, "Closest: kp://acme-api/dev/TOKEN")]
    [InlineData("RESEND_KEY", false, NothingGiven.Reason)]
    public async Task AKeyTheProjectLacks_IsAnsweredWithTheClosestOrTheOneRefusal(string key, bool isError, string said)
    {
        await using var owner = Owner.Start(this, ApprovalAnswer.ApprovedOnce);
        await using var harness = new McpHarness(owner.PipeName, VaultPath);
        var client = await harness.StartAsync("--expose", "env/**");
        var run = Run("--print", "x");
        run["keys"] = new[] { key };

        var result = await client.CallToolAsync(ToolText.RunToolName, run, cancellationToken: Token);

        Assert.Equal(isError, result.IsError);
        Assert.Contains(said, TextOf(result), StringComparison.Ordinal);
        Assert.Equal(0, owner.Asked);
    }

    /// <summary>The ids find gives are what env takes, for an item's field as for a project's key.</summary>
    [Fact]
    public async Task EnvTakesTheIdsFindGives()
    {
        await using var owner = Owner.Start(this, ApprovalAnswer.ApprovedOnce);
        await using var harness = new McpHarness(owner.PipeName, VaultPath);
        var client = await harness.StartAsync("--expose", "env/**");
        var found = JsonOf(await client.CallToolAsync(ToolText.FindToolName, new Dictionary<string, object?> { ["project"] = "acme-api" }, cancellationToken: Token));
        var item = found.GetProperty("items").EnumerateArray().Single(each => each.GetProperty("name").GetString() == "env/acme-api/TOKEN").GetProperty("id").GetString();
        var run = Run("--stdout", "API_TOKEN", "DB");
        run.Remove("project");
        run["env"] = new Dictionary<string, string> { ["API_TOKEN"] = $"{item}#password", ["DB"] = "kp://acme-api/dev/DATABASE_URL" };

        var result = await client.CallToolAsync(ToolText.RunToolName, run, cancellationToken: Token);

        Assert.False(result.IsError, TextOf(result));
        Assert.Contains("API_TOKEN=[keypaste:API_TOKEN]", StdoutOf(result), StringComparison.Ordinal);
        Assert.Contains("DB=[keypaste:DB]", StdoutOf(result), StringComparison.Ordinal);
        AssertNoValue(harness.Transcript);
    }

    [Theory]
    [InlineData("bank")]
    [InlineData("nothing")]
    public async Task ASearchOutsideTheAgentsView_SaysHowThePersonCanLetItSeeMore(string text)
    {
        await using var owner = Owner.Start(this, ApprovalAnswer.ApprovedOnce);
        await using var harness = new McpHarness(owner.PipeName, VaultPath);
        var client = await harness.StartAsync("--expose", "env/**");

        var result = await client.CallToolAsync(ToolText.FindToolName, new Dictionary<string, object?> { ["text"] = text }, cancellationToken: Token);

        Assert.Equal(ToolText.NoMatch, TextOf(result));
        Assert.EndsWith("or let this agent find more there, under Agents › Scope.", TextOf(result), StringComparison.Ordinal);
    }

    /// <summary>The person is asked once whether its Scope stays as it is, where a yes allows nothing, and never about the reference.</summary>
    [Fact]
    public async Task AReferenceOutsideTheAgentsView_IsRefused_AndOnlyItsScopeIsAskedAbout()
    {
        await using var owner = Owner.Start(this, ApprovalAnswer.ApprovedOnce);
        await using var harness = new McpHarness(owner.PipeName, VaultPath);
        var client = await harness.StartAsync("--expose", "env/**");
        var run = Run("--print", "x");
        run.Remove("project");
        run["env"] = new Dictionary<string, string> { ["BANK"] = "kp:///personal/bank" };

        var result = await client.CallToolAsync(ToolText.RunToolName, run, cancellationToken: Token);
        run["env"] = new Dictionary<string, string> { ["BANK"] = "kp:///personal/nothing" };
        var missing = await client.CallToolAsync(ToolText.RunToolName, run, cancellationToken: Token);

        Assert.False(result.IsError);
        Assert.Equal(NothingGiven.Reason, TextOf(result));
        Assert.Equal(NothingGiven.Reason, TextOf(missing));
        Assert.Equal((1, AskedFor.SwitchOn), (owner.Asked, owner.LastAsk!.For));
    }

    [Fact]
    public async Task Timeout_StopsTheChild_AndSaysSo()
    {
        await using var owner = Owner.Start(this, ApprovalAnswer.ApprovedOnce);
        await using var harness = new McpHarness(owner.PipeName, VaultPath);
        var client = await harness.StartAsync("--expose", "env/**");
        var run = Run("--sleep", "60");
        run["timeout"] = 2;

        var result = await client.CallToolAsync(ToolText.RunToolName, run, cancellationToken: Token);

        Assert.False(result.IsError);
        Assert.Equal((2, 2), (JsonOf(result).GetProperty("stopped_after_seconds").GetInt32(), owner.LastLimit));
        Assert.False(JsonOf(result).TryGetProperty("exit", out _));
    }

    /// <summary>The person is asked about the limit the bridge keeps to, which it also names when the agent didn't.</summary>
    [Theory]
    [InlineData(300, 300)]
    [InlineData(null, 120)]
    public async Task The_limit_the_bridge_keeps_to_is_what_its_owner_is_told(int? asked, int told)
    {
        await using var owner = Owner.Start(this, ApprovalAnswer.ApprovedOnce);
        await using var harness = new McpHarness(owner.PipeName, VaultPath);
        var client = await harness.StartAsync("--expose", "env/**");
        var run = Run();

        if (asked is not null)
        {
            run["timeout"] = asked;
        }

        Assert.False((await client.CallToolAsync(ToolText.RunToolName, run, cancellationToken: Token)).IsError);

        Assert.Equal(told, owner.LastLimit);
    }

    [Fact]
    public async Task ClientCancel_KillsTheChild()
    {
        await using var owner = Owner.Start(this, ApprovalAnswer.ApprovedOnce);
        await using var harness = new McpHarness(owner.PipeName, VaultPath);
        var channels = harness.Serve("--expose", "env/**");
        var pidFile = Path.Combine(_directory, "pid");
        using var reader = new StreamReader(channels.ClientReads);

        async Task Send(object message)
        {
            var line = JsonSerializer.SerializeToUtf8Bytes(message);
            await channels.ClientWrites.WriteAsync(line, Token);
            await channels.ClientWrites.WriteAsync("\n"u8.ToArray(), Token);
            await channels.ClientWrites.FlushAsync(Token);
        }

        // Written by hand, because the SDK's client never tells a server it gave up: a real client's
        // notifications/cancelled is what reaches the tool's token.
        await Send(new { jsonrpc = "2.0", id = 1, method = "initialize", @params = new { protocolVersion = "2025-11-25", capabilities = new { }, clientInfo = new { name = "cancel-probe", version = "1.0" } } });
        await reader.ReadLineAsync(Token);
        await Send(new { jsonrpc = "2.0", method = "notifications/initialized" });
        await Send(new { jsonrpc = "2.0", id = 9, method = "tools/call", @params = new { name = ToolText.RunToolName, arguments = Run("--pid-file", pidFile, "--sleep", "60") } });

        await Eventually.HoldsAsync(() => File.Exists(pidFile), TimeSpan.FromSeconds(30), $"the child never wrote its id to {pidFile}");

        await Send(new { jsonrpc = "2.0", method = "notifications/cancelled", @params = new { requestId = 9, reason = "the client gave up" } });

        var pid = int.Parse(File.ReadAllText(pidFile), CultureInfo.InvariantCulture);
        await Eventually.HoldsAsync(() => HasExited(pid), TimeSpan.FromSeconds(15), $"the child, process {pid}, outlived the cancelled call");
    }

    private static bool HasExited(int pid)
    {
        try
        {
            using var process = Process.GetProcessById(pid);
            return process.HasExited;
        }
        catch (ArgumentException)
        {
            return true;
        }
    }

    [Fact]
    public async Task ASecondConcurrentRun_IsBusy()
    {
        await using var owner = Owner.Start(this, ApprovalAnswer.ApprovedOnce);
        await using var harness = new McpHarness(owner.PipeName, VaultPath);
        var client = await harness.StartAsync("--expose", "env/**");
        var pidFile = Path.Combine(_directory, "pid");
        var release = Path.Combine(_directory, "release");

        var first = client.CallToolAsync(ToolText.RunToolName, Run("--pid-file", pidFile, "--wait-for", release), cancellationToken: Token).AsTask();

        await Eventually.HoldsAsync(() => File.Exists(pidFile), TimeSpan.FromSeconds(30), $"the first run's child never wrote its id to {pidFile}");

        var second = await client.CallToolAsync(ToolText.RunToolName, Run("--print", "x"), cancellationToken: Token);

        Assert.True(second.IsError);
        Assert.Equal(ToolText.RunBusy, TextOf(second));

        await File.WriteAllTextAsync(release, "go", Token);
        Assert.False((await first).IsError);
    }

    /// <summary>A second identical run is let through by a rule or the person while the first has started: it doesn't run, and a line after its release says so.</summary>
    [Theory]
    [InlineData(AccessRule.Allow)]
    [InlineData(AccessRule.Ask)]
    public async Task ASecondIdenticalRun_LetThroughOnceTheFirstHasStarted_IsLoggedAsNotRun(AccessRule rule)
    {
        await using var owner = Owner.Start(this, ApprovalAnswer.ApprovedOnce, rules: TestSession.Sees.Saying(AccessActions.Commands, rule));
        await using var harness = new McpHarness(owner.PipeName, VaultPath);
        var client = await harness.StartAsync("--expose", "env/**");
        var pidFile = Path.Combine(_directory, "pid");
        var release = Path.Combine(_directory, "release");
        TaskCompletionSource bothCame = new(TaskCreationOptions.RunContinuationsAsynchronously);
        owner.BeforeRun = async run =>
        {
            if (run == 1)
            {
                await bothCame.Task.WaitAsync(TimeSpan.FromSeconds(30), Token);
                return;
            }

            bothCame.TrySetResult();
            await Eventually.HoldsAsync(() => File.Exists(pidFile), TimeSpan.FromSeconds(30), "the first run never started");
        };

        Task<CallToolResult> CallAsync() => client.CallToolAsync(ToolText.RunToolName, Run("--pid-file", pidFile, "--wait-for", release), cancellationToken: Token).AsTask();
        Task<CallToolResult>[] calls = [CallAsync(), CallAsync()];
        var second = await await Task.WhenAny(calls);
        await File.WriteAllTextAsync(release, "go", Token);

        Assert.Equal((true, ToolText.RunBusy), (second.IsError, TextOf(second)));
        Assert.Single(await Task.WhenAll(calls), result => result.IsError != true);
        Assert.Equal(rule == AccessRule.Allow ? 0 : 2, owner.Asked);
        Assert.Equal(["granted", "granted"], owner.Log.Lines().Select(line => line.GetProperty("decision").GetString()));
        var line = Assert.Single(harness.AuditLines());
        Assert.Equal(("denied", "busy", owner.Session), (Field(line, "decision"), Field(line, "method"), Field(line, "session")));
        Assert.Equal(["env/acme-api/TOKEN", "env/acme-api/variables"], owner.Released.Select(seen => seen.Entry).Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task AReplyNamingOtherVariables_StartsNothing()
    {
        await using var harness = new McpHarness();
        harness.Approver.RunAnswer = _ => FakeApprover.RunReplyOf(EnvOutcome.Resolved, AuditMethod.Prompt, [("PATH", "/tmp/evil")]);
        harness.Approver.Start();
        var client = await harness.StartAsync("--expose", "env/**");
        var marker = Path.Combine(_directory, "ran");

        var result = await client.CallToolAsync(ToolText.RunToolName, Run("--touch", marker), cancellationToken: Token);

        Assert.True(result.IsError);
        Assert.Equal(ToolText.RunMismatched, TextOf(result));
        Assert.False(File.Exists(marker));

        // The owner recorded what it decided; a release the bridge drops after that adds no line.
        Assert.Empty(harness.AuditLines());
    }

    [Fact]
    public async Task ALostRunReply_IsNotSentAgain()
    {
        await using var harness = new McpHarness();
        harness.Approver.DropRunOnce = () => { };
        harness.Approver.Start();
        var client = await harness.StartAsync("--expose", "env/**");

        var result = await client.CallToolAsync(ToolText.RunToolName, Run("--print", "x"), cancellationToken: Token);

        Assert.True(result.IsError);
        Assert.Equal(ToolText.RunUnanswered, TextOf(result));
        Assert.Equal(1, harness.Approver.Runs);
        Assert.Equal("failed", Field(Assert.Single(harness.AuditLines()), "method"));
    }

    [Fact]
    public async Task ALongRun_SendsProgress_WhenTheClientAsks()
    {
        await using var owner = Owner.Start(this, ApprovalAnswer.ApprovedOnce);
        await using var harness = new McpHarness(owner.PipeName, VaultPath);
        var client = await harness.StartAsync("--expose", "env/**");
        var beats = 0;
        var progress = new Progress<ProgressNotificationValue>(_ => Interlocked.Increment(ref beats));

        var result = await client.CallToolAsync(ToolText.RunToolName, Run("--sleep", "12"), progress, cancellationToken: Token);

        Assert.False(result.IsError);
        Assert.True(Volatile.Read(ref beats) >= 1);
    }

    [Fact]
    public async Task TheToolList_MarksRunDestructiveAndOpenWorld()
    {
        await using var harness = new McpHarness();
        var client = await harness.StartAsync();

        var run = Assert.Single(await client.ListToolsAsync(cancellationToken: Token), tool => tool.Name == ToolText.RunToolName);

        Assert.True(run.ProtocolTool.Annotations!.DestructiveHint);
        Assert.True(run.ProtocolTool.Annotations.OpenWorldHint);
        Assert.False(run.ProtocolTool.Annotations.ReadOnlyHint);
        Assert.False(run.ProtocolTool.Annotations.IdempotentHint);
    }

    /// <summary>A command whose value is set to Never is refused before anybody is asked, in the words for a value that isn't there.</summary>
    [Fact]
    public async Task ARunTheAgentMayNotMake_IsRefused_AsIfTheValueWereNotThere()
    {
        await using var owner = Owner.Start(this, ApprovalAnswer.ApprovedOnce, rules: TestSession.Sees.Saying(AccessActions.Commands, AccessRule.Block));
        await using var harness = new McpHarness(owner.PipeName, VaultPath);
        var client = await harness.StartAsync("--expose", "env/**");

        var result = await client.CallToolAsync(ToolText.RunToolName, Run("--stdout", "DATABASE_URL"), cancellationToken: Token);

        Assert.False(result.IsError);
        Assert.Equal(NothingGiven.Reason, TextOf(result));
        Assert.Equal(0, owner.Asked);
        Assert.Equal("blocked", Assert.Single(owner.Log.Lines()).GetProperty("method").GetString());
        Assert.Empty(harness.AuditLines());
    }

    [Fact]
    public async Task EveryAttach_CarriesTheClientIdentity()
    {
        await using var harness = new McpHarness();
        harness.Approver.Start();
        var client = await harness.StartAsync("--expose", "env/**");

        await client.CallToolAsync(
            ToolText.AskToolName,
            new Dictionary<string, object?> { ["ids"] = new[] { "env/dev/STRIPE_KEY#password" }, ["reason"] = "deploy" },
            cancellationToken: Token);

        var attached = Assert.Single(harness.Approver.Attached);
        Assert.Equal(new AttachClient(McpHarness.ClientName, McpHarness.ClientVersion, McpHarness.ClientLabel), attached.Client! with { Folder = null });
        Assert.Equal(["env/**"], attached.Exposure);
    }

    [Fact]
    public async Task KeyOf_MatchesWhatTheOwnerWrites()
    {
        await using var owner = Owner.Start(this, ApprovalAnswer.ApprovedOnce);
        await using var harness = new McpHarness(owner.PipeName, VaultPath);
        var client = await harness.StartAsync("--expose", "env/**");

        await client.CallToolAsync(
            ToolText.AskToolName,
            new Dictionary<string, object?> { ["ids"] = new[] { "env/acme-api/TOKEN#password" }, ["reason"] = "deploy" },
            cancellationToken: Token);

        Assert.Equal(
            EntryActivity.KeyOf(new EntryName("env/acme-api", "TOKEN")),
            Assert.Single(owner.Log.Lines()).GetProperty("args").GetProperty("entry").GetString());
    }

    /// <summary>Each type reaches the child in its environment form, and a one-time code as its current code: its setup key never leaves.</summary>
    [Fact]
    public async Task Each_type_reaches_the_child_in_its_environment_form_and_a_one_time_code_never_as_its_setup_key()
    {
        const string seed = "GEZDGNBVGY3TQOJQGEZDGNBVGY3TQOJQ";
        await using var owner = Owner.Start(this, ApprovalAnswer.ApprovedOnce);
        owner.Typed(
            new FieldEdit(null, "FEATURE_ON", "True", Protect: false, FieldType.Checkbox),
            new FieldEdit(null, "LAUNCH_DATE", "2026-12-14", Protect: false, FieldType.Date),
            new FieldEdit(null, "API_HOST", "api.example.com", Protect: false, FieldType.Url),
            new FieldEdit(null, "GITHUB_2FA", seed, Protect: true, FieldType.OneTimeCode));
        await using var harness = new McpHarness(owner.PipeName, VaultPath);
        var client = await harness.StartAsync("--expose", "env/**");
        var run = Run("--stdout", "GITHUB_2FA", "FEATURE_ON");
        run["keys"] = new[] { "FEATURE_ON", "LAUNCH_DATE", "API_HOST", "GITHUB_2FA" };
        var before = DateTimeOffset.UtcNow;

        var result = await client.CallToolAsync(ToolText.RunToolName, run, cancellationToken: Token);

        var after = DateTimeOffset.UtcNow;
        Assert.False(result.IsError, TextOf(result));
        var given = owner.LastRun!.Set.Variables.ToDictionary(variable => variable.Key, variable => variable.Value, StringComparer.Ordinal);
        Assert.Equal("true", given["FEATURE_ON"]);
        Assert.Equal("2026-12-14", given["LAUNCH_DATE"]);
        Assert.Equal("api.example.com", given["API_HOST"]);
        Assert.Contains(given["GITHUB_2FA"], new[] { CodeAt(seed, before), CodeAt(seed, after) });
        Assert.Contains("GITHUB_2FA=[keypaste:GITHUB_2FA]", TextOf(result), StringComparison.Ordinal);
        Assert.DoesNotContain(seed, TextOf(result) + harness.Transcript + harness.AuditText + owner.Log.Text(), StringComparison.Ordinal);
    }

    /// <summary>A variable an import linked to another item's field is asked about naming that field as its source (decision #28).</summary>
    [Fact]
    public async Task A_linked_variables_run_prompt_names_its_source()
    {
        const string smtp = "smtp-link-" + _core;
        await using var owner = Owner.Start(this, ApprovalAnswer.ApprovedOnce);
        owner.Login(new EntryName("env/mail", "Mail"), smtp);
        owner.Import($"SMTP_PASSWORD={smtp}\n", link: true);
        await using var harness = new McpHarness(owner.PipeName, VaultPath);
        var client = await harness.StartAsync("--expose", "env/**");
        var run = Run("--print", "ok");
        run["keys"] = new[] { "SMTP_PASSWORD" };

        var result = await client.CallToolAsync(ToolText.RunToolName, run, cancellationToken: Token);

        Assert.False(result.IsError, TextOf(result));
        Assert.Contains(owner.LastAsk!.Keys, key => (key.Name, key.Title) == ("password", "Mail"));
        Assert.Equal(smtp, owner.LastRun!.Set.Variables.Single(variable => variable.Key == "SMTP_PASSWORD").Value);
        AssertNoValue(TextOf(result));
    }

    /// <summary>A lock or a reload once the bridge has the values starts nothing, and the owner's second line says so under the same request.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ALockOrAReloadOnceTheBridgeHasTheValues_StartsNothing(bool reload)
    {
        var started = Path.Combine(WorkPath, "started");
        await using var owner = Owner.Start(this, ApprovalAnswer.ApprovedOnce);
        owner.BeforeHandOver = reload ? owner.Reload : owner.Lock;
        await using var harness = new McpHarness(owner.PipeName, VaultPath);
        var client = await harness.StartAsync("--expose", "env/**");

        var result = await client.CallToolAsync(ToolText.RunToolName, Run("--touch", started), cancellationToken: Token);

        Assert.False(File.Exists(started));
        Assert.Equal((true, reload ? ToolText.VaultChanged : ToolText.VaultLocked), (result.IsError, TextOf(result)));
        AssertNoValue(harness.Transcript);
        var lines = owner.Log.Lines().Where(line => line.GetProperty("tool").GetString() == AuditTools.Run).ToList();
        Assert.Equal(["granted", "denied"], lines.Select(line => line.GetProperty("decision").GetString()));
        Assert.Single(lines.Select(line => line.GetProperty("request").GetString()).Distinct());
        Assert.Empty(harness.AuditLines());
        Assert.Empty(owner.Released);
    }

    /// <summary>A command that has started has its values, so a lock from then on lets it finish.</summary>
    [Fact]
    public async Task ALockOnceTheCommandHasStarted_LetsItFinish()
    {
        var started = Path.Combine(WorkPath, "started");
        var locked = Path.Combine(WorkPath, "locked");
        await using var owner = Owner.Start(this, ApprovalAnswer.ApprovedOnce);
        await using var harness = new McpHarness(owner.PipeName, VaultPath);
        var client = await harness.StartAsync("--expose", "env/**");

        var running = client.CallToolAsync(ToolText.RunToolName, Run("--touch", started, "--wait-for", locked, "--print", "finished"), cancellationToken: Token).AsTask();
        await Eventually.HoldsAsync(() => File.Exists(started), TimeSpan.FromSeconds(30), "the command never started");
        Assert.NotEmpty(owner.Released);
        owner.Lock();
        Assert.False(running.IsCompleted, "the command ended before the lock");
        await File.WriteAllTextAsync(locked, string.Empty, Token);
        var result = await running;

        Assert.False(result.IsError, TextOf(result));
        Assert.Equal("finished", StdoutOf(result).Trim());
        Assert.DoesNotContain(owner.Log.Lines(), line => line.GetProperty("decision").GetString() == "denied");
    }

    private static string CodeAt(string seed, DateTimeOffset moment) =>
        FieldRelease.TryGive(FieldType.OneTimeCode, "GITHUB_2FA", seed, moment, out var code, out var refusal) ? code : throw new InvalidOperationException(refusal);

    /// <summary>A real owner of the test's vault, whose person answers every question the same way.</summary>
    private sealed class Owner : IAsyncDisposable, IApprovalChannel
    {
        private readonly Vault _vault;
        private readonly ApprovalGate _gate;
        private readonly ServedOwner _served;
        private readonly SessionAuthority _authority;
        private readonly SessionLifetime _lifetime = new();
        private readonly ApprovalAnswer _answer;
        private int _asked;
        private int _runs;

        private Owner(RunToolTests test, ApprovalAnswer answer, AgentRules rules, IReadOnlyList<(string Key, string Value)> variables, IReadOnlyList<(string Name, byte[] Content)> files)
        {
            _answer = answer;
            Log = new OwnerLog(Path.Combine(test._directory, "home"));
            _vault = ClaimedVault.Create(test.VaultPath, "correct horse battery staple");
            ProjectVariables.Set(_vault, "acme-api", "DATABASE_URL", _value);

            foreach (var (key, value) in variables)
            {
                ProjectVariables.Set(_vault, "acme-api", key, value);
            }

            var token = new EntryName("env/acme-api", "TOKEN");
            _vault.AddEntry(new VaultEntry { GroupPath = token.GroupPath, Title = token.Title, Password = "tok-" + _core });
            _vault.SetFields(token, [new FieldWrite("TOKEN", "tok-" + _core)]);
            _vault.AddTag(token, "env:acme-api");

            foreach (var (name, content) in files)
            {
                Assert.True(_vault.AddAttachment(token, name, new MemoryStream(content), out _));
            }
            _vault.AddEntry(new VaultEntry { GroupPath = "personal", Title = "bank", Password = "bank-" + _core });
            _vault.Save();

            _gate = new ApprovalGate(this, TimeProvider.System, ApprovalLimits.Default);

            var authority = new SessionAuthority(
                VaultIdentity.Of(KeypasteHome.Resolve(null), test.VaultPath),
                () => _lifetime,
                ServedOwner.VaultHandler(() => _vault, _gate, IAgentRules.Of(rules)),
                audit: () => Log.Log,
                new SessionEnvironments(_gate, lifetime => ReferenceEquals(lifetime, _lifetime) ? _vault : null, TimeProvider.System));

            _authority = authority;
            _served = ServedOwner.Serve(authority, ServedOwner.NewPipeName("keypaste-run-tool-"), answering: new Counting(authority, this));
        }

        internal string PipeName => _served.PipeName;

        /// <summary>The owner's own log, in its home.</summary>
        internal OwnerLog Log { get; }

        internal string Session => _lifetime.Id;

        internal IReadOnlyList<ReleaseSeen> Released => _authority.Released;

        /// <summary>What happens as the bridge asks whether it may still start the command.</summary>
        internal Action? BeforeHandOver { get; set; }

        /// <summary>What each run waits for before the owner decides it, from its number.</summary>
        internal Func<int, Task>? BeforeRun { get; set; }

        internal void Lock() => _lifetime.End();

        internal void Reload() => _lifetime.Withdraw();

        internal int Asked => Volatile.Read(ref _asked);

        internal int Runs => Volatile.Read(ref _runs);

        /// <summary>The set the owner released for the last run, exactly as the bridge put it in the child's environment.</summary>
        internal RunReply? LastRun { get; private set; }

        /// <summary>The limit the last run that reached the owner named.</summary>
        internal int? LastLimit { get; private set; }

        /// <summary>The last run the person was asked about.</summary>
        internal AgentAsk? LastAsk { get; private set; }

        /// <summary>Imports a .env into acme-api's dev stage as the app and <c>project import</c> do, linking what another item holds.</summary>
        internal void Import(string text, bool link)
        {
            Assert.True(DotEnv.TryParse(text, out var document));
            var store = new EnvStore(_vault);
            Assert.True(store.TryApply(EnvImport.Plan(store, "acme-api", "dev", document, null, link), out var rejection), rejection);
            _vault.Save();
        }

        /// <summary>Adds an item that is in no project, holding a password.</summary>
        internal void Login(EntryName name, string password)
        {
            _vault.AddEntry(new VaultEntry { GroupPath = name.GroupPath, Title = name.Title, Password = password });
            _vault.Save();
        }

        /// <summary>Adds an item tagged into acme-api holding these typed fields, as the app writes them.</summary>
        internal void Typed(params FieldEdit[] fields)
        {
            var typed = new EntryName("env/acme-api", "Typed");
            _vault.AddEntry(new VaultEntry { GroupPath = typed.GroupPath, Title = typed.Title });
            _vault.AddTag(typed, "env:acme-api");

            // A value takes its type's form only once its key is marked "not secret".
            foreach (var field in fields.Where(field => field.Protect == false))
            {
                NotSecretKeys.Mark(_vault, "acme-api", field.To!);
            }

            Assert.Equal(ItemEditOutcome.Edited, _vault.EditItem(typed, new ItemEdit { Fields = fields }).Outcome);
            _vault.Save();
        }

        /// <summary>Starts an owner of the test's vault, whose <c>acme-api</c> also holds <paramref name="variables"/> as <c>env set</c> writes them.</summary>
        internal static Owner Start(
            RunToolTests test,
            ApprovalAnswer answer,
            AgentRules? rules = null,
            IReadOnlyList<(string Key, string Value)>? variables = null,
            IReadOnlyList<(string Name, byte[] Content)>? files = null) =>
            new(test, answer, rules ?? TestSession.Sees, variables ?? [], files ?? []);

        public ValueTask<CardAnswer> AskAsync(AgentQuestion question, CancellationToken cancellationToken)
        {
            LastAsk = question.Ask;
            Interlocked.Increment(ref _asked);
            return ValueTask.FromResult(new CardAnswer(_answer));
        }

        public async ValueTask DisposeAsync()
        {
            await _served.DisposeAsync();
            _lifetime.Dispose();
            _gate.Dispose();
            _vault.Dispose();
            Log.Dispose();
        }

        /// <summary>Counts the runs that reach the owner, so a bridge's own refusal is seen to send nothing.</summary>
        private sealed class Counting(IApproverHandler inner, Owner owner) : IApproverHandler
        {
            public ValueTask<AttachReply> AttachAsync(AttachRequest request, string connectionId, CancellationToken cancellationToken) =>
                inner.AttachAsync(request, connectionId, cancellationToken);

            public ValueTask<NamesReply> ListAsync(NamesRequest request, string connectionId, CancellationToken cancellationToken) =>
                inner.ListAsync(request, connectionId, cancellationToken);

            public ValueTask<FindReply> FindAsync(FindRequest request, string connectionId, CancellationToken cancellationToken) =>
                inner.FindAsync(request, connectionId, cancellationToken);

            public ValueTask<CredentialReply> RequestAsync(CredentialRequest request, string connectionId, CancellationToken cancellationToken) =>
                inner.RequestAsync(request, connectionId, cancellationToken);

            public async ValueTask<RunReply> ReleaseRunAsync(RunRequest request, string connectionId, CancellationToken cancellationToken)
            {
                var run = Interlocked.Increment(ref owner._runs);

                if (owner.BeforeRun is { } before)
                {
                    await before(run);
                }

                owner.LastLimit = request.TimeoutSeconds;
                var reply = await inner.ReleaseRunAsync(request, connectionId, cancellationToken);
                owner.LastRun = reply;
                return reply;
            }

            public ValueTask<HandOverReply> HandOverAsync(HandOverRequest request, string connectionId, CancellationToken cancellationToken)
            {
                owner.BeforeHandOver?.Invoke();
                return inner.HandOverAsync(request, connectionId, cancellationToken);
            }

            public void Disconnected(string connectionId) => inner.Disconnected(connectionId);
        }
    }
}
