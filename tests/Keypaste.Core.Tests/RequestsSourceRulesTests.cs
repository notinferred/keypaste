using System.Text.RegularExpressions;
using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>Requests sits below the modules that encode, decide on and record a request, and Ipc below the ones that decide and own a session.</summary>
/// <remarks>
/// C# lets any namespace of one assembly name any other, so the direction is read from the source: each listed module's files name
/// only the Core modules it may use, by a using directive or a qualified name. Comments are left out.
/// </remarks>
[Trait("Level", "Rules")]
public sealed partial class RequestsSourceRulesTests
{
    // What each module may name besides Core's root namespace and itself.
    private static readonly Dictionary<string, string[]> _below = new(StringComparer.Ordinal)
    {
        ["Requests"] = ["Audit", "Home", "Online"],
        ["Ipc"] = ["Audit", "Browser", "Home", "Install", "Online", "Requests", "Web"],
    };

    [Fact]
    public void Each_module_names_only_the_modules_below_it() =>
        Assert.Empty(_below.SelectMany(module => Files(module.Key).SelectMany(file => Above(module.Key, file))));

    [Fact]
    public void The_rule_finds_an_upward_name()
    {
        var file = Files("Requests").First();
        Assert.NotEmpty(Above("Requests", file with { Text = "using Keypaste.Core.Approval;\n" + file.Text }));
        Assert.NotEmpty(Above("Requests", file with { Text = file.Text + "\nvar x = Keypaste.Core.Ipc.ApproverWire.Version;" }));
        Assert.Empty(Above("Requests", file with { Text = file.Text + "\n// using Keypaste.Core.Approval;" }));
    }

    [GeneratedRegex(@"\bKeypaste\.Core\.(\w+)\b")]
    private static partial Regex Named();

    private static IEnumerable<string> Above(string module, Source file) =>
        Named().Matches(Code(file.Text))
            .Select(match => match.Groups[1].Value)
            .Where(name => name != module && Modules().Contains(name) && !_below[module].Contains(name))
            .Distinct()
            .Select(name => $"{module}/{file.Name} names {name}");

    private static string Code(string text) =>
        string.Join('\n', text.Split('\n').Where(line => !line.TrimStart().StartsWith("//", StringComparison.Ordinal)));

    private static string Root() => Path.Combine(VendoredWordList.RepoRoot(), "src", "Keypaste.Core");

    private static HashSet<string> Modules() =>
        [.. Directory.GetDirectories(Root()).Select(Path.GetFileName).OfType<string>().Where(name => name is not ("bin" or "obj"))];

    private static List<Source> Files(string module) =>
        [.. Directory.GetFiles(Path.Combine(Root(), module), "*.cs", SearchOption.AllDirectories)
            .Select(path => new Source(Path.GetFileName(path), File.ReadAllText(path)))];

    private sealed record Source(string Name, string Text);
}
