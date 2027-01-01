using System.Globalization;
using Keypaste.Core.Agents;

namespace Keypaste.Core.Approval;

/// <summary>An agent's request as the person is asked about it, with what its card needs to say what a yes would come to.</summary>
/// <param name="Ask">The request, read from the vault.</param>
/// <param name="Access">What decides, as it did when the request was read.</param>
public sealed record AgentQuestion(AgentAsk Ask, IAccessReader Access)
{
    /// <summary>Whether Always allow can be kept, which a vault opened to read only can't.</summary>
    public bool CanKeep { get; init; } = true;

    /// <summary>Why Always allow can't be kept for the run that asks, as the agent's page says it, or null where that isn't why.</summary>
    public AllowHolds? NotKeptFor { get; init; }

    /// <summary>Reads the other environment's value (<see cref="AgentAsk.AlsoIn"/>) once the person asks for it.</summary>
    public Func<string?>? OtherValue { get; init; }

    /// <summary>Whether the program is the tool the person connected here, or one they let use its name. Any other is asked about for each use, whatever is set.</summary>
    public bool IsRecognized { get; init; }

    /// <summary>Whether the person can connect it in this vault: it gives a name nobody connected there, and no maker's check says that the program is another's.</summary>
    public bool CanBeConnected { get; init; }

    /// <summary>Who asks, as it was checked, so an answer counts for that program alone; null where nobody in particular does.</summary>
    internal AskingAgent? Asker { get; init; }

    /// <summary>What tells whether an item it is about was saved again since, for what a card doesn't show.</summary>
    internal string Versions { get; init; } = string.Empty;

    /// <summary>Whether another question is the same one, so an answer to this holds for it. The agent's reason, which it words anew, and the name it gives itself, which it can change with each request, don't count.</summary>
    internal bool IsSame(AgentQuestion other) => string.Equals(Same, other.Same, StringComparison.Ordinal);

    /// <summary>What the person was shown that a yes is for, and which items it was about.</summary>
    internal string Same => string.Join('\0', [
        Ask.For.ToString(), Ask.Who.Name, Asker?.Proof, Ask.What, Ask.Folder, Ask.Expires?.ToString("O", CultureInfo.InvariantCulture), Ask.KeyHasValue?.ToString(), Ask.Address.ToString(), Ask.AlsoIn, Ask.HiddenKeyExists.ToString(), Versions,
        .. Ask.Keys.SelectMany(key => new[]
        {
            key.Item, key.Field.Key, key.Name, key.Title, key.Kind.ToString(), key.Where, key.Folder, key.Expires?.ToString("O", CultureInfo.InvariantCulture), $"{Ask.PlaceOf(key)}",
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

    /// <summary>What Always allow keeps, as the card said it.</summary>
    public YesTerms? Terms { get; init; }

    /// <summary>For <see cref="AskedFor.Add"/>, the value they typed.</summary>
    public string? Value
    {
        init => _value = value;
    }

    /// <summary>Whether they allowed it.</summary>
    public bool Allows => Answer is ApprovalAnswer.ApprovedOnce or ApprovalAnswer.AlwaysAllowed;

    /// <summary>Hands over the value they typed, once, so nothing holds it after.</summary>
    /// <returns>The value, or null when there is none or it was taken.</returns>
    internal string? TakeValue() => Interlocked.Exchange(ref _value, null);

    /// <summary>The answer as it counts for a question: one that lacks what the question asked for, or gives more than it offered, is a no.</summary>
    internal CardAnswer For(AgentQuestion question)
    {
        if (!Allows)
        {
            return new CardAnswer(Answer);
        }

        var ask = question.Ask;

        if (ask.HiddenKeyExists)
        {
            return new CardAnswer(ApprovalAnswer.Denied);
        }

        var picked = ask.IsPick ? ask.Keys.FirstOrDefault(key => ReferenceEquals(key, Picked)) : null;
        var value = TakeValue();

        if ((ask.IsPick && picked is null) || (ask.For == AskedFor.Add && value is not { Length: > 0 }))
        {
            return new CardAnswer(ApprovalAnswer.Denied);
        }

        var answered = picked is null ? ask : ask.Picked(picked);
        return Answer == ApprovalAnswer.AlwaysAllowed && !(question.CanKeep && Terms is { } terms && terms.Yes.Ask.For == answered.For && terms.Yes.Ask.Keys.SequenceEqual(answered.Keys))
            ? new CardAnswer(ApprovalAnswer.Denied)
            : new CardAnswer(Answer) { Picked = picked, Value = ask.For == AskedFor.Add ? value : null, Terms = Answer == ApprovalAnswer.AlwaysAllowed ? Terms : null };
    }
}
