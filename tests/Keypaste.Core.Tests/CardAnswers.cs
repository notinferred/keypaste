using Keypaste.Core.Agents;
using Keypaste.Core.Approval;

namespace Keypaste.Core.Tests;

/// <summary>What a card asks and what it sends back for a press of one of its buttons, for a test with no window.</summary>
internal static class CardAnswers
{
    /// <summary>A question to read one field of an item, decided by the rules keypaste starts with.</summary>
    /// <param name="name">The item.</param>
    /// <param name="field">The field.</param>
    /// <param name="agent">Who asks.</param>
    /// <returns>The question.</returns>
    internal static AgentQuestion Question(EntryName name, string field = "password", string agent = "claude-code")
    {
        MappedItem item = new("0a", name, [], [name.GroupPath]) { Subjects = [RequestSubject.OfField(field)] };
        var access = AccessMaps.Of("fake", [], [item], name.GroupPath).Follow(AccessSentences.Defaults);
        return new AgentQuestion(new AgentAsk(Who.Agent(agent), agent, AskedFor.Read, [new AskedKey(field, name.Title, item.Id, RequestSubject.OfField(field), new RuledType(FieldType.Secret)) { Where = name.GroupPath, Folder = name.GroupPath }]) { Reason = "deploy billing" }, access);
    }

    /// <summary>The answer a card gives.</summary>
    /// <param name="question">What the card asks.</param>
    /// <param name="answer">The button pressed.</param>
    /// <param name="picked">The key picked, where it offers several.</param>
    /// <param name="typed">What is in its field.</param>
    /// <param name="keep">Sets the second step of Always allow, or null for what it starts with.</param>
    /// <returns>The answer.</returns>
    internal static CardAnswer To(AgentQuestion question, ApprovalAnswer answer, AskedKey? picked = null, string? typed = null, Func<AgentYes, AgentYes>? keep = null)
    {
        var ask = question.Ask;
        var about = ask.IsPick ? picked is null ? null : ask.Picked(picked) : ask;
        var yes = answer == ApprovalAnswer.AlwaysAllowed && about is not null ? AgentYes.First(about, question.Access, ask.At) : null;

        return new CardAnswer(answer)
        {
            Picked = picked,
            Value = typed,
            Terms = yes is null ? null : YesTerms.Of(keep?.Invoke(yes) ?? yes, question.Access, ask.At),
        };
    }
}
