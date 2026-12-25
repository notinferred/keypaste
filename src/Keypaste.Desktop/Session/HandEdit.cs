using Keypaste.Core;

namespace Keypaste.Desktop.Session;

/// <summary>One key someone changed in a .env by hand.</summary>
/// <param name="Key">The key.</param>
internal sealed record HandEdit(string Key)
{
    /// <summary>What the file has, or null when its line is gone.</summary>
    internal string? Value { get; init; }

    /// <summary>Why it can't be taken into keypaste, or null.</summary>
    internal string? Refusal { get; init; }

    /// <summary>The other environments and projects that taking it changes too.</summary>
    internal IReadOnlyList<ProjectMembership> AlsoIn { get; init; } = [];

    /// <summary>Whether it also changed in keypaste since the file was written.</summary>
    internal bool ChangedInKeypasteToo { get; init; }

    /// <summary>What it is about, never the value.</summary>
    /// <returns>The key.</returns>
    public override string ToString() => Key;
}
