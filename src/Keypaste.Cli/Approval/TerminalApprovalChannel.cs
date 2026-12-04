using System.Globalization;
using Keypaste.Cli.Prompting;
using Keypaste.Cli.Styling;
using Keypaste.Core;
using Keypaste.Core.Approval;

namespace Keypaste.Cli.Approval;

/// <summary>
/// Asks the human in the terminal they started <c>keypaste approve</c> in.
/// </summary>
/// <remarks>
/// <para>
/// This is why the approver is a separate process at all. An MCP server's stdin and stdout
/// <em>are</em> the JSON-RPC stream and Claude Desktop starts it with no terminal, so a prompt
/// cannot live there — and reaching for the controlling terminal instead would mean
/// <c>/dev/tty</c>, two incompatible <c>termios</c> layouts, and a <c>stty -echo</c> that leaves
/// somebody's shell typing invisibly if the process dies mid-prompt. Putting the prompt in a
/// process whose stdin already <em>is</em> a terminal does not solve that problem; it deletes it.
/// </para>
/// <para>
/// Everything goes to stderr, like every other prompt in keypaste, so stdout stays
/// data-only, and all of it through the agent's one <see cref="AgentConsole"/>, so no other line
/// can splice into the dialog or its choice line.
/// </para>
/// <para>
/// <b>Rendering rules, which are THREATS.md T-2's mitigation and not decoration.</b> The reason is
/// already sanitized and capped by <see cref="ApprovalPrompt"/> — no control characters, no
/// newlines, no bidirectional overrides — so it cannot draw a second dialog inside this one or move
/// the question off the screen. It is printed last, under a line saying who wrote it, and it is
/// never interpolated into anything that gets parsed. The default is no: <c>o</c> allows once, and
/// every other answer, Enter and silence included, is a denial. Where the prompt offers it,
/// <c>a</c> allows and keeps allowing, until the vault locks or from then on as the agent rules say, saying what keypaste keeps. Blocking is
/// set on the agent's page in the app, never at a prompt.
/// </para>
/// </remarks>
internal sealed class TerminalApprovalChannel : IApprovalChannel
{
    internal const string Rule = "────────────────────────────────────────────────────────────";

    private const string _choices = "o";
    private const string _confirmChoices = "y";

    private readonly ISecretPrompt _prompt;
    private readonly AgentConsole _console;
    private readonly TimeSpan _window;
    private readonly TimeProvider _clock;

    /// <param name="prompt">Where the answer is read.</param>
    /// <param name="console">Where the dialog is written.</param>
    /// <param name="window">The gate's window, which the countdown shows.</param>
    /// <param name="clock">The clock the countdown runs on.</param>
    internal TerminalApprovalChannel(ISecretPrompt prompt, AgentConsole console, TimeSpan window, TimeProvider clock)
    {
        ArgumentNullException.ThrowIfNull(prompt);
        ArgumentNullException.ThrowIfNull(console);
        ArgumentNullException.ThrowIfNull(clock);

        _prompt = prompt;
        _console = console;
        _window = window;
        _clock = clock;
    }

    public ValueTask<ApprovalAnswer> AskAsync(ApprovalPrompt request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        var started = _clock.GetTimestamp();
        _console.WriteLine(Render(request, RuleLine));
        return AnswerAsync(started, Always.Of(request, $"this item's {request.Field}"), cancellationToken);
    }

    /// <summary>Lists the items a request names by number, reads the number of the one the person picks, then asks about that one as any request is asked.</summary>
    public async ValueTask<ItemPick> AskToPickAsync(ApprovalPrompt request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        var started = _clock.GetTimestamp();
        var numbers = string.Concat(Enumerable.Range(1, request.Candidates.Count).Select(number => number.ToString(CultureInfo.InvariantCulture)));
        _console.WriteLine(RenderPicker(request, RuleLine));

        char choice;

        try
        {
            choice = await ChooseAsync(numbers, () => Picking(request.Candidates.Count, Remaining(started)), cancellationToken).ConfigureAwait(false);
        }
        catch (Exception unanswered) when (IsUnanswerable(unanswered))
        {
            return new ItemPick(Unanswered(unanswered, "Nothing was released."), null);
        }

        if (numbers.IndexOf(choice, StringComparison.Ordinal) is var picked && picked < 0)
        {
            _console.WriteLine(string.Join(Environment.NewLine, _console.Paint(Tone.Danger, "keypaste: denied. Nothing was released."), RuleLine));
            return new ItemPick(ApprovalAnswer.Denied, null);
        }

        _console.WriteLine(string.Join(Environment.NewLine, string.Empty, $"  picked   [{picked + 1}] {Described(request.Candidates[picked])}"));

        var always = Always.Of(request, $"the {request.Field} of {Described(request.Candidates[picked])} when it asks for {request.Entry},");

        return new ItemPick(await AnswerAsync(started, always, cancellationToken).ConfigureAwait(false), picked);
    }

