using System.Text.RegularExpressions;
using Xunit;

namespace Keypaste.Desktop.Tests;

/// <summary>
/// The desktop app's files sit where their layer and feature say (ARCHITECTURE, Desktop UI): Views/&lt;Feature&gt;/ and ViewModels/&lt;Feature&gt;/
/// mirror each other, Theme/ is split by layer, each namespace matches its folder, and a file in a feature folder holds one type named
/// as the file, so a reader finds a type by its name and its feature by its folder. The app's tests keep the same rules.
/// </summary>
[Trait("Level", "Rules")]
public sealed partial class FolderLayoutTests
{
    // Theme's layers: the palette and tokens, the built-in controls' themes, keypaste's own controls' themes, icons, and the patterns views compose.
    private static readonly string[] _themeLayers = ["Tokens", "Controls", "Parts", "Icons", "Patterns"];

    [GeneratedRegex(@"^namespace ([\w.]+);", RegexOptions.Multiline)]
    private static partial Regex Namespace();

    [GeneratedRegex(@"^(?:(?:internal|public|file)\s+)?(?:(?:static|sealed|abstract|readonly|partial|ref)\s+)*(?:record\s+(?:struct|class)\s+|record\s+|class\s+|struct\s+|enum\s+|interface\s+)([A-Za-z_]\w*)", RegexOptions.Multiline)]
    private static partial Regex TopLevelType();

    [Fact]
    public void Views_and_view_models_sit_only_in_feature_folders()
    {
        var loose = FeatureLayers()
            .SelectMany(Directory.EnumerateFiles)
            .Select(file => Path.GetRelativePath(Root(), file));
        Assert.Empty(loose);
    }

    // The features views and view models are grouped by (ARCHITECTURE, Desktop UI).
    private static readonly string[] _features = ["Shell", "Vaults", "Items", "Search", "Generator", "Settings", "Security", "Agents", "Cards", "Sheets", "Projects", "Suggestions"];

    /// <summary>Views/, ViewModels/ and their tests hold the same feature folders, each one of the agreed features.</summary>
    [Fact]
    public void Feature_folders_are_the_agreed_ones_and_mirror_each_other()
    {
        var folders = FeatureLayers().Select(layer => Directory.EnumerateDirectories(layer).Select(Path.GetFileName).OfType<string>().Order(StringComparer.Ordinal).ToList()).ToList();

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
        var wrong = Sources()
            .Select(source => (source.Path, Namespace: Namespace().Match(File.ReadAllText(source.File)).Groups[1].Value, Expected: Expected(source.Project, source.Path)))
            .Where(source => source.Namespace != source.Expected)
            .Select(source => $"{source.Path}: {source.Namespace}, not {source.Expected}");
        Assert.Empty(wrong);

        static string Expected(string project, string file) =>
            string.Join('.', [project, .. file.Split('/')[..^1]]);
    }

    [Fact]
    public void A_file_in_a_feature_folder_holds_one_type_named_as_the_file()
    {
        var mixed = Sources()
            .Where(source => source.Path.Split('/') is [_, _, _])
            .Select(source => (source.Path, Types: TopLevelType().Matches(File.ReadAllText(source.File)).Select(match => match.Groups[1].Value).ToList()))
            .Where(source => source.Types.Count != 1 || source.Types[0] != Path.GetFileName(source.Path).Split('.')[0])
            .Select(source => $"{source.Path}: {string.Join(", ", source.Types)}");
        Assert.Empty(mixed);
    }

    // Views/ and ViewModels/ of the app and of its tests.
    private static IEnumerable<string> FeatureLayers() =>
        from project in new[] { Desktop(), Tests() }
        from layer in new[] { "Views", "ViewModels" }
        select Path.Combine(project, layer);

    // Each source file of the app and of its tests, with its project's root namespace and its path in the project.
    private static IEnumerable<(string Project, string File, string Path)> Sources() =>
        from project in new[] { Desktop(), Tests() }
        from file in Directory.EnumerateFiles(project, "*.cs", SearchOption.AllDirectories)
        let path = Path.GetRelativePath(project, file).Replace('\\', '/')
        where path.Split('/')[0] is not ("obj" or "bin")
        select (Path.GetFileName(project), file, path);

    private static string Desktop() => Path.Combine(Root(), "src", "Keypaste.Desktop");

    private static string Tests() => Path.Combine(Root(), "tests", "Keypaste.Desktop.Tests");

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
