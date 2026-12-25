namespace Keypaste.Core.Projects;

/// <summary>An item outside a project whose fields can give one of the project's keys its value.</summary>
/// <param name="Item">The item.</param>
/// <param name="Kind">What kind of item it is.</param>
/// <param name="Website">Its address, or empty.</param>
/// <param name="Fields">The fields that hold something, the password first.</param>
/// <param name="Fits">Whether its name says it is for the key.</param>
public sealed record LoginChoice(EntryName Item, ItemKind Kind, string Website, IReadOnlyList<string> Fields, bool Fits)
{
    // Words that say what a key holds rather than whose it is.
    private static readonly HashSet<string> _general = new(StringComparer.OrdinalIgnoreCase)
    {
        "ACCESS", "API", "APP", "AUTH", "BASE", "CLIENT", "CREDENTIAL", "DB", "EMAIL", "FROM", "HOST", "ID", "KEY", "NAME", "NEXT", "NODE", "PASS",
        "PASSWORD", "PORT", "PRIVATE", "PUBLIC", "PUBLISHABLE", "REACT", "SECRET", "SERVER", "SITE", "TOKEN", "URI", "URL", "USER", "USERNAME", "VITE", "WEBHOOK",
    };

    /// <summary>Every item whose fields can be chosen for a key, those for that key first and each group by name.</summary>
    /// <param name="vault">The open vault.</param>
    /// <param name="project">The project, whose own items are left out.</param>
    /// <param name="key">The key.</param>
    /// <returns>The choices.</returns>
    public static IReadOnlyList<LoginChoice> For(Vault vault, string project, string key)
    {
        ArgumentNullException.ThrowIfNull(vault);
        ArgumentNullException.ThrowIfNull(project);
        ArgumentNullException.ThrowIfNull(key);

        List<LoginChoice> choices = [];

        foreach (var entry in vault.ReadEntries())
        {
            if (entry.Uuid is null || entry.Title.Length == 0 || EnvConvention.ProjectOf(entry.GroupPath) is not null)
            {
                continue;
            }

            var name = EntryName.Of(entry) with { Uuid = entry.Uuid };
            IReadOnlyList<EntryField> custom;

            try
            {
                custom = vault.Fields(name) ?? [];
            }
            catch (VaultException)
            {
                // Two items under one path: no reference names either.
                continue;
            }

            List<string> fields =
            [
                .. entry.Password.Length > 0 ? ["password"] : Array.Empty<string>(),
                .. custom.Select(field => field.Name),
                .. entry.Username.Length > 0 ? ["username"] : Array.Empty<string>(),
                .. entry.Url.Length > 0 ? ["url"] : Array.Empty<string>(),
            ];

            if (fields.Count > 0)
            {
                choices.Add(new LoginChoice(name, entry.Kind, entry.Url, fields, IsFor(key, entry.Title, entry.Url)));
            }
        }

        return [.. choices.OrderBy(choice => !choice.Fits).ThenBy(choice => choice.Item.Title, StringComparer.CurrentCultureIgnoreCase)];
    }

    /// <summary>Whether an item's name or address holds a word of the key's that says whose it is.</summary>
    internal static bool IsFor(string key, string title, string website) => key.Split('_', StringSplitOptions.RemoveEmptyEntries)
        .Where(word => word.Length > 2 && !_general.Contains(word))
        .Any(word => title.Contains(word, StringComparison.OrdinalIgnoreCase) || website.Contains(word, StringComparison.OrdinalIgnoreCase));
}
