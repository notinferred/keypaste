namespace Keypaste.Desktop.ViewModels.Agents;

/// <summary>One fact a loosening confirmation names about what changes, such as its agent or its project.</summary>
/// <param name="Name">What the fact is.</param>
/// <param name="Value">Its value, every name in it sanitized.</param>
internal sealed record LooseningFact(string Name, string Value);
