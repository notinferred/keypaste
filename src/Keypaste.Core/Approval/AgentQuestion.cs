using System.Globalization;
using Keypaste.Core.Agents;

namespace Keypaste.Core.Approval;

/// <summary>An agent's request as the person is asked about it, with what its card needs beside it.</summary>
/// <param name="Ask">The request, read from the vault.</param>
public sealed record AgentQuestion(AgentAsk Ask)
{
    private readonly Func<string> _readVersions = () => string.Empty;

    /// <summary>Reads the other environment's value (<see cref="AgentAsk.AlsoIn"/>) once the person asks for it.</summary>
    public Func<string?>? OtherValue { get; init; }

    /// <summary>Whether the program is the tool the person connected here, or one they let use its name. Any other is asked about for each use, whatever is set.</summary>
    public bool IsRecognized { get; init; }

    /// <summary>Whether the person confirmed this very program, or lets any program use its tool's name. Where a maker can't be checked, a program is recognized by its name alone and isn't confirmed.</summary>
    public bool IsConfirmed { get; init; }

    /// <summary>
    /// Each setting that decides it, as it is kept: whom it is for, what it is about and its place, so a screen can open that one. A default is
    /// among them, marked as one (<see cref="AccessStatement.IsDefault"/>); empty where nothing set decides, as for what always asks.
    /// </summary>
    public IReadOnlyList<AccessStatement> DecidedBy { get; init; } = [];

    /// <summary>Whether it asks since Read values is off for the tool, a switch that can be off with nothing set.</summary>
    public bool IsReadingOff { get; init; }

    /// <summary>Whether an Allow in the settings is enough to let it through; not for what is the person's each time: a value to type or replace, a key to pick, a key it can't see, or several values in one request.</summary>
    public bool CanGoThrough { get; init; } = true;

    /// <summary>Who asks, as it was checked, so an answer counts for that program alone; null where nobody in particular does.</summary>
    internal AskingAgent? Asker { get; init; }

    /// <summary>How it stands by the settings of now, which ends it once they answer it.</summary>
    internal Func<Standing> Standing { get; init; } = () => Approval.Standing.Asked;

    /// <summary>Reads what tells whether an item it is about was saved again since, for what a card doesn't show.</summary>
    internal Func<string> ReadVersions
    {
        get => _readVersions;
        init => (_readVersions, Versions) = (value, value());
    }

    /// <summary>What <see cref="ReadVersions"/> said as it was judged.</summary>
    internal string Versions { get; private init; } = string.Empty;

    internal static IReadOnlyList<AccessStatement> SettingsOf(IEnumerable<DecidedRule> decisions) => [.. decisions.Select(each => each.Said).OfType<AccessStatement>().DistinctBy(each => each.Id, StringComparer.Ordinal)];

    /// <summary>Whether another question is the same one, so an answer to this holds for it. The agent's reason, which it words anew, and a name keypaste can't check, which it can change with each request, don't count.</summary>
    internal bool IsSame(AgentQuestion other) => string.Equals(Same, other.Same, StringComparison.Ordinal) && string.Equals(Versions, other.Versions, StringComparison.Ordinal);

    /// <summary>What the person was shown that a yes is for. It holds for the items as they were then (<see cref="Versions"/>).</summary>
    internal string Same => string.Join('\0', [
        Ask.For.ToString(), IsRecognized ? Ask.Who.Name : null, Asker?.Window, Ask.What, Ask.Folder, Ask.TimeLimit?.ToString("c", CultureInfo.InvariantCulture), Ask.Expires?.ToString("O", CultureInfo.InvariantCulture), Ask.KeyHasValue?.ToString(), Ask.Address.ToString(), Ask.AlsoIn, Ask.HiddenKeyExists.ToString(), string.Join(',', Ask.SwitchesOff),
        .. Ask.Keys.SelectMany(key => new[]
        {
            key.Item, key.Field.Key, key.Name, key.Title, key.Kind.ToString(), key.Where, key.ProjectsNotOfWhere, key.Folder, key.Expires?.ToString("O", CultureInfo.InvariantCulture), $"{Ask.PlaceOf(key)}",
            string.Join('\n', key.Elsewhere),
        }),
    ]);
}

/// <summary>What the person answered an agent's request, or why nobody was asked.</summary>
/// <param name="answer">The answer.</param>
/// <remarks>No record, so nothing writes out a value the person typed.</remarks>
public sealed class CardAnswer(ApprovalAnswer answer)
{
    private string? _value;

    /// <summary>The answer.</summary>
    public ApprovalAnswer Answer { get; } = answer;

    /// <summary>For a pick (<see cref="AgentAsk.IsPick"/>), the key they picked.</summary>
    public AskedKey? Picked { get; init; }

    /// <summary>For <see cref="AskedFor.Add"/>, the value they typed.</summary>
    public string? Value
    {
        init => _value = value;
    }

    /// <summary>Whether they allowed it.</summary>
    public bool Allows => Answer == ApprovalAnswer.ApprovedOnce;

    /// <summary>Hands over the value they typed, once, so nothing holds it after.</summary>
    /// <returns>The value, or null when there is none or it was taken.</returns>
    internal string? TakeValue() => Interlocked.Exchange(ref _value, null);

    /// <summary>The answer as it counts for a question: one that lacks what the question asked for, or gives more than it offered, is a no.</summary>
    internal CardAnswer For(AgentQuestion question)
    {
        var isAboutSwitches = question.Ask.SwitchesOff.Count > 0;

        if (isAboutSwitches ? Allows : Answer == ApprovalAnswer.KeptOff)
        {
            return new CardAnswer(ApprovalAnswer.Denied);
        }

        if (!Allows)
        {
            // Only the gate knows of a changed setting, so a card that says so went wrong.
            return new CardAnswer(Answer == ApprovalAnswer.SettingsChanged ? ApprovalAnswer.Failed : Answer);
        }

        var ask = question.Ask;

        if (ask.HiddenKeyExists)
        {
            return new CardAnswer(ApprovalAnswer.Denied);
        }

        var picked = ask.IsPick ? ask.Keys.FirstOrDefault(key => ReferenceEquals(key, Picked)) : null;
        var value = TakeValue();

        return (ask.IsPick && picked is null) || (ask.For == AskedFor.Add && value is not { Length: > 0 })
            ? new CardAnswer(ApprovalAnswer.Denied)
            : new CardAnswer(Answer) { Picked = picked, Value = ask.For == AskedFor.Add ? value : null };
    }
}