    /// <summary>
    /// Shows an agent's request to save a value, reads the value masked or generates one, then asks for <c>y</c> to save it.
    /// The value is never printed.
    /// </summary>
    public async ValueTask<SaveAnswer> AskToSaveAsync(SavePrompt request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        var started = _clock.GetTimestamp();
        _console.WriteLine(RenderSave(request, RuleLine));

        try
        {
            var how = await ChooseAsync("tg", () => SaveChoice(Remaining(started)), cancellationToken).ConfigureAwait(false);
            string? value = null;

            if (how == 't')
            {
                cancellationToken.ThrowIfCancellationRequested();
                var reading = Task.Run(() => _prompt.ReadSecretUntilWithdrawn("  value: ", cancellationToken), CancellationToken.None);
                SecretBuffer? read;

                try
                {
                    read = await reading.WaitAsync(cancellationToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    // A read that finishes as the request is withdrawn, or a redirected one left behind, still fills a buffer nothing else would zero.
                    _ = reading.ContinueWith(static finished => finished.Result?.Dispose(), CancellationToken.None, TaskContinuationOptions.OnlyOnRanToCompletion | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);

                    // A terminal read stops within a poll interval; until it has, it would take the next prompt's keys.
                    if (_prompt.IsInteractive)
                    {
                        await Task.WhenAny(reading).ConfigureAwait(false);
                    }

                    throw;
                }

                using var typed = read ?? throw new EndOfStreamException();
                value = typed is { Length: > 0 } ? new string(typed.Value) : null;
            }
            else if (how == 'g')
            {
                using var generated = new SecretBuffer();
                PasswordGenerator.Append(SecretRecipe.Default, generated);
                value = new string(generated.Value);
                _console.WriteLine($"  generated a {SecretRecipe.Default.Describe("password")}; it is not shown");
            }

            if (value is null)
            {
                return new SaveAnswer(SaidSave(saved: false), null);
            }

            if (request.Replaces)
            {
                _console.WriteLine($"  This replaces {request.Field} at {request.Where}. The old value stays in the item's history.");
            }

            var confirmed = await ChooseAsync(_confirmChoices, () => Confirmation(Remaining(started), "save"), cancellationToken).ConfigureAwait(false) == 'y';

            return confirmed ? new SaveAnswer(SaidSave(saved: true), value) : new SaveAnswer(SaidSave(saved: false), null);
        }
        catch (Exception unanswered) when (IsUnanswerable(unanswered))
        {
            return new SaveAnswer(Unanswered(unanswered, "Nothing was saved."), null);
        }
    }

    private ApprovalAnswer SaidSave(bool saved)
    {
        _console.WriteLine(string.Join(
            Environment.NewLine,
            saved ? _console.Paint(Tone.Ok, "keypaste: saving it. The agent is not given it.") : _console.Paint(Tone.Danger, "keypaste: not saved."),
            RuleLine));

        return saved ? ApprovalAnswer.ApprovedOnce : ApprovalAnswer.Denied;
    }

    /// <summary>The save prompt's choice line: cancel first, then typing or generating the value.</summary>
    private string SaveChoice(int secondsLeft) =>
        _console.Paint(Tone.Accent, "[d] cancel  [t] type it  [g] generate  ")
        + _console.Paint(Tone.Accent, string.Create(CultureInfo.InvariantCulture, $"{secondsLeft,2}s {_console.Glyph(Mark.Prompt)}"))
        + " ";

    private static string RenderSave(SavePrompt request, string rule)
    {
        List<string> lines =
        [
            string.Empty,
            rule,
            "keypaste: an agent asks you to save a value. You enter it; the agent is not given it.",
            string.Empty,
            $"  agent    {Named(request.Client, request.Label)}",
            $"  {(request.ForProject ? "project" : "item   ")}  {request.Where}",
            $"  {(request.ForProject ? "key    " : "field  ")}  {request.Field}",
            $"  saving   {(request.Replaces ? "replaces the value it holds" : request.Creates ? "creates it" : "adds it")}",
            string.Empty,
            "  the agent says it needs this because:",
            $"    {request.Reason}",
        ];

        if (request.ReasonWasTruncated)
        {
            lines.Add("    (cut short — the full text is hashed in the audit log)");
        }

        if (request.WasAltered)
        {
            lines.Add(string.Empty);
            lines.Add("  The place or the reason above is not what the agent sent: it was scrubbed.");
        }

        lines.Add(string.Empty);
        lines.Add("  That sentence was written by the agent, not by keypaste. Treat it as a claim.");
        lines.Add(string.Empty);

        return string.Join(Environment.NewLine, lines);
    }

    /// <summary>Shows an agent's change to an item, in keypaste's words, and reads <c>y</c> to allow it once; anything else denies it.</summary>
    public async ValueTask<ApprovalAnswer> AskAsync(ItemChangePrompt request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        var started = _clock.GetTimestamp();
        _console.WriteLine(Render(request, RuleLine));

        char choice;

        try
        {
            choice = await ChooseAsync(_confirmChoices, () => Confirmation(Remaining(started), request.DeletesForGood ? "delete for good" : "allow"), cancellationToken).ConfigureAwait(false);
        }
        catch (Exception unanswered) when (IsUnanswerable(unanswered))
        {
            return Unanswered(unanswered, "Nothing was changed.");
        }

        var answer = choice == 'y' ? ApprovalAnswer.ApprovedOnce : ApprovalAnswer.Denied;

        _console.WriteLine(string.Join(
            Environment.NewLine,
            answer == ApprovalAnswer.ApprovedOnce
                ? _console.Paint(Tone.Ok, "keypaste: allowed. Saving the change in the vault.")
                : _console.Paint(Tone.Danger, "keypaste: denied. Nothing was changed."),
            RuleLine));

        return answer;
    }

    /// <summary>An agent's change to an item: who asks, the item, the change in keypaste's words and the agent's reason as its claim.</summary>
    internal static string Render(ItemChangePrompt request, string rule)
    {
        List<string> lines =
        [
            string.Empty,
            rule,
            "keypaste: an agent asks you to change an item. Nothing changes unless you allow it.",
            string.Empty,
            $"  agent    {Named(request.Client, request.Label)}",
            $"  item     {request.ItemTitle}",
            .. Group(request.Item, request.ItemTitle),
            $"  change   {request.Says}",
        ];

        if (request.DeletesForGood)
        {
            lines.Add("           Trash will not hold it, and nothing can bring it back.");
        }

        lines.Add(string.Empty);
        lines.Add("  the agent says it needs this because:");
        lines.Add($"    {request.Reason}");

        if (request.ReasonWasTruncated)
        {
            lines.Add("    (cut short — the full text is hashed in the audit log)");
        }

        if (request.WasAltered)
        {
            lines.Add(string.Empty);
            lines.Add("  The item or the reason above is not what the agent sent: it was scrubbed.");
        }

        lines.Add(string.Empty);
        lines.Add("  That sentence was written by the agent, not by keypaste. Treat it as a claim.");
        lines.Add(string.Empty);

        return string.Join(Environment.NewLine, lines);
    }

    public async ValueTask<ApprovalAnswer> AskAsync(TerminalEditPrompt request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        var started = _clock.GetTimestamp();
        _console.WriteLine(Render(request, RuleLine));

        char choice;

        try
        {
            choice = await ChooseAsync(_confirmChoices, () => Confirmation(Remaining(started)), cancellationToken).ConfigureAwait(false);
        }
        catch (Exception unanswered) when (IsUnanswerable(unanswered))
        {
            return Unanswered(unanswered, "Nothing was written.");
        }

        var answer = choice == 'y' ? ApprovalAnswer.ApprovedOnce : ApprovalAnswer.Denied;

        _console.WriteLine(string.Join(
            Environment.NewLine,
            answer == ApprovalAnswer.ApprovedOnce
                ? _console.Paint(Tone.Ok, "keypaste: allowed. Saving it in the vault.")
                : _console.Paint(Tone.Danger, "keypaste: denied. Nothing was written."),
            RuleLine));

        return answer;
    }

    public async ValueTask<PairingAnswer> AskAsync(PairingPrompt request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        var started = _clock.GetTimestamp();
        _console.WriteLine(Render(request, RuleLine));

        char choice;

        try
        {
            choice = await ChooseAsync(_confirmChoices, () => Confirmation(Remaining(started), "pair"), cancellationToken).ConfigureAwait(false);
        }
        catch (Exception unanswered) when (IsUnanswerable(unanswered))
        {
            return new PairingAnswer(Unanswered(unanswered, "Nothing was paired."), null);
        }

        var allowed = choice == 'y';

        _console.WriteLine(string.Join(
            Environment.NewLine,
            allowed
                ? _console.Paint(Tone.Ok, $"keypaste: paired as {request.SuggestedName}.")
                : _console.Paint(Tone.Danger, "keypaste: denied. Nothing was paired."),
            RuleLine));

        return allowed ? new PairingAnswer(ApprovalAnswer.ApprovedOnce, request.SuggestedName) : new PairingAnswer(ApprovalAnswer.Denied, null);
    }

    /// <summary>Shows an agent's linked set, every item and field, and reads <c>y</c> to allow it once; anything else denies the whole set.</summary>
    public async ValueTask<ApprovalAnswer> AskAsync(SetPrompt request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        var started = _clock.GetTimestamp();
        _console.WriteLine(Render(request, RuleLine));

        try
        {
            var choice = await ChooseAsync(_confirmChoices, () => Confirmation(Remaining(started), "allow once"), cancellationToken).ConfigureAwait(false);
            return Said(choice == 'y' ? ApprovalAnswer.ApprovedOnce : ApprovalAnswer.Denied);
        }
        catch (Exception unanswered) when (IsUnanswerable(unanswered))
        {
            return Unanswered(unanswered, "Nothing was released.");
        }
    }

    public ValueTask<ApprovalAnswer> AskAsync(EnvReleasePrompt request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        var started = _clock.GetTimestamp();
        _console.WriteLine(Render(request, RuleLine));
        return AnswerAsync(started, always: null, cancellationToken);
    }

    /// <summary>Shows a shell's request to load a stage and reads <c>t</c> to allow it in that terminal; anything else, Enter included, denies it.</summary>
    public async ValueTask<ApprovalAnswer> AskAsync(ShellLoadPrompt request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        var started = _clock.GetTimestamp();
        _console.WriteLine(Render(request, RuleLine));

        char choice;

        try
        {
            choice = await ChooseAsync("t", () => InTerminal(Remaining(started)), cancellationToken).ConfigureAwait(false);
        }
        catch (Exception unanswered) when (IsUnanswerable(unanswered))
        {
            return Unanswered(unanswered, "Nothing was loaded.");
        }

        var answer = choice == 't' ? ApprovalAnswer.ApprovedOnce : ApprovalAnswer.Denied;

        _console.WriteLine(string.Join(
            Environment.NewLine,
            answer == ApprovalAnswer.ApprovedOnce
                ? _console.Paint(Tone.Ok, "keypaste: allowed in that terminal until keypaste locks.")
                : _console.Paint(Tone.Danger, "keypaste: denied. Nothing was loaded."),
            RuleLine));

        return answer;
    }

    /// <summary>A shell's load: the project, stage, names, folder, and the shell and app keypaste read from the system.</summary>
    internal static string Render(ShellLoadPrompt request, string rule)
    {
        List<string> lines =
        [
            string.Empty,
            rule,
            "keypaste: a terminal is asking to load an environment's variables.",
            string.Empty,
            $"  environment  {request.Project}",
            $"  stage        {request.Stage}",
            $"  variables    {(request.Keys.Count == 0 ? "(none)" : string.Join(' ', request.Keys))}",
        ];

        lines.AddRange(request.FileLines.Select(line => $"  injects      {line}"));

        if (request.Entries.Where(entry => entry.Length > 0).Distinct(StringComparer.Ordinal).ToList() is { Count: > 0 } sources)
        {
            lines.Add($"  from         {string.Join(", ", sources)}");
        }

        lines.Add($"  folder       {request.Directory}");
        lines.Add($"  shell        {request.Shell}");
        lines.Add($"  in           {request.App ?? "an app keypaste could not name"}");

        if (request.DirectoryWasAltered)
        {
            lines.Add(string.Empty);
            lines.Add("  Characters that cannot be shown were scrubbed from the folder above.");
        }

        lines.Add(string.Empty);
        lines.Add(request.DenyByDefault
            ? $"  No value is shown here. {request.App} can run agents in its terminal; allow only a terminal you opened yourself."
            : "  No value is shown here. Allow only a terminal you opened yourself.");
        lines.Add(string.Empty);
        lines.Add("  [d] deny: the terminal gets nothing.");
        lines.Add("  [t] this terminal: it gets every value now, and again each time it enters the folder, until keypaste locks.");

        return string.Join(Environment.NewLine, lines);
    }

    /// <summary>The choice line for a shell's load: deny first, and the one key that allows it in that terminal.</summary>
    private string InTerminal(int secondsLeft) =>
        _console.Paint(Tone.Accent, "[d] deny  ")
        + _console.Paint(Tone.Ok, "[t] this terminal")
        + "  "
        + _console.Paint(Tone.Accent, string.Create(CultureInfo.InvariantCulture, $"{secondsLeft,2}s {_console.Glyph(Mark.Prompt)}"))
        + " ";

    public ValueTask<ApprovalAnswer> AskAsync(RunPrompt request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        var started = _clock.GetTimestamp();
        _console.WriteLine(Render(request, RuleLine));
        return AnswerAsync(started, always: null, cancellationToken);
    }

    private async ValueTask<ApprovalAnswer> AnswerAsync(long started, Always? always, CancellationToken cancellationToken)
    {
        var choices = _choices + (always is null ? string.Empty : "a");
        char choice;

        if (always is { SaysLastsChanged: true })
        {
            _console.WriteLine("  [a] now lasts until the vault locks; answers kept before stay. Settings \u203a Agents in the keypaste app sets how long it lasts.");
        }

        try
        {
            choice = await ChooseAsync(choices, () => Choice(always, Remaining(started)), cancellationToken).ConfigureAwait(false);

            if (always is not null && choice == 'a')
            {
                var agent = AgentArgument(always.Agent);
                _console.WriteLine(always.UntilLocked
                    ? string.Join(
                        Environment.NewLine,
                        string.Empty,
                        $"  Until the vault locks keypaste gives {always.Agent} {always.What} without asking you. Nothing of it is written to disk.",
                        "  To be asked again sooner, lock the vault, or forget it on the agent's page in the keypaste app.")
                    : string.Join(
                        Environment.NewLine,
                        string.Empty,
                        $"  From now on keypaste gives {always.Agent} {always.What} without asking you.",
                        $"  To be asked again, forget it with `keypaste clients {agent} --forget <key>`, the key that `keypaste clients {agent}` lists,",
                        "  or remove it on the agent's page in the keypaste app."));

                return Said(ApprovalAnswer.AlwaysAllowed, always.UntilLocked);
            }
        }
        catch (Exception unanswered) when (IsUnanswerable(unanswered))
        {
            return Unanswered(unanswered, "Nothing was released.");
        }

        return Said(choice == 'o' ? ApprovalAnswer.ApprovedOnce : ApprovalAnswer.Denied);
    }

    private ApprovalAnswer Said(ApprovalAnswer answer, bool untilLocked = false)
    {
        _console.WriteLine(string.Join(
            Environment.NewLine,
            answer switch
            {
                ApprovalAnswer.ApprovedOnce => _console.Paint(Tone.Ok, "keypaste: allowed once."),
                ApprovalAnswer.AlwaysAllowed when untilLocked => _console.Paint(Tone.Ok, "keypaste: allowed, and until the vault locks."),
                ApprovalAnswer.AlwaysAllowed => _console.Paint(Tone.Ok, "keypaste: allowed, and always from now on."),
                _ => _console.Paint(Tone.Danger, "keypaste: denied. Nothing was released."),
            },
            RuleLine));

        return answer;
    }

    /// <summary>What a prompt's Always allow keeps, for the agent its bridge names, or null when it offers none.</summary>
    /// <param name="Agent">The agent's name.</param>
    /// <param name="What">What the agent always gets, as the line after <c>a</c> names it.</param>
    /// <param name="UntilLocked">Whether it lasts until the vault locks rather than until removed.</param>
    /// <param name="SaysLastsChanged">Whether the choice line's note says <c>a</c> now lasts until the vault locks.</param>
    private sealed record Always(string Agent, string What, bool UntilLocked, bool SaysLastsChanged)
    {
        internal static Always? Of(ApprovalPrompt prompt, string what) =>
            prompt.OffersAlways && prompt.Label is { } agent
                ? new Always(agent, what, prompt.AlwaysLasts == Core.Agents.AlwaysAllowLasts.UntilLocked, prompt.SaysLastsChanged)
                : null;
    }

    /// <summary>
    /// The agent as the hint's command names it: bare when it holds only ASCII letters, digits, <c>_</c>, <c>.</c> and
    /// <c>-</c>, in double quotes when every common shell reads it the same way inside them, and otherwise, or when it
    /// starts with <c>-</c> and would be read as an option, <c>&lt;agent&gt;</c> for the person to fill in.
    /// </summary>
    private static string AgentArgument(string agent)
    {
        if (agent.StartsWith('-'))
        {
            return "<agent>";
        }

        if (agent.All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '.' or '-'))
        {
            return agent;
        }

        // Inside double quotes the POSIX shells act on $, ` and \, bash and zsh on !, PowerShell on $, ` and its typographic quotes, Command Prompt on %.
        return agent.Any(c => c is '"' or '$' or '!' or '%' or '`' or '\\' or '\u201C' or '\u201D' or '\u201E' || char.IsControl(c)) ? "<agent>" : $"\"{agent}\"";
    }

