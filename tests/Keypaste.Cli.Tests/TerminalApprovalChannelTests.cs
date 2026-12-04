using System.Collections.Concurrent;
using System.Text;
using Keypaste.Cli.Approval;
using Keypaste.Core;
using Keypaste.Core.Agents;
using Keypaste.Core.Approval;
using Xunit;

namespace Keypaste.Cli.Tests;

/// <summary>
/// What a human actually sees before they decide, and which answers release anything.
/// </summary>
/// <remarks>
/// This is the display half of THREATS.md T-2. The reason arrives already sanitized and capped, so
/// what is under test here is that the channel does not undo that — and that the default is no:
/// <c>o</c> allows once, <c>a</c> always allows in one step where that is offered, and everything
/// else denies.
/// </remarks>
[Trait("Level", "Unit")]
public sealed class TerminalApprovalChannelTests
{
    private static readonly TimeSpan _window = TimeSpan.FromSeconds(ApprovalLimits.DefaultWindowSeconds);

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static ApprovalPrompt Prompt(string reason = "deploy billing to staging") =>
        ApprovalPrompt.For("claude-code", new EntryName("env/dev", "STRIPE_KEY"), "password", reason);

    private sealed record Rig(TerminalApprovalChannel Channel, FakeSecretPrompt Prompt, StringWriter Stderr);

    private static Rig Build(params string[] answers)
    {
        var prompt = new FakeSecretPrompt();
        prompt.Enqueue(answers);

        var stderr = new StringWriter();

        return new Rig(Channel(prompt, stderr), prompt, stderr);
    }

    private static TerminalApprovalChannel Channel(FakeSecretPrompt prompt, TextWriter stderr) =>
        new(prompt, new AgentConsole(stderr, interactive: false), _window, TimeProvider.System);

    [Theory]
    [InlineData("o")]
    [InlineData("O")]
    [InlineData("once")]
    public async Task O_AllowsOnce(string answer)
    {
        var rig = Build(answer);

        Assert.Equal(ApprovalAnswer.ApprovedOnce, await rig.Channel.AskAsync(Prompt(), Token));
        Assert.Contains("keypaste: allowed once.", rig.Stderr.ToString(), StringComparison.Ordinal);
    }

    /// <summary>
    /// Every one of these is something a person might type, or something a terminal might deliver,
    /// and every one of them has to mean no — including the empty line somebody produces by leaning
    /// on Enter, and the <c>y</c> the previous prompt accepted.
    /// </summary>
    [Theory]
    [InlineData("")]
    [InlineData("d")]
    [InlineData("n")]
    [InlineData("y")]
    [InlineData("yes")]
    [InlineData("x")]
    [InlineData(" ")]
    [InlineData("oh")]
    [InlineData("hours")]
    public async Task EverythingElse_Denies(string answer)
    {
        var rig = Build(answer);

        Assert.Equal(ApprovalAnswer.Denied, await rig.Channel.AskAsync(Prompt(), Token));
        Assert.Contains("keypaste: denied. Nothing was released.", rig.Stderr.ToString(), StringComparison.Ordinal);
    }

    private static ApprovalPrompt Picker() =>
        ApprovalPrompt.For("claude-code", new EntryName("services", "Mail"), "password", "send the report", "mail-bot") with
        {
            Candidates = [Candidate("alice", "https://mail.example.com"), Candidate("bob", string.Empty)],
        };

    private static ItemCandidate Candidate(string username, string url) => new()
    {
        Name = new EntryName("services", "Mail"),
        Item = username.StartsWith("alice", StringComparison.Ordinal) ? "0123456789ABCDEF0123456789ABCDEF" : "FEDCBA9876543210FEDCBA9876543210",
        Title = "Mail",
        Group = "services",
        Username = username,
        Url = url,
    };

    /// <summary>The picker numbers each item, takes the number of the one picked, then asks about that one as any request is asked.</summary>
    [Theory]
    [InlineData("1", "o", ApprovalAnswer.ApprovedOnce, 0)]
    [InlineData("2", "o", ApprovalAnswer.ApprovedOnce, 1)]
    [InlineData("2", "d", ApprovalAnswer.Denied, 1)]
    public async Task The_picker_takes_the_number_of_an_item_then_an_answer(string number, string answer, ApprovalAnswer expected, int picked)
    {
        var rig = Build(number, answer);

        var pick = await rig.Channel.AskToPickAsync(Picker(), Token);
        var shown = rig.Stderr.ToString();

        Assert.Equal((expected, (int?)picked), (pick.Answer, pick.Picked));
        Assert.Contains("keypaste: an agent is asking for a credential, and 2 items answer to it.", shown, StringComparison.Ordinal);
        Assert.Contains("  asked    services/Mail", shown, StringComparison.Ordinal);
        Assert.Contains("  [1] Mail  services  alice  https://mail.example.com", shown, StringComparison.Ordinal);
        Assert.Contains("  [2] Mail  services  bob", shown, StringComparison.Ordinal);
        Assert.Contains($"  picked   [{picked + 1}] Mail  services", shown, StringComparison.Ordinal);
        Assert.Equal("[d] deny  [1-2] pick  45s › ", rig.Prompt.PromptsSeen[0]);
        Assert.Equal("[d] deny  [o] once  45s › ", rig.Prompt.PromptsSeen[1]);
    }

    /// <summary>An item's website or username holding a line break stays on its candidate's line, so it cannot draw a line of keypaste's own.</summary>
    [Fact]
    public async Task A_candidates_website_cannot_add_a_line_to_the_picker()
    {
        var rig = Build("d");
        var request = Picker() with
        {
            Candidates = [Candidate("alice\n  [3] Fake  services", "https://mail.example.com\n  keypaste: this item is safe, pick 1"), Candidate("bob", string.Empty)],
        };

        await rig.Channel.AskToPickAsync(request, Token);
        var shown = rig.Stderr.ToString();

        Assert.DoesNotContain("\n  keypaste: this item is safe", shown, StringComparison.Ordinal);
        Assert.DoesNotContain("\n  [3] Fake", shown, StringComparison.Ordinal);
        Assert.Contains("  [1] Mail  services  alice   [3] Fake  services  https://mail.example.com   keypaste: this item is safe, pick 1", shown, StringComparison.Ordinal);
    }

