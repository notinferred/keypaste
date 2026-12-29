namespace Keypaste.Core.Projects;

/// <summary>One of several items that hold a project's key in one environment.</summary>
/// <remarks>Its constructor is written out so it has no <c>Deconstruct</c>, which would hand its value out under a name no ban sees.</remarks>
public sealed record ProjectHolding
{
    /// <summary>One item's holding.</summary>
    /// <param name="item">The item.</param>
    /// <param name="value">What it says, followed to its login.</param>
    /// <param name="login">The login the value comes from, or null when it is the environment's own.</param>
    public ProjectHolding(EntryName item, string value, ProjectLogin? login) => (Item, Value, Login) = (item, value, login);

    /// <summary>The item.</summary>
    public EntryName Item { get; init; }

    /// <summary>What it says, followed to its login.</summary>
    public string Value { get; init; }

    /// <summary>The login the value comes from, or null when it is the environment's own.</summary>
    public ProjectLogin? Login { get; init; }

    /// <summary>The value's type, its login's field's where it comes from one.</summary>
    public FieldType Type { get; init; } = FieldType.Secret;

    /// <summary>The item, never the value.</summary>
    /// <returns>The item's path.</returns>
    public override string ToString() => Item.ToString();
}