    /// <summary>Reads one choice under a countdown, the choice line drawn and cleared around it.</summary>
    /// <exception cref="OperationCanceledException">The question was withdrawn.</exception>
    /// <exception cref="EndOfStreamException">Standard input closed, so nobody can answer here.</exception>
    private async ValueTask<char> ChooseAsync(string choices, Func<string> choiceLine, CancellationToken cancellationToken)
    {
        // Checked here rather than left to WaitAsync, which short-circuits on an already
        // completed task and never looks at the token: a read that finished before the await got
        // here would be answered as though nobody had withdrawn the request.
        cancellationToken.ThrowIfCancellationRequested();

        _console.BeginChoice(choiceLine);

        // A terminal read polls the token and stops within a poll interval; a redirected read
        // blocks on its pipe, so the wait is what gets cancelled and that reader is abandoned.
        var reading = Task.Run(() => _prompt.ReadChoice(choiceLine, choices, cancellationToken), cancellationToken);

        try
        {
            return await reading.WaitAsync(cancellationToken).ConfigureAwait(false) ?? throw new EndOfStreamException();
        }
        catch (OperationCanceledException) when (_prompt.IsInteractive)
        {
            // Its last redraw must land before the line that says the question is gone.
            await Task.WhenAny(reading, Task.Delay(TimeSpan.FromSeconds(1), CancellationToken.None)).ConfigureAwait(false);
            throw;
        }
        finally
        {
            _console.EndChoice();
        }
    }

