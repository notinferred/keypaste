using System.Globalization;
using Keypaste.Core.Approval;
using Keypaste.Core.Ownership;
using Keypaste.Desktop.Resources;

namespace Keypaste.Desktop.ViewModels.Agents;

/// <summary>
/// A request waiting for a person, as Agents lists it: who, what and for how long, never a value, and never the reason an agent gave, which only the prompt shows (T-2).
/// </summary>
/// <remarks>
/// Every string comes from the prompt the person was shown, which sanitized the agent's name, its
/// label and the item once, so the list says exactly what the prompt said. Read again, the same request
/// updates its row in place, so the row's buttons are not made again while it counts down.
/// </remarks>
internal sealed partial class ActivityRow : ObservableObject
{
    private ActivityRow(int number, ApprovalPrompt prompt, TimeSpan remaining, string lifetime)
        : this(number, prompt.Client, prompt.Label ?? "none configured", prompt.Entry, prompt.Field, lifetime + " " + Seconds(remaining))
    {
        Detail = $"{prompt.Entry} · {prompt.Field}";
        LeftText = Humanized(remaining);
    }

    private ActivityRow(int number, string client, string label, string entry, string field, string left)
    {
        Number = number;
        Client = client;
        Label = label;
        Entry = entry;
        Field = field;
        Left = left;
    }

    /// <summary>The row's place in its list, from 1, which is how the driver names one.</summary>
    [ObservableProperty]
    internal partial int Number { get; private set; }

    internal string Client { get; }

    internal string Label { get; }

    internal string Entry { get; }

    internal string Field { get; }

    /// <summary>How long is left, and of what.</summary>
    [ObservableProperty]
    internal partial string Left { get; private set; }

    /// <summary>What was asked for, as the Agents table's second line: the entry and field, or a change's words.</summary>
    internal string Detail { get; private init; } = string.Empty;

    /// <summary>A waiting request's time left as its prompt counts it down: <c>Denies in 0:45</c>.</summary>
    [ObservableProperty]
    internal partial string LeftText { get; private set; } = string.Empty;

    /// <summary>What the same request is known by when it is read again: what the row names.</summary>
    internal string Key => string.Join('\n', Client, Label, Entry, Field);

    /// <summary>The client and its label on one line.</summary>
    internal string Who => $"{Client} · label {Label}";

    /// <summary>Who wants what, as Agents' waiting row says it: the tool's name, else the agent's, and what was asked for.</summary>
    internal string Wants => UseText.Wants(
        Core.Clients.McpClientCatalog.Find(Label)?.DisplayName ?? Core.Clients.McpClientCatalog.Find(Client)?.DisplayName ?? Client,
        Detail.Length > 0 ? Detail : UseText.FieldFrom(Field, Entry[(Entry.LastIndexOf('/', StringComparison.Ordinal) + 1)..]));

    /// <summary>The entry and field on one line.</summary>
    internal string What => $"{Entry} · {Field}";

    /// <summary>What a waiting row says was asked for: the item and field, a run's command, a linked set's fields, a save's place, or a terminal's change.</summary>
    internal string Asked => Detail.Length > 0 ? Detail : What;

    /// <summary>Takes the place and time left of the same request read again.</summary>
    internal void Update(ActivityRow read)
    {
        ArgumentNullException.ThrowIfNull(read);

        Number = read.Number;
        Left = read.Left;
        LeftText = read.LeftText;
    }

    internal static ActivityRow Waiting(int number, WaitingRequest waiting) =>
        new(number, waiting.Prompt, waiting.Remaining, "answered for you in");

    /// <summary>An agent's run a person is being asked about.</summary>
    internal static ActivityRow WaitingRun(int number, WaitingRun waiting) =>
        new(
            number,
            waiting.Prompt.Client,
            waiting.Prompt.Label ?? "none configured",
            $"{waiting.Prompt.Command} · {string.Join(", ", waiting.Prompt.VariableNames)}",
            "run",
            "answered for you in " + Seconds(waiting.Remaining))
        {
            LeftText = Humanized(waiting.Remaining),
        };

    /// <summary>A <c>keypaste run --session</c> request a person is being asked about.</summary>
    internal static ActivityRow WaitingEnv(int number, WaitingEnv waiting) =>
        new(
            number,
            waiting.Prompt.Requester ?? SessionAuthority.RunnerClient,
            "none configured",
            $"{waiting.Prompt.Project} · {waiting.Prompt.Profile} · {waiting.Prompt.Command}",
            "set",
            "answered for you in " + Seconds(waiting.Remaining))
        {
            LeftText = Humanized(waiting.Remaining),
        };

    /// <summary>A terminal's edit a person is being asked about, named by its command as a claim: any program can type one.</summary>
    internal static ActivityRow WaitingEdit(int number, WaitingEdit waiting)
    {
        var prompt = waiting.Prompt;
        var what = $"A change to {prompt.Item}, asked from a terminal";

        return new(number, prompt.Command, "none configured", what, "edit", "answered for you in " + Seconds(waiting.Remaining))
        {
            Detail = what,
            LeftText = Humanized(waiting.Remaining),
        };
    }

    /// <summary>An agent's linked set a person is being asked about, naming each item and field.</summary>
    internal static ActivityRow WaitingSet(int number, WaitingSet waiting)
    {
        var prompt = waiting.Prompt;
        var fields = prompt.ItemsAndFields;

        return new(number, prompt.Client, prompt.Label ?? "none configured", fields, "linked set", "answered for you in " + Seconds(waiting.Remaining))
        {
            Detail = fields,
            LeftText = Humanized(waiting.Remaining),
        };
    }

    /// <summary>An agent's request that the person save a value at the place it names.</summary>
    internal static ActivityRow WaitingSave(int number, WaitingSave waiting)
    {
        var prompt = waiting.Prompt;

        return new(number, prompt.Client, prompt.Label ?? "none configured", prompt.Where, prompt.Field, "answered for you in " + Seconds(waiting.Remaining))
        {
            Detail = $"Save {prompt.Field} in {prompt.Where}",
            LeftText = Humanized(waiting.Remaining),
        };
    }

    /// <summary>An agent's request that the person allow a change to an item.</summary>
    internal static ActivityRow WaitingChange(int number, WaitingChange waiting)
    {
        var prompt = waiting.Prompt;

        return new(number, prompt.Client, prompt.Label ?? "none configured", prompt.Item, "change", "answered for you in " + Seconds(waiting.Remaining))
        {
            Detail = prompt.Says,
            LeftText = Humanized(waiting.Remaining),
        };
    }

    /// <summary>Minutes and seconds, as the prompt counts down; rounded up, as <see cref="Seconds"/> is.</summary>
    private static string Humanized(TimeSpan remaining)
    {
        var seconds = (int)Math.Ceiling(Math.Max(0, remaining.TotalSeconds));
        return string.Create(CultureInfo.InvariantCulture, $"Denies in {seconds / 60}:{seconds % 60:00}");
    }

    // Rounded up, so a request with half a second left does not read as over.
    private static string Seconds(TimeSpan remaining) =>
        string.Create(CultureInfo.InvariantCulture, $"{(int)Math.Ceiling(Math.Max(0, remaining.TotalSeconds))} s");
}
