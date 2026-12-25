using Keypaste.Core.Agents;

namespace Keypaste.Desktop.Session;

/// <summary>Something an agent did, as its page says it.</summary>
/// <param name="Words">What.</param>
/// <param name="At">When, the last time where it did so several times.</param>
internal sealed record AgentDeed(IReadOnlyList<Word> Words, DateTimeOffset At);