    private static bool IsUnanswerable(Exception exception) => exception is OperationCanceledException or EndOfStreamException;

    /// <summary>Says why a question went unanswered: once standard input has closed there is nowhere to ask, and a withdrawn one is a denial the gate records as withdrawn or timed out.</summary>
    private ApprovalAnswer Unanswered(Exception unanswered, string nothing)
    {
        var closed = unanswered is EndOfStreamException;

        _console.WriteLine(string.Join(
            Environment.NewLine,
            string.Empty,
            _console.Paint(Tone.Danger, closed
                ? $"keypaste: standard input closed, so nobody can answer here. {nothing}"
                : $"keypaste: the request was withdrawn before you answered. {nothing}"),
            RuleLine));
        return closed ? ApprovalAnswer.NoChannel : ApprovalAnswer.Denied;
    }

    /// <summary>The choice line: what each key does, and how long is left to press one, at one width while it counts down.</summary>
    /// <remarks>Its colours, when stderr shows any, are the same escapes on every redraw, so the width stays one.</remarks>
    private string Choice(Always? always, int secondsLeft) =>
        _console.Paint(Tone.Accent, always switch
        {
            null => "[d] deny  [o] once  ",
            { UntilLocked: true } => "[d] deny  [o] once  [a] until locked  ",
            _ => "[d] deny  [o] once  [a] always  ",
        })
        + _console.Paint(Tone.Accent, string.Create(CultureInfo.InvariantCulture, $"{secondsLeft,2}s {_console.Glyph(Mark.Prompt)}"))
        + " ";

