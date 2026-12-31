namespace Keypaste.Access;

/// <summary>What the open vault holds that a sentence about access can name, by name and never by value.</summary>
/// <param name="Places">The environments, project by project.</param>
/// <param name="Folders">The folders, by path.</param>
/// <param name="Items">The items, by title.</param>
/// <param name="KeysNotSecret">How many keys are marked not secret, each counted once in a project.</param>
public sealed record VaultContents(IReadOnlyList<AskedPlace> Places, IReadOnlyList<ContentFolder> Folders, IReadOnlyList<ContentItem> Items, int KeysNotSecret)
{
    /// <summary>What a vault that isn't open holds.</summary>
    public static VaultContents None { get; } = new([], [], [], 0);
}

/// <summary>A folder.</summary>
/// <param name="Id">Its UUID as hex.</param>
/// <param name="Name">Its path.</param>
/// <param name="Within">The UUIDs of the folders it is in, the innermost first.</param>
public sealed record ContentFolder(string Id, string Name, IReadOnlyList<string> Within);

/// <summary>An item.</summary>
/// <param name="Id">Its UUID as hex.</param>
/// <param name="Name">Its name.</param>
/// <param name="Kind">What it is for.</param>
/// <param name="Folders">The UUIDs of the folders it is in, the innermost first.</param>
public sealed record ContentItem(string Id, EntryName Name, ItemKind Kind, IReadOnlyList<string> Folders)
{
    /// <summary>The IDs of the projects it is in.</summary>
    public IReadOnlyList<string> Projects { get; init; } = [];
}
