namespace Keypaste.Core.Projects;

/// <summary>One thing a removed stage takes from its project, by name; it holds no value.</summary>
/// <param name="Name">The key, or the file's name.</param>
/// <param name="Item">The UUID of the item that holds it.</param>
/// <param name="Goes">Whether it goes with its item, rather than staying on an item that only leaves the stage.</param>
/// <param name="IsFile">Whether it is a file.</param>
public sealed record StageContent(string Name, string? Item, bool Goes, bool IsFile);