    /// <summary>The picker's choice line: deny first, then the numbers that pick an item.</summary>
    private string Picking(int count, int secondsLeft) =>
        _console.Paint(Tone.Accent, "[d] deny  ")
        + _console.Paint(Tone.Accent, count == 1 ? "[1] pick  " : string.Create(CultureInfo.InvariantCulture, $"[1-{count}] pick  "))
        + _console.Paint(Tone.Accent, string.Create(CultureInfo.InvariantCulture, $"{secondsLeft,2}s {_console.Glyph(Mark.Prompt)}"))
        + " ";

    /// <summary>The confirmation's choice line: deny first, and the one key that confirms.</summary>
    private string Confirmation(int secondsLeft, string confirms = "allow") =>
        _console.Paint(Tone.Accent, "[d] deny  ")
        + _console.Paint(Tone.Ok, $"[y] {confirms}")
        + "  "
        + _console.Paint(Tone.Accent, string.Create(CultureInfo.InvariantCulture, $"{secondsLeft,2}s {_console.Glyph(Mark.Prompt)}"))
        + " ";

    private string RuleLine => _console.Paint(Tone.Accent, Rule);

    private int Remaining(long started)
    {
        var left = _window - _clock.GetElapsedTime(started);
        return left <= TimeSpan.Zero ? 0 : (int)Math.Ceiling(left.TotalSeconds);
    }

