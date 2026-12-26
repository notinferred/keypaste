namespace Keypaste.Core.Projects;

/// <summary>One of several items that hold a project's key in one environment.</summary>
/// <param name="Item">The item.</param>
/// <param name="Value">What it says, followed to its login.</param>
/// <param name="Login">The login the value comes from, or null when it is the environment's own.</param>
public sealed record ProjectHolding(EntryName Item, string Value, ProjectLogin? Login)
{
    /// <summary>The item, never the value.</summary>
    /// <returns>The item's path.</returns>
    public override string ToString() => Item.ToString();
}
