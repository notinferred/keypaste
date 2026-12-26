namespace Keypaste.Core.Agents;

/// <summary>What a key goes by in the vault: a file's own name, a project key's variable, and otherwise its item's title with the field unless that is the item's only secret.</summary>
/// <param name="Name">The name.</param>
/// <param name="Field">The field to say after it, or nothing.</param>
/// <param name="IsOwnWord">Whether the field is one of keypaste's words, such as <c>password</c>, and not a name somebody gave.</param>
/// <param name="SaysItem">Whether the name is that of its item too.</param>
internal sealed record VaultName(string Name, string Field, bool IsOwnWord, bool SaysItem)
{
    /// <summary>The whole name.</summary>
    internal string Text => Field.Length == 0 ? Name : $"{Name} {Field}";

    /// <summary>The names in it that somebody gave.</summary>
    internal IEnumerable<string> Given => Field.Length == 0 || IsOwnWord ? [Name] : [Name, Field];

    /// <summary>What a key goes by where a line says its place or its project.</summary>
    internal static VaultName Of(AskedKey key, bool isInProject) => key switch
    {
        { Field.IsAttachment: true } => new(key.Field.Name, string.Empty, false, string.Equals(key.Field.Name, key.Title, StringComparison.Ordinal)),
        _ when isInProject && key.Field.IsCustom && !IsTitled(key) => new(key.Field.Name, string.Empty, false, false),
        _ => OfItem(key),
    };

    /// <summary>What a key goes by where nothing but its row says which it is.</summary>
    internal static VaultName OfItem(AskedKey key) =>
        new(key.Title, (key.IsOnlySecret && !key.Field.IsAttachment) || IsTitled(key) ? string.Empty : key.Field.Name, !key.Field.IsCustom, true);

    private static bool IsTitled(AskedKey key) =>
        !key.Field.IsAttachment && (string.Equals(key.Title, key.Field.Name, StringComparison.Ordinal) || string.Equals(EnvConvention.TitledVariable(key.Title), key.Field.Name, StringComparison.Ordinal));
}