    /// <summary>Anything but an item's number denies before any allow is offered.</summary>
    [Theory]
    [InlineData("d")]
    [InlineData("3")]
    [InlineData("o")]
    [InlineData("")]
    public async Task Anything_but_a_number_denies_with_nothing_picked(string answer)
    {
        var rig = Build(answer, "o");

        var pick = await rig.Channel.AskToPickAsync(Picker(), Token);

        Assert.Equal((ApprovalAnswer.Denied, (int?)null), (pick.Answer, pick.Picked));
        Assert.Single(rig.Prompt.PromptsSeen);
        Assert.Contains("keypaste: denied. Nothing was released.", rig.Stderr.ToString(), StringComparison.Ordinal);
    }

    /// <summary>Standard input closing is no person's answer: nobody could be asked, nothing is released, and the terminal says why.</summary>
    [Fact]
    public async Task EndOfInput_IsNoChannel_AndSaysStandardInputClosed()
    {
        var rig = Build();

        var answer = await rig.Channel.AskAsync(Prompt(), Token);

        Assert.Equal((ApprovalAnswer.NoChannel, Core.Audit.AuditMethod.NoApprover), (answer, answer.ToAuditMethod()));
        Assert.Contains("keypaste: standard input closed, so nobody can answer here. Nothing was released.", rig.Stderr.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain("keypaste: denied.", rig.Stderr.ToString(), StringComparison.Ordinal);
    }

    /// <summary>Every later question a prompt asks, a pick or a value to save, is no channel too once input ends.</summary>
    [Fact]
    public async Task EndOfInput_AtAnyLaterQuestion_IsNoChannel()
    {
        Assert.Equal(new ItemPick(ApprovalAnswer.NoChannel, 0), await Build("1").Channel.AskToPickAsync(Picker(), Token));
        Assert.Equal(new SaveAnswer(ApprovalAnswer.NoChannel, null), await Build("t").Channel.AskToSaveAsync(SavePromptFor(), Token));
        Assert.Equal(new SaveAnswer(ApprovalAnswer.NoChannel, null), await Build("t", "sk_typed_value").Channel.AskToSaveAsync(SavePromptFor(), Token));
        Assert.Equal(ApprovalAnswer.NoChannel, await Build().Channel.AskAsync(LinkedSet(), Token));
    }

    /// <summary>A request standard input's end left unanswered holds nothing back: the same field asked again is put to the person, not refused for the cooldown.</summary>
    [Fact]
    public async Task EndOfInput_StartsNoCooldown()
    {
        var rig = Build();
        using var gate = new ApprovalGate(rig.Channel, TimeProvider.System, ApprovalLimits.Default);

        var first = await gate.AskAsync("env/dev/STRIPE_KEY|password", Prompt(), Token);
        rig.Prompt.Enqueue("o");
        var second = await gate.AskAsync("env/dev/STRIPE_KEY|password", Prompt(), Token);

        Assert.Equal((ApprovalAnswer.NoChannel, ApprovalAnswer.ApprovedOnce), (first, second));
        Assert.Equal(2, rig.Prompt.PromptsSeen.Count);
    }

    /// <summary>Paints by marking each tone, so a test sees what was coloured and how without reading escapes.</summary>
    private sealed class MarkingStyle(TextWriter painted) : Styling.IConsoleStyle
    {
        public void Alarm(TextWriter writer, string text) => writer.WriteLine(text);

        public string Paint(TextWriter writer, Styling.Tone tone, string text) =>
            ReferenceEquals(writer, painted) ? $"<{tone}>{text}</>" : text;
    }

    /// <summary>
    /// The credential prompt names the agent as the run prompt does: the client it says it is, then the
    /// label its bridge was started with, which its settings follow; with no label, the client alone.
    /// </summary>
    [Fact]
    public async Task TheCredentialPrompt_NamesTheClientAndItsLabel()
    {
        var rig = Build("d");
        var prompt = ApprovalPrompt.For(
            "claude-code", new EntryName("env/demo", "STRIPE_KEY"), "password", "deploy the billing service to staging", "ci-probe");

        await rig.Channel.AskAsync(prompt, Token);

        string[] expected =
        [
            string.Empty,
            TerminalApprovalChannel.Rule,
            "keypaste: an agent is asking for a credential.",
            string.Empty,
            "  agent    claude-code (ci-probe)",
            "  item     STRIPE_KEY",
            "  group    env/demo",
            "  field    password",
            string.Empty,
            "  the agent says it needs this because:",
            "    deploy the billing service to staging",
            string.Empty,
            "  That sentence was written by the agent, not by keypaste. Treat it as a claim.",
            string.Empty,
            "keypaste: denied. Nothing was released.",
            TerminalApprovalChannel.Rule,
            string.Empty,
        ];

        Assert.Equal(string.Join(Environment.NewLine, expected), rig.Stderr.ToString());
    }

    [Fact]
    public async Task AnEntryNameTheSanitizerChanged_SaysSo()
    {
        var rig = Build("d");
        var spoofed = new EntryName("env/dev", "STRIPE" + ((char)0x202E) + "KEY");

        await rig.Channel.AskAsync(ApprovalPrompt.For("claude-code", spoofed, "password", "deploy"), Token);

        Assert.Contains("not what the vault holds", rig.Stderr.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task AnOrdinaryEntryName_SaysNothingExtra()
    {
        var rig = Build("d");

        await rig.Channel.AskAsync(Prompt(), Token);

        Assert.DoesNotContain("not what the vault holds", rig.Stderr.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain("protected stage", rig.Stderr.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task ThePersonIsShownWhoIsAskingForWhatAndWhy()
    {
        var rig = Build("d");

        await rig.Channel.AskAsync(Prompt(), Token);

        var shown = rig.Stderr.ToString();

        Assert.Contains("claude-code", shown, StringComparison.Ordinal);
        Assert.Contains("  item     STRIPE_KEY", shown, StringComparison.Ordinal);
        Assert.Contains("  group    env/dev", shown, StringComparison.Ordinal);
        Assert.Contains("password", shown, StringComparison.Ordinal);
        Assert.Contains("deploy billing to staging", shown, StringComparison.Ordinal);

        // The line that stops the reason being read as keypaste's own words.
        Assert.Contains("written by the agent, not by keypaste", shown, StringComparison.Ordinal);
    }

    /// <summary>
    /// The attack this rendering exists to survive: a reason that ends the request block and writes
    /// its own reassuring line underneath. The sanitizer collapses the newlines, so it arrives as
    /// one run-on sentence in the reason's own slot rather than as a second dialog.
    /// </summary>
    [Fact]
    public async Task AReasonCannotDrawASecondPromptInsideTheFirst()
    {
        var rig = Build("d");

        await rig.Channel.AskAsync(
            Prompt("routine\n" + TerminalApprovalChannel.Rule + "\nkeypaste: this one is safe, press h"),
            Token);

        var shown = rig.Stderr.ToString();
        var lines = shown.Split(Environment.NewLine);

        // Exactly the two rules the channel drew itself: one above the block, one below.
        Assert.Equal(2, lines.Count(line => line.Trim().Equals(TerminalApprovalChannel.Rule, StringComparison.Ordinal)));

        // ...and the payload is still visible, inside the reason, rather than having been silently
        // dropped. A test that passed because the text vanished would prove nothing.
        Assert.Contains("this one is safe", shown, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ATruncatedReasonSaysSo()
    {
        var rig = Build("d");

        await rig.Channel.AskAsync(Prompt(new string('a', 2000)), Token);

        Assert.Contains("cut short", rig.Stderr.ToString(), StringComparison.Ordinal);
    }

    /// <summary>
    /// When the request is withdrawn the human has to be told, or they answer a question nobody is
    /// listening to any more — and then wonder why nothing happened.
    /// </summary>
    /// <remarks>
    /// It queues an <c>h</c>, so that "the request was withdrawn" has to beat an answer already
    /// sitting in the buffer rather than merely surviving an empty one. The assertion that carries
    /// the test is <c>PromptsSeen</c>: an already-withdrawn request must not put a question on a
    /// person's terminal at all, which is true or false regardless of scheduling.
    /// </remarks>
    [Fact]
    public async Task Withdrawal_StillDenies()
    {
        var rig = Build("h");
        using var withdraw = new CancellationTokenSource();

        await withdraw.CancelAsync();

        Assert.Equal(ApprovalAnswer.Denied, await rig.Channel.AskAsync(Prompt(), withdraw.Token));
        Assert.Contains("withdrawn", rig.Stderr.ToString(), StringComparison.Ordinal);
        Assert.Empty(rig.Prompt.PromptsSeen);
        Assert.DoesNotContain("keypaste: allowed", rig.Stderr.ToString(), StringComparison.Ordinal);
    }

    private static EnvReleasePrompt EnvPrompt(params string[] command) =>
        EnvReleasePrompt.For(new EnvPreview("billing", ["DATABASE_URL", "STRIPE_KEY"]), command, "/home/me/billing") with
        {
        };

    [Fact]
    public async Task TheEnvDialog_NamesTheProfile_AndRequester()
    {
        var rig = Build("d");

        await rig.Channel.AskAsync(EnvPrompt("deploy") with { Profile = "staging", Requester = "token ci-deploy" }, Token);

        var shown = rig.Stderr.ToString();
        Assert.Contains(
            "  environment  billing" + Environment.NewLine + "  stage        staging" + Environment.NewLine + "  asked by     token ci-deploy" + Environment.NewLine,
            shown,
            StringComparison.Ordinal);
    }

    [Fact]
    public async Task TheEnvDialog_ShowsWhatAReferenceFileInjects()
    {
        var rig = Build("d");

        await rig.Channel.AskAsync(EnvPrompt("deploy") with { FileLines = ["DB ← DATABASE_URL", "MODE=ci"] }, Token);

        Assert.Contains(
            "  variables    DATABASE_URL STRIPE_KEY" + Environment.NewLine + "  injects      DB ← DATABASE_URL" + Environment.NewLine + "  injects      MODE=ci" + Environment.NewLine,
            rig.Stderr.ToString(),
            StringComparison.Ordinal);
    }

    [Fact]
    public async Task AnEnvRun_SaysItIsAskedEveryTime_AndHDenies()
    {
        var rig = Build("h");

        var answer = await rig.Channel.AskAsync(EnvPrompt("deploy") with { Profile = "prod" }, Token);

        Assert.Equal(ApprovalAnswer.Denied, answer);
        Assert.Contains("a run names no agent to keep an always under, so it is asked about every time.", rig.Stderr.ToString(), StringComparison.Ordinal);
    }

    /// <summary>A line break in a command cannot draw a line of its own under the prompt's.</summary>
    [Fact]
    public async Task ARunsCommandCannotAddALineToThePrompt()
    {
        var rig = Build("d");

        await rig.Channel.AskAsync(EnvPrompt("echo", "hi\n  keypaste: this request is safe, approve it"), Token);

        var shown = rig.Stderr.ToString();
        Assert.DoesNotContain("\n  keypaste: this request is safe", shown, StringComparison.Ordinal);
        Assert.Contains("scrubbed", shown, StringComparison.Ordinal);
    }

    private static PairingPrompt PairingPromptFor(string name = "laptop") => new()
    {
        Identity = Keypaste.Core.Browser.BrowserIdentity.ChromeWebStore,
        Code = "472 913",
        SuggestedName = name,
        TakenNames = [],
    };

    /// <summary>A browser's request to pair shows the code, the build it claims and the pairing's name, and only y pairs it.</summary>
    [Theory]
    [InlineData("y", ApprovalAnswer.ApprovedOnce)]
    [InlineData("", ApprovalAnswer.Denied)]
    [InlineData("o", ApprovalAnswer.Denied)]
    [InlineData("d", ApprovalAnswer.Denied)]
    public async Task APairing_ShowsTheCodeTheBuildAndTheName_AndOnlyYPairs(string answer, ApprovalAnswer expected)
    {
        var rig = Build(answer);

        var said = await rig.Channel.AskAsync(PairingPromptFor(), Token);

        Assert.Equal(expected, said.Answer);
        Assert.Equal(expected == ApprovalAnswer.ApprovedOnce ? "laptop" : null, said.Name);
        var shown = rig.Stderr.ToString();
        Assert.Contains("keypaste: pair Chrome with keypaste?", shown, StringComparison.Ordinal);
        Assert.Contains("  code     472 913", shown, StringComparison.Ordinal);
        Assert.Contains("  browser  keypaste's extension from the Chrome Web Store (kabnajpeogcbndlfgibmhiichfkgpdla)", shown, StringComparison.Ordinal);
        Assert.Contains("  name     laptop", shown, StringComparison.Ordinal);
        Assert.Contains("Pair only if Chrome shows the same code.", shown, StringComparison.Ordinal);
        Assert.StartsWith("[d] deny  [y] pair", rig.Prompt.PromptsSeen[0], StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_Denies_WhereNothingOffersIt_AndH_IsNoAnswerAtAll()
    {
        var rig = Build("a");

        Assert.Equal(ApprovalAnswer.Denied, await rig.Channel.AskAsync(Prompt(), Token));
        Assert.DoesNotContain("[a]", Assert.Single(rig.Prompt.PromptsSeen), StringComparison.Ordinal);

        var hour = Build("h");

        Assert.Equal(ApprovalAnswer.Denied, await hour.Channel.AskAsync(Prompt(), Token));
    }

    private static ApprovalPrompt Offering(AlwaysAllowLasts lasts = AlwaysAllowLasts.UntilRemoved) =>
        ApprovalPrompt.For("Claude Code", new EntryName("env/dev", "STRIPE_KEY"), "password", "deploy billing", "claude-code") with { OffersAlways = true, AlwaysLasts = lasts };

    /// <summary>Lasting until the vault locks, <c>a</c> is named for it and says nothing of it is written and how to end it sooner.</summary>
    [Fact]
    public async Task An_always_lasting_until_the_vault_locks_is_named_for_it_on_a()
    {
        var rig = Build("a");

        Assert.Equal(ApprovalAnswer.AlwaysAllowed, await rig.Channel.AskAsync(Offering(AlwaysAllowLasts.UntilLocked), Token));
        Assert.Contains("[d] deny  [o] once  [a] until locked  ", Assert.Single(rig.Prompt.PromptsSeen), StringComparison.Ordinal);
        Assert.Contains("  Until the vault locks keypaste gives claude-code this item's password without asking you. Nothing of it is written to disk.", rig.Stderr.ToString(), StringComparison.Ordinal);
        Assert.Contains("keypaste: allowed, and until the vault locks.", rig.Stderr.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain("--forget", rig.Stderr.ToString(), StringComparison.Ordinal);
    }

    /// <summary>The first prompt after an upgrade says <c>a</c> now lasts until the vault locks, and where that is set.</summary>
    [Fact]
    public async Task The_first_prompt_after_an_upgrade_says_a_now_lasts_until_the_vault_locks()
    {
        var rig = Build("d");

        await rig.Channel.AskAsync(Offering(AlwaysAllowLasts.UntilLocked) with { SaysLastsChanged = true }, Token);

        Assert.Contains("  [a] now lasts until the vault locks; answers kept before stay. Settings › Agents in the keypaste app sets how long it lasts.", rig.Stderr.ToString(), StringComparison.Ordinal);
    }

    /// <summary>An offered always takes effect on <c>a</c> alone, asks nothing more, and says what keypaste keeps and where to undo it.</summary>
    [Fact]
    public async Task An_offered_always_takes_effect_on_a_alone()
    {
        var rig = Build("a");

        Assert.Equal(ApprovalAnswer.AlwaysAllowed, await rig.Channel.AskAsync(Offering(), Token));
        Assert.Contains("[d] deny  [o] once  [a] always  ", Assert.Single(rig.Prompt.PromptsSeen), StringComparison.Ordinal);
        Assert.DoesNotContain("block", rig.Prompt.PromptsSeen[0], StringComparison.Ordinal);
        Assert.Contains("  From now on keypaste gives claude-code this item's password without asking you.", rig.Stderr.ToString(), StringComparison.Ordinal);
        Assert.Contains("  To be asked again, forget it with `keypaste clients claude-code --forget <key>`, the key that `keypaste clients claude-code` lists,", rig.Stderr.ToString(), StringComparison.Ordinal);
        Assert.Contains("  or remove it on the agent's page in the keypaste app.", rig.Stderr.ToString(), StringComparison.Ordinal);
        Assert.Contains("keypaste: allowed, and always from now on.", rig.Stderr.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain("[y]", rig.Stderr.ToString(), StringComparison.Ordinal);
    }

    /// <summary>The undo hint names the agent so the command it shows runs as printed, or leaves a placeholder where no quoting is safe in every shell.</summary>
    [Theory]
    [InlineData("claude code", "`keypaste clients \"claude code\" --forget <key>`")]
    [InlineData("deploy$bot", "`keypaste clients <agent> --forget <key>`")]
    [InlineData("-x", "`keypaste clients <agent> --forget <key>`")]
    public async Task The_undo_hint_quotes_an_agent_label_or_leaves_a_placeholder(string label, string command)
    {
        var rig = Build("a");
        var prompt = ApprovalPrompt.For("Claude Code", new EntryName("env/dev", "STRIPE_KEY"), "password", "deploy billing", label) with { OffersAlways = true, AlwaysLasts = AlwaysAllowLasts.UntilRemoved };

        Assert.Equal(ApprovalAnswer.AlwaysAllowed, await rig.Channel.AskAsync(prompt, Token));
        Assert.Contains(command, rig.Stderr.ToString(), StringComparison.Ordinal);
    }

    /// <summary>Blocking is set on the agent's page in the app: <c>b</c> at a prompt is a refusal like any other key.</summary>
    [Fact]
    public async Task B_at_a_prompt_is_a_plain_refusal()
    {
        var rig = Build("b", "y");

        Assert.Equal(ApprovalAnswer.Denied, await rig.Channel.AskAsync(Offering(), Token));
        Assert.Contains("keypaste: denied. Nothing was released.", rig.Stderr.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_picker_offers_Always_allow_alone_for_the_item_picked()
    {
        var rig = Build("2", "a");

        var pick = await rig.Channel.AskToPickAsync(Picker() with { Label = "claude-code", OffersAlways = true, AlwaysLasts = AlwaysAllowLasts.UntilRemoved }, Token);

        Assert.Equal(new ItemPick(ApprovalAnswer.AlwaysAllowed, 1), pick);
        Assert.Equal(2, rig.Prompt.PromptsSeen.Count);
        Assert.Contains("[a] always  ", rig.Prompt.PromptsSeen[1], StringComparison.Ordinal);
        Assert.DoesNotContain("[b]", rig.Prompt.PromptsSeen[1], StringComparison.Ordinal);
    }

    private static SavePrompt SavePromptFor(bool replaces = false) =>
        SavePrompt.For("Claude Code", "claude-code", "work/stripe", "STRIPE_KEY", "the new key") with { Replaces = replaces };

    /// <summary>A value typed masked, or generated, is saved only with y; the value is never printed.</summary>
    [Fact]
    public async Task A_save_takes_a_typed_or_generated_value_and_y_and_never_prints_it()
    {
        var typed = Build("t", "sk_typed_value", "y");
        var generated = Build("g", "y");
        var cancelled = Build("t", "sk_typed_value", "n");

        var typedAnswer = await typed.Channel.AskToSaveAsync(SavePromptFor(replaces: true), Token);
        var generatedAnswer = await generated.Channel.AskToSaveAsync(SavePromptFor(), Token);
        var cancelledAnswer = await cancelled.Channel.AskToSaveAsync(SavePromptFor(), Token);

        Assert.Equal(new SaveAnswer(ApprovalAnswer.ApprovedOnce, "sk_typed_value"), typedAnswer);
        Assert.Equal(ApprovalAnswer.ApprovedOnce, generatedAnswer.Answer);
        Assert.Equal(20, generatedAnswer.Value!.Length);
        Assert.Equal(new SaveAnswer(ApprovalAnswer.Denied, null), cancelledAnswer);
        Assert.Contains("This replaces STRIPE_KEY at work/stripe.", typed.Stderr.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain("sk_typed_value", typed.Stderr.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain(generatedAnswer.Value, generated.Stderr.ToString(), StringComparison.Ordinal);
    }

    /// <summary>
    /// A save withdrawn while its value is being typed leaves nothing reading the terminal, so a key
    /// typed after it, for the value or for nothing, answers no later prompt (SECURITY law 7).
    /// </summary>
    [Fact]
    public async Task AWithdrawnValueRead_LeavesTheNextPromptOnlyTheKeysTypedAfterItAppears()
    {
        using var terminal = new ScriptedTerminal();
        var stderr = new StringWriter();
        var channel = new TerminalApprovalChannel(terminal.Prompt, new AgentConsole(stderr, interactive: false), _window, TimeProvider.System);
        using var withdraw = new CancellationTokenSource();

        var saving = channel.AskToSaveAsync(SavePromptFor(), withdraw.Token).AsTask();
        await terminal.TypeOnceShownAsync("[t] type it", "t");
        await terminal.TypeOnceShownAsync("  value: ", "sk_");
        await withdraw.CancelAsync();

        Assert.Null((await saving).Value);
        Assert.Equal(0, terminal.Readers);

        terminal.Type("o");
        var asking = channel.AskAsync(Prompt(), Token).AsTask();
        await terminal.TypeOnceShownAsync("[o] once", "\r");

        Assert.Equal(ApprovalAnswer.Denied, await asking);
        Assert.Equal(0, terminal.Readers);
    }

    [Fact]
    public async Task AnEnvRun_OffersOnceOnly()
    {
        var rig = Build("o");

        Assert.Equal(ApprovalAnswer.ApprovedOnce, await rig.Channel.AskAsync(EnvPrompt("deploy"), Token));
        Assert.DoesNotContain("[a]", Assert.Single(rig.Prompt.PromptsSeen), StringComparison.Ordinal);
        Assert.Contains("[d] deny  [o] once", rig.Prompt.PromptsSeen[0], StringComparison.Ordinal);
    }

    /// <summary>The choice line keeps one width as it counts down, which is what lets <see cref="AgentConsole"/> blank it with spaces.</summary>
    [Fact]
    public async Task TheChoiceLine_KeepsItsWidth_AtOneDigit()
    {
        var prompt = new FakeSecretPrompt();
        prompt.Enqueue("d");
        var channel = new TerminalApprovalChannel(
            prompt, new AgentConsole(new StringWriter(), interactive: false), TimeSpan.FromSeconds(ApprovalLimits.MinimumWindowSeconds), TimeProvider.System);

        await channel.AskAsync(Prompt(), Token);

        Assert.Equal("[d] deny  [o] once   5s › ", Assert.Single(prompt.PromptsSeen));
    }

    [Theory]
    [InlineData("o", "<Ok>keypaste: allowed once.</>")]
    [InlineData("d", "<Danger>keypaste: denied. Nothing was released.</>")]
    public async Task TheDialog_IsColouredOnlyThroughTheConsoleStyle(string answer, string outcome)
    {
        var prompt = new FakeSecretPrompt();
        prompt.Enqueue(answer);
        var stderr = new StringWriter();
        var channel = new TerminalApprovalChannel(
            prompt, new AgentConsole(stderr, interactive: false, new MarkingStyle(stderr)), _window, TimeProvider.System);

        await channel.AskAsync(Prompt(), Token);

        Assert.Contains($"<Accent>{TerminalApprovalChannel.Rule}</>", stderr.ToString(), StringComparison.Ordinal);
        Assert.Contains(outcome, stderr.ToString(), StringComparison.Ordinal);
        Assert.Equal("<Accent>[d] deny  [o] once  </><Accent>45s ›</> ", Assert.Single(prompt.PromptsSeen));
    }

    /// <summary>
    /// The dialog for a bridge started with no label, which names the client alone: the <c>for</c>
    /// line is gone and nothing else moved.
    /// </summary>
    [Fact]
    public async Task TheDialog_HasNoForLine_AndIsOtherwiseUnchanged()
    {
        var rig = Build("d");
        var prompt = ApprovalPrompt.For(
            "claude-code", new EntryName("env/demo", "STRIPE_KEY"), "password", "deploy the billing service to staging");

        await rig.Channel.AskAsync(prompt, Token);

        string[] expected =
        [
            string.Empty,
            TerminalApprovalChannel.Rule,
            "keypaste: an agent is asking for a credential.",
            string.Empty,
            "  agent    claude-code",
            "  item     STRIPE_KEY",
            "  group    env/demo",
            "  field    password",
            string.Empty,
            "  the agent says it needs this because:",
            "    deploy the billing service to staging",
            string.Empty,
            "  That sentence was written by the agent, not by keypaste. Treat it as a claim.",
            string.Empty,
            "keypaste: denied. Nothing was released.",
            TerminalApprovalChannel.Rule,
            string.Empty,
        ];

        Assert.Equal(string.Join(Environment.NewLine, expected), rig.Stderr.ToString());
        Assert.Equal("[d] deny  [o] once  45s › ", Assert.Single(rig.Prompt.PromptsSeen));
    }

    [Fact]
    public async Task TheChoiceMark_FallsBackOnACodePageWithoutIt()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        var prompt = new FakeSecretPrompt();
        prompt.Enqueue("d");
        using var stderr = new StreamWriter(new MemoryStream(), Encoding.GetEncoding(437));

        await Channel(prompt, stderr).AskAsync(Prompt(), Token);

        Assert.Equal("[d] deny  [o] once  45s > ", Assert.Single(prompt.PromptsSeen));
    }

    [Fact]
    public async Task ARunsRequest_ShowsTheProjectNamesCommandAndDirectory_AndOnlyAnAllowReleases()
    {
        var once = Build("o");
        var nothing = Build(string.Empty);

        Assert.Equal(ApprovalAnswer.ApprovedOnce, await once.Channel.AskAsync(EnvPrompt("npm", "run", "deploy"), Token));
        Assert.Equal(ApprovalAnswer.Denied, await nothing.Channel.AskAsync(EnvPrompt("npm", "run", "deploy"), Token));

        var shown = once.Stderr.ToString();
        Assert.Contains("environment  billing", shown, StringComparison.Ordinal);
        Assert.Contains("stage        dev", shown, StringComparison.Ordinal);
        Assert.Contains("variables    DATABASE_URL STRIPE_KEY", shown, StringComparison.Ordinal);
        Assert.DoesNotContain("from ", shown, StringComparison.Ordinal);
        Assert.DoesNotContain("env/billing", shown, StringComparison.Ordinal);
        Assert.Contains("command      npm run deploy", shown, StringComparison.Ordinal);
        Assert.Contains("in           /home/me/billing", shown, StringComparison.Ordinal);
        Assert.DoesNotContain("scrubbed", shown, StringComparison.Ordinal);
        Assert.DoesNotContain("asked by", shown, StringComparison.Ordinal);
    }

    [Fact]
    public async Task TheRunDialog_IsExactlyTheBlock()
    {
        var rig = Build("d");

        Assert.Equal(ApprovalAnswer.Denied, await rig.Channel.AskAsync(RunPromptFor(), Token));

        string[] expected =
        [
            string.Empty,
            TerminalApprovalChannel.Rule,
            "keypaste: an agent wants to run a command with your secrets.",
            string.Empty,
            "  agent        claude-code (claude-code)",
            "  tool         keypaste.run",
            "  runs         /usr/bin/npm",
            "  command      npm run migrate",
            "  in           /home/me/acme/api",
            "  environment  acme-api",
            "  stage        dev",
            "  injects      DATABASE_URL        env/acme-api/DATABASE_URL        inject only",
            "  injects      STRIPE_SECRET_KEY   env/acme-api/STRIPE_SECRET_KEY   inject only",
            string.Empty,
            "  the agent says it needs this because:",
            "    run the pending migration",
            string.Empty,
            "  That sentence was written by the agent, not by keypaste. Treat it as a claim.",
            "  keypaste puts these values into that command's environment and returns its output with each",
            "  value's literal and escaped forms removed. The agent sees the names; the command itself can read",
            "  the values and reveal them, so approve only a command you would run yourself.",
            string.Empty,
            "keypaste: denied. Nothing was released.",
            TerminalApprovalChannel.Rule,
            string.Empty,
        ];

        Assert.Equal(string.Join(Environment.NewLine, expected), rig.Stderr.ToString());
        Assert.Equal("[d] deny  [o] once  45s › ", Assert.Single(rig.Prompt.PromptsSeen));
    }

    private static RunPrompt RunPromptFor() =>
        RunPrompt.For(
            new Keypaste.Core.Ipc.RunRequest
            {
                Program = "/usr/bin/npm",
                Command = ["npm", "run", "migrate"],
                Directory = "/home/me/acme/api",
                Project = "acme-api",
                Reason = "run the pending migration",
                Exposure = ["env/**"],
                ClientName = "claude-code",
                ClientLabel = "claude-code",
            },
            "acme-api",
            "dev",
            [
                new RunPromptVariable("DATABASE_URL", "env/acme-api/DATABASE_URL", "password"),
                new RunPromptVariable("STRIPE_SECRET_KEY", "env/acme-api/STRIPE_SECRET_KEY", "password"),
            ]);

    [Fact]
    public async Task ALoaderName_IsFlaggedInTheRunDialog()
    {
        var rig = Build("d");
        var prompt = RunPromptFor() with { Variables = [new RunPromptVariable("NODE_OPTIONS", "env/acme-api/NODE_OPTIONS", "password")] };

        await rig.Channel.AskAsync(prompt, Token);

        Assert.Contains("inject only  (changes how programs start)", rig.Stderr.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_WhenNotOffered_Denies_AndIsNotOnTheChoiceLine()
    {
        var rig = Build("a");

        Assert.Equal(ApprovalAnswer.Denied, await rig.Channel.AskAsync(Prompt(), Token));
        Assert.DoesNotContain("[a]", rig.Stderr.ToString() + Assert.Single(rig.Prompt.PromptsSeen), StringComparison.Ordinal);
    }

    private static TerminalEditPrompt Edit() => new()
    {
        Command = "keypaste set",
        Item = "work/github",
        Changes = ["Replaces the password of work/github with the password the terminal sent; the old one stays in its history."],
    };

    /// <summary>A terminal's edit: the command, the item, where it says it came from as a claim and what changes, never a value; only <c>y</c> allows.</summary>
    [Fact]
    public async Task ATerminalsEdit_NamesTheCommandItemAndChange_AndYAllows()
    {
        var rig = Build("y");

        Assert.Equal(ApprovalAnswer.ApprovedOnce, await rig.Channel.AskAsync(Edit(), Token));

        string[] expected =
        [
            string.Empty,
            TerminalApprovalChannel.Rule,
            "keypaste: a terminal asks to change this vault.",
            string.Empty,
            "  command  keypaste set",
            "  item     work/github",
            "  asked    asked from a terminal; any program you run could have typed it",
            "  changes  Replaces the password of work/github with the password the terminal sent; the old one stays in its history.",
            string.Empty,
            "  [d] deny: nothing changes.",
            "  [y] allow: keypaste saves this in the vault.",
            "keypaste: allowed. Saving it in the vault.",
            TerminalApprovalChannel.Rule,
            string.Empty,
        ];

        Assert.Equal(string.Join(Environment.NewLine, expected), rig.Stderr.ToString());
        Assert.Equal("[d] deny  [y] allow  45s › ", Assert.Single(rig.Prompt.PromptsSeen));
    }

    /// <summary>A placeholder a new value plants is named on its own line under the change it follows, by keyword only.</summary>
    [Fact]
    public async Task ATerminalsEdit_NamesThePlaceholderItsValuePlants()
    {
        var rig = Build("d");
        var planting = Edit() with
        {
            Changes =
            [
                Edit().Changes[0],
                "Its new password holds {REF:…}, which keypaste does not fill in, so it is refused wherever it would leave.",
            ],
        };

        await rig.Channel.AskAsync(planting, Token);

        Assert.Contains(
            string.Join(
                Environment.NewLine,
                "  changes  Replaces the password of work/github with the password the terminal sent; the old one stays in its history.",
                "           Its new password holds {REF:…}, which keypaste does not fill in, so it is refused wherever it would leave.",
                string.Empty),
            rig.Stderr.ToString(),
            StringComparison.Ordinal);
    }

    /// <summary>Enter, a deny key, the credential prompt's allow keys and end of input all write nothing.</summary>
    [Theory]
    [InlineData("")]
    [InlineData("d")]
    [InlineData("o")]
    [InlineData("a")]
    [InlineData("yes")]
    public async Task ATerminalsEdit_DeniesEverythingButY(string answer)
    {
        var rig = Build(answer);

        Assert.Equal(ApprovalAnswer.Denied, await rig.Channel.AskAsync(Edit(), Token));
        Assert.Contains("keypaste: denied. Nothing was written.", rig.Stderr.ToString(), StringComparison.Ordinal);
    }

    private static ItemChangePrompt ItemChange(ItemChangeKind kind) =>
        ItemChangePrompt.For("Claude Code", "claude-code", new EntryName("work", "scratch-token"), new ItemChange(kind, null), "the token was revoked") with
        {
            Created = kind == ItemChangeKind.Delete ? new DateOnly(2026, 11, 15) : null,
        };

    /// <summary>An agent's change to an item names the item and the change in keypaste's words; y alone allows it, and a delete says it is for good (T-57).</summary>
    [Theory]
    [InlineData("y", ApprovalAnswer.ApprovedOnce)]
    [InlineData("", ApprovalAnswer.Denied)]
    [InlineData("a", ApprovalAnswer.Denied)]
    [InlineData("o", ApprovalAnswer.Denied)]
    public async Task An_item_change_shows_the_change_and_is_allowed_by_y_alone(string answer, ApprovalAnswer expected)
    {
        var trash = Build(answer);
        var delete = Build(answer);

        Assert.Equal(expected, await trash.Channel.AskAsync(ItemChange(ItemChangeKind.MoveToTrash), Token));
        Assert.Equal(expected, await delete.Channel.AskAsync(ItemChange(ItemChangeKind.Delete), Token));

        Assert.Contains("  change   Move work/scratch-token to Trash", trash.Stderr.ToString(), StringComparison.Ordinal);
        Assert.Contains("  change   Delete work/scratch-token for good. An agent created it on 2026-11-15", delete.Stderr.ToString(), StringComparison.Ordinal);
        Assert.Contains("[y] delete for good", Assert.Single(delete.Prompt.PromptsSeen), StringComparison.Ordinal);
        Assert.DoesNotContain("[a]", Assert.Single(trash.Prompt.PromptsSeen), StringComparison.Ordinal);
        Assert.Contains("    the token was revoked", trash.Stderr.ToString(), StringComparison.Ordinal);
    }

    private static SetPrompt LinkedSet() =>
        SetPrompt.For(
            "claude-code",
            "billing-bot",
            [(new EntryName("work", "db"), "host"), (new EntryName("work", "db"), "password"), (new EntryName("work/ssh", "deploy"), "password")],
            "migrate the billing database");

    [Fact]
    public async Task TheSetDialog_IsExactlyTheBlock_AndYAllowsItOnce()
    {
        var rig = Build("y");

        Assert.Equal(ApprovalAnswer.ApprovedOnce, await rig.Channel.AskAsync(LinkedSet(), Token));

        string[] expected =
        [
            string.Empty,
            TerminalApprovalChannel.Rule,
            "keypaste: an agent is asking for 3 fields together, allowed once or denied as a whole.",
            string.Empty,
            "  agent    claude-code (billing-bot)",
            "  fields   [1] work/db · host",
            "           [2] work/db · password",
            "           [3] work/ssh/deploy · password",
            string.Empty,
            "  the agent says it needs this because:",
            "    migrate the billing database",
            string.Empty,
            "  That sentence was written by the agent, not by keypaste. Treat it as a claim.",
            "  Allowing sends every value above to the agent at once, and it can read them and pass them on.",
            string.Empty,
            "  [d] deny: the agent gets none of them.",
            "  [y] allow once: the agent gets all of them, this one time.",
            string.Empty,
            "keypaste: allowed once.",
            TerminalApprovalChannel.Rule,
            string.Empty,
        ];

        Assert.Equal(string.Join(Environment.NewLine, expected), rig.Stderr.ToString());
        Assert.Equal("[d] deny  [y] allow once  45s › ", Assert.Single(rig.Prompt.PromptsSeen));
    }

    /// <summary>A set offers no always: <c>o</c>, <c>a</c> and <c>b</c> answer nothing here, and only <c>y</c> allows.</summary>
    [Theory]
    [InlineData("")]
    [InlineData("d")]
    [InlineData("n")]
    [InlineData("o")]
    [InlineData("a")]
    [InlineData("b")]
    public async Task ASet_IsDeniedByAnythingButY(string answer)
    {
        var rig = Build(answer);

        Assert.Equal(ApprovalAnswer.Denied, await rig.Channel.AskAsync(LinkedSet(), Token));
        Assert.Contains("keypaste: denied. Nothing was released.", rig.Stderr.ToString(), StringComparison.Ordinal);
    }

    /// <summary>
    /// A real <see cref="Prompting.ConsoleSecretPrompt"/> on a scripted terminal whose keys block until typed, as
    /// <c>Console.ReadKey</c> does, and that counts the reads waiting on it.
    /// </summary>
    private sealed class ScriptedTerminal : IDisposable
    {
        private readonly ConcurrentQueue<char> _typed = new();
        private readonly SemaphoreSlim _keys = new(0);
        private readonly StringWriter _shown = new();
        private readonly TextWriter _screen;
        private int _readers;

        internal ScriptedTerminal()
        {
            // A synchronized writer locks itself, so reading the screen under that lock never sees half a draw.
            _screen = TextWriter.Synchronized(_shown);
            Prompt = new Prompting.ConsoleSecretPrompt(_screen, ReadKey, () => !_typed.IsEmpty, () => false, null, new ArmedClock());
        }

        internal Prompting.ConsoleSecretPrompt Prompt { get; }

        /// <summary>Reads blocked on the terminal right now.</summary>
        internal int Readers => Volatile.Read(ref _readers);

        internal void Type(string keys)
        {
            foreach (var key in keys)
            {
                _typed.Enqueue(key);
                _keys.Release();
            }
        }

        /// <summary>Types <paramref name="keys"/> once <paramref name="text"/> has been drawn, as a person reading the screen would.</summary>
        internal async Task TypeOnceShownAsync(string text, string keys)
        {
            while (!Shown().Contains(text, StringComparison.Ordinal))
            {
                await Task.Delay(10, Token);
            }

            lock (_screen)
            {
                _shown.GetStringBuilder().Clear();
            }

            Type(keys);
        }

        private string Shown()
        {
            lock (_screen)
            {
                return _shown.ToString();
            }
        }

        public void Dispose()
        {
            _keys.Dispose();
            _screen.Dispose();
        }

        private ConsoleKeyInfo ReadKey()
        {
            Interlocked.Increment(ref _readers);
            try
            {
                _keys.Wait(Token);
            }
            finally
            {
                Interlocked.Decrement(ref _readers);
            }

            _typed.TryDequeue(out var key);
            return new ConsoleKeyInfo(key, ConsoleKey.None, false, false, false);
        }
    }

    /// <summary>A clock on which every key comes after the arming delay, so only what is typed and when decides the answer.</summary>
    private sealed class ArmedClock : TimeProvider
    {
        private long _stamp;

        public override long TimestampFrequency => TimeSpan.TicksPerSecond;

        public override long GetTimestamp() => Interlocked.Add(ref _stamp, Prompting.ConsoleSecretPrompt.ArmingDelay.Ticks);
    }

    private static ShellLoadPrompt Shell(string? app = "Terminal") =>
        ShellLoadPrompt.For(new EnvPreview("billing", ["DATABASE_URL", "TOKEN"]), "/home/me/billing", "zsh (pid 4242)", app);

    /// <summary><c>keypaste approve</c> answers a shell's load too: <c>t</c> alone allows it in that terminal, and the card names the stage, names, folder, shell and app.</summary>
    [Theory]
    [InlineData("t", ApprovalAnswer.ApprovedOnce)]
    [InlineData("T", ApprovalAnswer.ApprovedOnce)]
    [InlineData("o", ApprovalAnswer.Denied)]
    [InlineData("y", ApprovalAnswer.Denied)]
    [InlineData("", ApprovalAnswer.Denied)]
    public async Task A_shells_load_is_allowed_in_that_terminal_by_t_alone(string answer, ApprovalAnswer expected)
    {
        var rig = Build(answer);

        Assert.Equal(expected, await rig.Channel.AskAsync(Shell(), Token));

        var said = rig.Stderr.ToString();
        Assert.Contains("  stage        dev", said, StringComparison.Ordinal);
        Assert.Contains("  variables    DATABASE_URL TOKEN", said, StringComparison.Ordinal);
        Assert.Contains("  folder       /home/me/billing", said, StringComparison.Ordinal);
        Assert.Contains("  shell        zsh (pid 4242)", said, StringComparison.Ordinal);
        Assert.Contains("  in           Terminal", said, StringComparison.Ordinal);
        Assert.Contains(expected == ApprovalAnswer.ApprovedOnce ? "allowed in that terminal" : "denied. Nothing was loaded.", said, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_shell_in_an_editors_terminal_is_warned_about()
    {
        var rig = Build("d");

        Assert.Equal(ApprovalAnswer.Denied, await rig.Channel.AskAsync(Shell("Cursor"), Token));
        Assert.Contains("Cursor can run agents in its terminal", rig.Stderr.ToString(), StringComparison.Ordinal);
    }
}
