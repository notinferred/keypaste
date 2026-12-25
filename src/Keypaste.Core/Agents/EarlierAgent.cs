namespace Keypaste.Core.Agents;

/// <summary>An agent that used a vault before each vault listed its own agents.</summary>
/// <param name="Name">Its name.</param>
/// <param name="Patterns">The <c>--expose</c> patterns it was set up with, which held what it saw.</param>
public sealed record EarlierAgent(string Name, IReadOnlyList<string> Patterns);
