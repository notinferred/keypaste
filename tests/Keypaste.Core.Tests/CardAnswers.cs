using Keypaste.Core.Agents;
using Keypaste.Core.Approval;

namespace Keypaste.Core.Tests;

/// <summary>What a card asks and what it sends back for a press of one of its buttons, for a test with no window.</summary>
internal static class CardAnswers
{
    /// <summary>A question to read one field of an item.</summary>
    /// <param name="name">The item.</param>
    /// <param name="field">The field.</param>
    /// <param name="agent">Who asks.</param>
    /// <returns>The question.</returns>
    internal static AgentQuestion Question(EntryName name, string field = "password", string agent = "claude-code") =>
        new(new AgentAsk(Who.Agent(agent), agent, AskedFor.Read, [new AskedKey(field, name.Title, "0a", RequestSubject.OfField(field), new RuledType(FieldType.Secret)) { Where = name.GroupPath, Folder = name.GroupPath }]) { Reason = "deploy billing" });

    /// <summary>The answer a card gives.</summary>
    /// <param name="answer">The button pressed.</param>
    /// <param name="picked">The key picked, where it offers several.</param>
    /// <param name="typed">What is in its field.</param>
    /// <returns>The answer.</returns>
    internal static CardAnswer To(ApprovalAnswer answer, AskedKey? picked = null, string? typed = null) =>
        new(answer) { Picked = picked, Value = typed };
}
