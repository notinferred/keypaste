namespace Keypaste.Core.Upgrades;

/// <summary>How an old <c>.env</c> item differs from the item a variable is on now.</summary>
public enum EnvDifferenceKind
{
    /// <summary>Both have a value, and the two differ.</summary>
    Changed = 0,

    /// <summary>The <c>.env</c> item no longer holds the variable, which is still on its own item.</summary>
    Removed = 1,

    /// <summary>The <c>.env</c> item holds a value for a variable that is on no item outside the Trash.</summary>
    Added = 2,
}

/// <summary>
/// A change that reached a <c>.env</c> item after the upgrade gave its variables items of their own, as an older keypaste on another device
/// makes. The value on the variable's own item stays in use; the person takes this one or leaves it.
/// </summary>
/// <param name="Project">The project.</param>
/// <param name="Environments">The stages the variable is in.</param>
/// <param name="Key">The variable's name.</param>
/// <param name="Kind">How the two differ.</param>
public sealed record EnvDifference(string Project, IReadOnlyList<string> Environments, string Key, EnvDifferenceKind Kind)
{
    /// <summary>The item the variable is on, or null when it is on none.</summary>
    public EntryName? Item { get; init; }

    /// <summary>The value in use, or null when the variable is on no item.</summary>
    public string? Value { get; init; }

    /// <summary>When the value in use was set.</summary>
    public DateTimeOffset? Changed { get; init; }

    /// <summary>The value the <c>.env</c> item has, or null when it lost the variable.</summary>
    public string? EnvValue { get; init; }

    /// <summary>When that value was set there, or the variable removed, as far as the item's history tells.</summary>
    public DateTimeOffset EnvChanged { get; init; }

    /// <summary>
    /// When the value came back after another one, or null when it didn't. Someone set it again then, or a copy that still had it changed another
    /// variable: the history of a merged item doesn't say which.
    /// </summary>
    public DateTimeOffset? EnvChangedAgain { get; init; }

    /// <summary>The records that hold it, by UUID in hex: one, or one from each copy that found it by itself.</summary>
    public IReadOnlyList<string> Records { get; init; } = [];

    /// <summary>The <c>.env</c> item's UUID.</summary>
    internal Guid Home { get; init; }

    /// <summary>The fingerprint an answer is kept by.</summary>
    internal string Print { get; init; } = string.Empty;

    /// <summary>What it is about, without either value.</summary>
    /// <returns>Such as <c>shop/dev FOO Changed</c>.</returns>
    public override string ToString() => $"{Project}/{string.Join(',', Environments)} {Key} {Kind}";
}