    private static string Render(EnvReleasePrompt request, string rule)
    {
        List<string> lines =
        [
            string.Empty,
            rule,
            "keypaste: `keypaste run --session` is asking for an environment's variables.",
            string.Empty,
            $"  environment  {request.Project}",
            $"  stage        {request.Profile}",
        ];

        if (request.Requester is { } requester)
        {
            lines.Add($"  asked by     {requester}");
        }

        lines.Add($"  variables    {(request.Keys.Count == 0 ? "(none)" : string.Join(' ', request.Keys))}");
        lines.AddRange(request.FileLines.Select(line => $"  injects      {line}"));

        if (request.Entries.Where(entry => entry.Length > 0).Distinct(StringComparer.Ordinal).ToList() is { Count: > 0 } sources)
        {
            lines.Add($"  from         {string.Join(", ", sources)}");
        }

        lines.Add($"  command      {request.Command}");
        lines.Add($"  in           {request.Directory}");

        if (request.CommandWasAltered || request.DirectoryWasAltered)
        {
            lines.Add(string.Empty);
            lines.Add("  Characters that cannot be shown were scrubbed from the command or directory above.");
        }

        lines.Add(string.Empty);
        lines.Add("  No value is shown here. `keypaste run --session` names the command and keypaste cannot check it,");
        lines.Add("  so allow only a run you started.");
        lines.Add(string.Empty);
        lines.Add("  [d] deny: the run gets nothing.");
        lines.Add("  [o] once: the run starts this command one time with every value in its environment.");

        if (request.Requester is null)
        {
            lines.Add("  a run names no agent to keep an always under, so it is asked about every time.");
        }

        return string.Join(Environment.NewLine, lines);
    }

