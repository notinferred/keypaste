using Keypaste.Core.Agents;

namespace Keypaste.Desktop.ViewModels.Agents;

/// <summary>A note over an agent's page and what the person can do about it.</summary>
/// <param name="Title">What it asks, or empty where its words say it all.</param>
/// <param name="Words">What is so.</param>
/// <param name="More">What each answer does, or empty.</param>
/// <param name="Answers">Its buttons, in order.</param>
internal sealed record AgentPageNote(string Title, IReadOnlyList<Word> Words, string More, IReadOnlyList<AgentSettingChoice> Answers)
{
    /// <summary>All it says, as a screen reader tells it.</summary>
    internal string Spoken => string.Join(' ', new[] { Title, Word.Join(Words), More }.Where(part => part.Length > 0));

    internal bool HasTitle => Title.Length > 0;

    internal bool HasMore => More.Length > 0;
}
