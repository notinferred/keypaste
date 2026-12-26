namespace Keypaste.Desktop.ViewModels.Projects;

/// <summary>The icon beside a key, by the words in its name.</summary>
internal static class TableKeyIcon
{
    private static readonly (string[] Words, string Icon)[] _icons =
    [
        (["DATABASE", "POSTGRES", "MYSQL", "REDIS", "MONGO"], "database"),
        (["EMAIL", "MAIL"], "mail"),
        (["KEY", "SECRET", "TOKEN", "PASS", "CREDENTIAL"], "key"),
        (["URL", "HOST", "DOMAIN"], "globe"),
    ];

    internal static string For(string name) =>
        Array.Find(_icons, icon => icon.Words.Any(word => name.Contains(word, StringComparison.OrdinalIgnoreCase))).Icon ?? "sliders";
}