    private static string Render(ApprovalPrompt request, string rule)
    {
        List<string> lines =
        [
            string.Empty,
            rule,
            "keypaste: an agent is asking for a credential.",
            string.Empty,
            $"  agent    {Named(request.Client, request.Label)}",
            $"  item     {request.ItemTitle}",
            .. Group(request.Entry, request.ItemTitle),
            $"  field    {request.Field}",
            string.Empty,
            "  the agent says it needs this because:",
            $"    {request.Reason}",
        ];

        if (request.ReasonWasTruncated)
        {
            lines.Add("    (cut short — the full text is hashed in the audit log)");
        }

        if (request.EntryWasAltered || request.ReasonWasAltered)
        {
            lines.Add(string.Empty);
            lines.Add(request.EntryWasAltered && request.ReasonWasAltered
                ? "  The item and the reason above are not what the vault holds: both were scrubbed."
                : request.EntryWasAltered
                    ? "  The item above is not what the vault holds: the stored name was scrubbed."
                    : "  The reason above is not what the agent sent: it was scrubbed.");
        }

        lines.Add(string.Empty);
        lines.Add("  That sentence was written by the agent, not by keypaste. Treat it as a claim.");
        lines.Add(string.Empty);

        return string.Join(Environment.NewLine, lines);
    }

    /// <summary>A linked set: the agent, each item and field by number, and the agent's claim last; never a value.</summary>
    internal static string Render(SetPrompt request, string rule)
    {
        List<string> lines =
        [
            string.Empty,
            rule,
            string.Create(CultureInfo.InvariantCulture, $"keypaste: an agent is asking for {request.Fields.Count} fields together, allowed once or denied as a whole."),
            string.Empty,
            $"  agent    {Named(request.Client, request.Label)}",
        ];

        lines.AddRange(request.Fields.Select((field, index) =>
            string.Create(CultureInfo.InvariantCulture, $"  {(index == 0 ? "fields" : "      ")}   [{index + 1}] {field.Entry} · {field.Field}")));
        lines.Add(string.Empty);
        lines.Add("  the agent says it needs this because:");
        lines.Add($"    {request.Reason}");

        if (request.ReasonWasTruncated)
        {
            lines.Add("    (cut short — the full text is hashed in the audit log)");
        }

        if (request.EntryWasAltered || request.ReasonWasAltered)
        {
            lines.Add(string.Empty);
            lines.Add("  Characters that cannot be shown were scrubbed from the items or the reason above.");
        }

        lines.Add(string.Empty);
        lines.Add("  That sentence was written by the agent, not by keypaste. Treat it as a claim.");
        lines.Add("  Allowing sends every value above to the agent at once, and it can read them and pass them on.");
        lines.Add(string.Empty);
        lines.Add("  [d] deny: the agent gets none of them.");
        lines.Add("  [y] allow once: the agent gets all of them, this one time.");
        lines.Add(string.Empty);

        return string.Join(Environment.NewLine, lines);
    }

    /// <summary>The picker: the agent, the name it asked for and the field, each item answering to it by number, and the agent's claim last.</summary>
    private static string RenderPicker(ApprovalPrompt request, string rule)
    {
        List<string> lines =
        [
            string.Empty,
            rule,
            string.Create(CultureInfo.InvariantCulture, $"keypaste: an agent is asking for a credential, and {request.Candidates.Count} items answer to it."),
            string.Empty,
            $"  agent    {Named(request.Client, request.Label)}",
            $"  asked    {request.Entry}",
            $"  field    {request.Field}, its value not shown here",
            string.Empty,
            "  Pick the one item to send, by its number:",
        ];

        lines.AddRange(request.Candidates.Select((candidate, index) => string.Create(CultureInfo.InvariantCulture, $"  [{index + 1}] {Described(candidate)}")));
        lines.Add(string.Empty);
        lines.Add("  the agent says it needs this because:");
        lines.Add($"    {request.Reason}");

        if (request.ReasonWasTruncated)
        {
            lines.Add("    (cut short — the full text is hashed in the audit log)");
        }

        if (request.EntryWasAltered || request.ReasonWasAltered)
        {
            lines.Add(string.Empty);
            lines.Add("  Characters that cannot be shown were scrubbed from the names or the reason above.");
        }

        lines.Add(string.Empty);
        lines.Add("  That sentence was written by the agent, not by keypaste. Treat it as a claim.");

        return string.Join(Environment.NewLine, lines);
    }

