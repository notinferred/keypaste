using Keypaste.Core.Approval;

namespace Keypaste.Desktop.ViewModels.Cards;

/// <summary>What a card reaches beside its answers. Each but <paramref name="Never"/> puts the request back to wait unanswered, and the card away.</summary>
/// <param name="Open">Opens the settings that decide the request.</param>
/// <param name="Connect">Opens the sheet that connects the tool that asks.</param>
/// <param name="Never">Refuses everything from now on that the tool asks by the name it gives, or every tool that gives none where it doesn't either, and says why where it couldn't.</param>
internal sealed record CardSettings(Action<AgentQuestion> Open, Action<AgentQuestion> Connect, Func<AgentQuestion, ValueTask<string?>> Never);
