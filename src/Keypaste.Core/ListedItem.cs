namespace Keypaste.Core;

/// <summary>One item as a list of the vault shows it: its names, its times and what it is for, never a password, a note or a custom field.</summary>
/// <param name="Name">The item, with its UUID.</param>
/// <param name="Kind">Its kind, by <see cref="ItemKinds"/>' rule.</param>
/// <param name="Tags">Its own tags.</param>
/// <param name="Modified">When it last changed.</param>
public sealed record ListedItem(EntryName Name, ItemKind Kind, IReadOnlyList<string> Tags, DateTimeOffset Modified)
{
    /// <summary>Its username, or empty.</summary>
    public string Username { get; init; } = string.Empty;

    /// <summary>Its URL, or empty.</summary>
    public string Url { get; init; } = string.Empty;

    /// <summary>When the person last used it and how often, or null when they never did.</summary>
    public PersonUse? Used { get; init; }

    /// <summary>What the certificate it is the item of says of itself, or null for any other item.</summary>
    public CertificateFacts? Certificate { get; init; }

    /// <summary>The project variable of its own it is, or null for any other item.</summary>
    public VariableItem? Variable { get; init; }

    /// <summary>Its path, as <see cref="VaultEntry.Path"/> gives it.</summary>
    public string Path => Name.GroupPath.Length == 0 ? Name.Title : Name.GroupPath + "/" + Name.Title;

    /// <summary>Where it is.</summary>
    /// <returns>Never its username or URL.</returns>
    public override string ToString() => Path;
}