    /// <summary>One candidate on a line: its title, then its group, username and URL where it has them.</summary>
    /// <remarks>The username and URL keep the app's line breaks, which here would start a line of the prompt's own.</remarks>
    private static string Described(ItemCandidate candidate) =>
        string.Join(
            "  ",
            new[]
            {
                candidate.Title,
                candidate.Group.Length > 0 ? candidate.Group : "top level",
                DisplayTextSanitizer.SanitizeLine(candidate.Username),
                DisplayTextSanitizer.SanitizeLine(candidate.Url),
            }.Where(part => part.Length > 0));

    /// <summary>The group an item is in, on a line of its own under its title, or nothing for an item at the top level.</summary>
    private static string[] Group(string entry, string title) =>
        entry.Length > title.Length + 1 ? [$"  group    {entry[..(entry.Length - title.Length - 1)]}"] : [];

    /// <summary>The agent as both prompts name it: the client it says it is, then the label its bridge was started with.</summary>
    private static string Named(string client, string? label) => label is { } shown ? $"{client} ({shown})" : client;

    /// <summary>A browser's request to pair: the code it shows, the build it named and the pairing's name, never a key.</summary>
    internal static string Render(PairingPrompt request, string rule) =>
        string.Join(
            Environment.NewLine,
            string.Empty,
            rule,
            $"keypaste: pair {request.Identity.Browser} with keypaste?",
            string.Empty,
            $"  code     {request.Code}",
            $"  browser  {request.IdentityText}",
            $"  name     {request.SuggestedName}",
            string.Empty,
            $"  Pair only if {request.Identity.Browser} shows the same code.",
            string.Empty,
            "  [d] deny: nothing is paired.",
            "  [y] pair: that browser can ask you for logins from the vaults open here.");

    /// <summary>A terminal's edit: the command, the item, where it says it came from and what changes, never a value.</summary>
    internal static string Render(TerminalEditPrompt request, string rule)
    {
        List<string> lines =
        [
            string.Empty,
            rule,
            "keypaste: a terminal asks to change this vault.",
            string.Empty,
            $"  command  {request.Command}",
            $"  item     {request.Item}",
            $"  asked    {request.OriginText}",
        ];

        lines.AddRange(request.Changes.Select((change, index) => (index == 0 ? "  changes  " : "           ") + change));
        lines.Add(string.Empty);
        lines.Add("  [d] deny: nothing changes.");
        lines.Add("  [y] allow: keypaste saves this in the vault.");

        return string.Join(Environment.NewLine, lines);
    }

    /// <summary>The run dialog: who, the exact program and command line, where, each variable and its source, and the agent's claim last.</summary>
    internal static string Render(RunPrompt request, string rule)
    {
        var client = Named(request.Client, request.Label);
        var nameWidth = request.Variables.Max(variable => variable.Name.Length);
        var entryWidth = request.Variables.Max(variable => Source(variable).Length);

        List<string> lines =
        [
            string.Empty,
            rule,
            "keypaste: an agent wants to run a command with your secrets.",
            string.Empty,
            $"  agent        {client}",
            $"  tool         {RunPrompt.ToolName}",
            $"  runs         {request.Program}",
            $"  command      {request.Command}",
            $"  in           {request.Directory}",
            $"  environment  {request.Project}",
            $"  stage        {request.Profile}",
        ];

        lines.AddRange(request.Variables.Select(variable =>
            $"  injects      {variable.Name.PadRight(nameWidth)}   {Source(variable).PadRight(entryWidth)}   inject only"
            + (variable.ChangesHowProgramsStart ? "  (changes how programs start)" : string.Empty)));

        lines.Add(string.Empty);
        lines.Add("  the agent says it needs this because:");
        lines.Add($"    {request.Reason}");

        if (request.ReasonWasTruncated)
        {
            lines.Add("    (cut short — the full text is hashed in the audit log)");
        }

        if (request.ReasonWasAltered)
        {
            lines.Add(string.Empty);
            lines.Add("  The reason above is not what the agent sent: it was scrubbed.");
        }

        lines.Add(string.Empty);
        lines.Add("  That sentence was written by the agent, not by keypaste. Treat it as a claim.");
        lines.Add("  keypaste puts these values into that command's environment and returns its output with each");
        lines.Add("  value's literal and escaped forms removed. The agent sees the names; the command itself can read");
        lines.Add("  the values and reveal them, so approve only a command you would run yourself.");
        lines.Add(string.Empty);

        return string.Join(Environment.NewLine, lines);
    }

    private static string Source(RunPromptVariable variable) =>
        string.Equals(variable.Field, "password", StringComparison.Ordinal) ? variable.Entry : $"{variable.Entry} · {variable.Field}";
}
