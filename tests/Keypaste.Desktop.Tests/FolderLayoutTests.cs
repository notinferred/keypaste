using System.Text.RegularExpressions;
using Xunit;

namespace Keypaste.Desktop.Tests;

/// <summary>
/// The desktop app's files sit where their layer and feature say (ARCHITECTURE, Desktop UI): Views/&lt;Feature&gt;/ and ViewModels/&lt;Feature&gt;/
/// mirror each other, Theme/ is split by layer, each namespace matches its folder, and a file in a feature folder holds one type named
/// as the file, so a reader finds a type by its name and its feature by its folder.
/// </summary>
/// <remarks>
/// <c>flat-files-baseline.txt</c> lists the files still directly in Views/ and ViewModels/ when the rule began; a file may leave the
/// list as its feature moves into a folder, and a new one may never join it, so the list only shrinks.
/// </remarks>
[Trait("Level", "Rules")]
public sealed partial class FolderLayoutTests
{
    private const string _baseline = "flat-files-baseline.txt";

    // Theme's layers: the palette and tokens, the built-in controls' themes, keypaste's own controls' themes, icons, and the patterns views compose.
    private static readonly string[] _themeLayers = ["Tokens", "Controls", "Parts", "Icons", "Patterns"];

    [GeneratedRegex(@"^namespace ([\w.]+);", RegexOptions.Multiline)]
    private static partial Regex Namespace();

    [GeneratedRegex(@"^(?:(?:internal|public|file)\s+)?(?:(?:static|sealed|abstract|readonly|partial|ref)\s+)*(?:record\s+(?:struct|class)\s+|record\s+|class\s+|struct\s+|enum\s+|interface\s+)([A-Za-z_]\w*)", RegexOptions.Multiline)]
    private static partial Regex TopLevelType();

    [Fact]
    public void No_view_or_view_model_is_added_outside_a_feature_folder_and_the_list_only_shrinks()
    {
        var desktop = Desktop();
        var flat = new[] { "Views", "ViewModels" }
            .SelectMany(layer => Directory.EnumerateFiles(Path.Combine(desktop, layer)).Select(file => $"{layer}/{Path.GetFileName(file)}"))
            .Order(StringComparer.Ordinal)
            .ToList();
        var allowed = File.ReadAllLines(Path.Combine(Root(), "tests", "Keypaste.Desktop.Tests", _baseline))
            .Where(line => line.Length > 0 && !line.StartsWith('#'))
            .ToHashSet(StringComparer.Ordinal);

        Assert.True(flat.All(allowed.Contains), "files directly in Views/ or ViewModels/; put them in a feature folder:\n" + string.Join('\n', flat.Where(file => !allowed.Contains(file))));
        Assert.True(allowed.All(flat.Contains), $"remove these lines of {_baseline}, which moved or went:\n" + string.Join('\n', allowed.Where(file => !flat.Contains(file))));
    }

    // The features views and view models are grouped by (ARCHITECTURE, Desktop UI).
    private static readonly string[] _features = ["Shell", "Vault", "Items", "Search", "Generator", "Settings", "Security", "Agents", "Cards", "Sheets", "Projects"];

    /// <summary>Views/, ViewModels/ and their tests hold the same feature folders, each one of the agreed features.</summary>
    [Fact]
    public void Feature_folders_are_the_agreed_ones_and_mirror_each_other()
    {
        var root = Root();
        string[] layers =
        [
            Path.Combine(Desktop(), "Views"), Path.Combine(Desktop(), "ViewModels"),
            Path.Combine(root, "tests", "Keypaste.Desktop.Tests", "Views"), Path.Combine(root, "tests", "Keypaste.Desktop.Tests", "ViewModels"),
        ];
        var folders = layers.Select(layer => Directory.EnumerateDirectories(layer).Select(Path.GetFileName).OfType<string>().Order(StringComparer.Ordinal).ToList()).ToList();

        Assert.All(folders.SelectMany(names => names), name => Assert.Contains(name, _features));
        Assert.All(folders, names => Assert.Equal(folders[0], names));
    }

    [Fact]
    public void Theme_holds_its_files_only_in_its_layer_folders()
    {
        var theme = Path.Combine(Desktop(), "Theme");

        Assert.Empty(Directory.EnumerateFiles(theme));
        Assert.Equal(_themeLayers.Order(StringComparer.Ordinal), Directory.EnumerateDirectories(theme).Select(Path.GetFileName).Order(StringComparer.Ordinal));
    }

    [Fact]
    public void Each_namespace_matches_its_folder()
    {
        var desktop = Desktop();
        var wrong = Sources(desktop)
            .Select(file => (File: Path.GetRelativePath(desktop, file).Replace('\\', '/'), Namespace: Namespace().Match(File.ReadAllText(file)).Groups[1].Value))
            .Where(source => source.Namespace != Expected(source.File))
            .Select(source => $"{source.File}: {source.Namespace}, not {Expected(source.File)}");
        Assert.Empty(wrong);

        static string Expected(string file) =>
            string.Join('.', ["Keypaste", "Desktop", .. file.Split('/')[..^1]]);
    }

    [Fact]
    public void A_file_in_a_feature_folder_holds_one_type_named_as_the_file()
    {
        var desktop = Desktop();
        var mixed = Sources(desktop)
            .Where(file => Path.GetRelativePath(desktop, file).Replace('\\', '/').Split('/') is [_, _, _])
            .Select(file => (File: file, Types: TopLevelType().Matches(File.ReadAllText(file)).Select(match => match.Groups[1].Value).ToList()))
            .Where(source => source.Types.Count != 1 || source.Types[0] != Path.GetFileName(source.File).Split('.')[0])
            .Select(source => $"{Path.GetRelativePath(desktop, source.File)}: {string.Join(", ", source.Types)}");
        Assert.Empty(mixed);
    }

    private static IEnumerable<string> Sources(string desktop) =>
        Directory.EnumerateFiles(desktop, "*.cs", SearchOption.AllDirectories)
            .Where(file => Path.GetRelativePath(desktop, file).Replace('\\', '/').Split('/')[0] is not ("obj" or "bin"));

    private static string Desktop() => Path.Combine(Root(), "src", "Keypaste.Desktop");

    private static string Root()
    {
        var directory = AppContext.BaseDirectory;

        while (!File.Exists(Path.Combine(directory, "keypaste.app.slnx")))
        {
            directory = Path.GetDirectoryName(directory.TrimEnd(Path.DirectorySeparatorChar)) ?? throw new InvalidOperationException("keypaste.app.slnx not found above the tests");
        }

        return directory;
    }
}
