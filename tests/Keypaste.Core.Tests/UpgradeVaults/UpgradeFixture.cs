using System.Security.Cryptography;
using System.Text;
using KeePassLib;

namespace Keypaste.Core.Tests;

/// <summary>A copy of the vault keypaste 1.0.2 wrote (UpgradeVaults/README.md), with the type tokens its app wrote, for a test to upgrade.</summary>
internal static class UpgradeFixture
{
    /// <summary>The master password of every upgrade vault.</summary>
    internal const string Password = "keypaste-fixture-password";

    /// <summary>The setup key 1.0.2's CLI stored, untyped, on the login and as a project variable.</summary>
    internal const string Seed = "JBSWY3DPEHPK3PXP";

    internal static readonly EntryName Stripe = new("api", "Stripe");

    internal static readonly EntryName Deploy = new("ops", "Deploy");

    internal static readonly EntryName Home = new("env/shop", ".env");

    internal static readonly EntryName ProdHome = new("env/shop", ".env.prod");

    /// <summary>The environment 1.0.2 gave a run of the dev stage, lower-case variable and setup key as stored included.</summary>
    internal static readonly IReadOnlyDictionary<string, string> DevBefore = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["API_KEY"] = "sk-live-1",
        ["DATABASE_URL"] = "postgres://shop:pw@db.example/shop",
        ["GITHUB_2FA"] = Seed,
        ["api_url"] = "https://api.shop.example",
    };

    private const string _layoutKey = "keypaste.fields";

    /// <summary>Copies the vault into <paramref name="directory"/>, adding the tokens 1.0.2's app wrote for TOKEN and Memo, in the login and its first revision.</summary>
    /// <param name="directory">An empty directory the caller removes.</param>
    /// <returns>The copy's path.</returns>
    internal static string Copy(string directory)
    {
        var path = Path.Combine(directory, "vault.kdbx");
        File.Copy(Path.Combine(AppContext.BaseDirectory, "UpgradeVaults", "v1.0.2", "vault.kdbx"), path);
        ForeignEdit.InFile(path, Password, database =>
        {
            var stripe = database.RootGroup.GetEntries(true).Single(entry => entry.Strings.ReadSafe(PwDefs.TitleField) == Stripe.Title);
            stripe.CustomData.Set(_layoutKey, $$"""[{"name":"TOKEN","type":"hidden"},{{Multiline("Memo", "first line of the memo")}}]""");
            stripe.History.GetAt(0).CustomData.Set(_layoutKey, """[{"name":"TOKEN","type":"hidden"}]""");
        });

        return path;
    }

    /// <summary>A field's layout entry as 1.0.2's app wrote its Multi-line type, with the fingerprint of the value it typed.</summary>
    internal static string Multiline(string name, string value) =>
        $$"""{"name":"{{name}}","type":"multiline","fingerprint":"{{Convert.ToBase64String(SHA256.HashData(Encoding.UTF8.GetBytes(value))[..16])}}"}""";

    /// <summary>Copies the vault holding the notes 1.0.2 masked and showed (UpgradeVaults/README.md) into <paramref name="directory"/>, as it wrote them.</summary>
    /// <returns>The copy's path.</returns>
    internal static string CopyNotes(string directory)
    {
        var path = Path.Combine(directory, "notes.kdbx");
        File.Copy(Path.Combine(AppContext.BaseDirectory, "UpgradeVaults", "v1.0.2", "notes.kdbx"), path);
        return path;
    }

    /// <summary>Copies the vault 1.1.2 could no longer open, two copies it upgraded apart and KeePassXC merged (UpgradeVaults/README.md), into <paramref name="directory"/>.</summary>
    /// <returns>The copy's path.</returns>
    internal static string CopyMerged(string directory)
    {
        var path = Path.Combine(directory, "merged.kdbx");
        File.Copy(Path.Combine(AppContext.BaseDirectory, "UpgradeVaults", "v1.1.2", "merged.kdbx"), path);
        return path;
    }

    /// <summary>Sets an entry's stored layout straight in the file, as another device's keypaste 1.0.2 writes it.</summary>
    internal static void WriteLayout(string path, string title, string layout) =>
        ForeignEdit.InFile(path, Password, database =>
            database.RootGroup.GetEntries(true).Single(entry => entry.Strings.ReadSafe(PwDefs.TitleField) == title).CustomData.Set(_layoutKey, layout));

    /// <summary>Every stored layout in the file, revisions included, as another KeePass program reads it.</summary>
    internal static IReadOnlyList<string> Layouts(string path) =>
        ForeignEdit.Read(path, Password, database =>
            database.RootGroup.GetEntries(true).SelectMany(entry => new[] { entry }.Concat(entry.History)).Select(each => each.CustomData.Get(_layoutKey)).OfType<string>().ToList());

    /// <summary>The vault's format version as the file stores it, or null.</summary>
    internal static string? FormatIn(string path) =>
        ForeignEdit.Read(path, Password, database => database.RootGroup.CustomData.Get("keypaste.format"));

    /// <summary>Stores a format version straight in the file, as another keypaste writes it.</summary>
    internal static void WriteFormat(string path, string version, string password = Password) =>
        ForeignEdit.InFile(path, password, database => database.RootGroup.CustomData.Set("keypaste.format", version));
}
