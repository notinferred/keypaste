using System.Text.RegularExpressions;
using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>
/// Every test class carries exactly one known <c>Level</c> trait and only known <c>Needs</c> traits, because
/// scripts/verify.sh chooses tests by them, so a class labelled wrongly would silently drop out of a run. A class that
/// scales its repetitions with <see cref="TestScale"/> is labelled <c>Needs=Stress</c>, which the scaled runs select, and
/// only Core.Tests and Desktop.Tests hold <c>Needs=Alone</c>, the projects verify.sh runs it apart for.
/// </summary>
/// <remarks>
/// A class inherits the traits of its base classes, as xunit gives a derived class its base's class traits, but a nested
/// class does not inherit its outer class's, as xunit does not.
/// </remarks>
[Trait("Level", "Rules")]
public sealed partial class TestLabelRulesTests
{
    private static readonly string[] _levels = ["Unit", "Integration", "Process", "UI", "Rules"];
    private static readonly string[] _needs = ["Alone", "CultureFree", "LinuxOnly", "Stress"];

    [Fact]
    public void Every_test_class_has_one_known_level_and_only_known_needs()
    {
        var classes = TestClasses();
        Assert.Contains(classes, testClass => testClass.Name == nameof(TestLabelRulesTests));

        List<string> problems = [];
        foreach (var testClass in classes)
        {
            var where = $"{testClass.File} {testClass.Name}";
            var levels = testClass.Traits.Where(trait => trait.Name == "Level").Select(trait => trait.Value).ToList();
            if (levels.Count != 1 || !_levels.Contains(levels[0]))
            {
                problems.Add($"{where}: Level [{string.Join(", ", levels)}], where it needs exactly one of {string.Join(", ", _levels)}");
            }

            problems.AddRange(testClass.Traits.Where(trait => trait.Name == "Needs" && !_needs.Contains(trait.Value))
                .Select(trait => $"{where}: Needs \"{trait.Value}\" is not one of {string.Join(", ", _needs)}"));
            if (testClass.Scaled && !testClass.Traits.Contains(new Label("Needs", "Stress")))
            {
                problems.Add($"{where}: calls TestScale.Of without Needs=Stress, so no scaled run selects it");
            }

            if (testClass.Project is not ("Keypaste.Core.Tests" or "Keypaste.Desktop.Tests") && testClass.Traits.Contains(new Label("Needs", "Alone")))
            {
                problems.Add($"{where}: Needs=Alone outside Keypaste.Core.Tests and Keypaste.Desktop.Tests, where no run would take it apart");
            }
        }

        Assert.True(problems.Count == 0, string.Join(Environment.NewLine, problems));
    }

    private sealed record Label(string Name, string Value);

    private sealed record TestClass(string Project, string File, string Name, List<Label> Traits, bool Scaled);

    private sealed class Part(string project, string file, string name, string? baseName, bool isAbstract, List<Label> traits)
    {
        internal string Project { get; } = project;
        internal string File { get; } = file;
        internal string Name { get; } = name;
        internal string? BaseName { get; } = baseName;
        internal bool IsAbstract { get; } = isAbstract;
        internal List<Label> Traits { get; } = traits;
        internal bool HoldsTests { get; set; }
        internal bool Scaled { get; set; }
    }

    /// <summary>Each class under tests/ that xunit runs tests in, with the traits of every part of it and of its bases.</summary>
    private static List<TestClass> TestClasses()
    {
        var root = VendoredWordList.RepoRoot();
        List<Part> parts = [];
        foreach (var path in Directory.EnumerateFiles(Path.Combine(root, "tests"), "*.cs", SearchOption.AllDirectories))
        {
            var file = Path.GetRelativePath(root, path).Replace('\\', '/');
            if (!file.Contains("/bin/", StringComparison.Ordinal) && !file.Contains("/obj/", StringComparison.Ordinal))
            {
                parts.AddRange(PartsOf(file, File.ReadAllLines(path)));
            }
        }

        var classes = parts.GroupBy(part => (part.Project, part.Name)).ToDictionary(group => group.Key, group => group.ToList());
        IEnumerable<List<Part>> Lineage(List<Part> partial)
        {
            for (var seen = 0; partial is not null && seen < 16; seen++)
            {
                yield return partial;
                var baseName = partial.Select(part => part.BaseName).FirstOrDefault(name => name is not null);
                partial = classes.Where(other => other.Key.Project == partial[0].Project
                        && (other.Key.Name == baseName || other.Key.Name.EndsWith("+" + baseName, StringComparison.Ordinal)))
                    .Select(other => other.Value).FirstOrDefault()!;
            }
        }

        return [.. classes.Values
            .Where(partial => !partial.Any(part => part.IsAbstract))
            .Where(partial => Lineage(partial).Any(ancestor => ancestor.Any(part => part.HoldsTests)))
            .Select(partial => new TestClass(
                partial[0].Project,
                (partial.FirstOrDefault(part => part.HoldsTests) ?? partial[0]).File,
                partial[0].Name,
                [.. Lineage(partial).SelectMany(ancestor => ancestor.SelectMany(part => part.Traits))],
                Lineage(partial).Any(ancestor => ancestor.Any(part => part.Scaled))))];
    }

    /// <summary>
    /// The classes file declares, nested ones by their outer names, each owning the tests indented within it; the repository's
    /// format indents every member one step past its class, which is what places a test.
    /// </summary>
    private static List<Part> PartsOf(string file, string[] lines)
    {
        List<Part> parts = [];
        List<(int Indent, Part Part)> open = [];
        var inRawString = false;
        for (var i = 0; i < lines.Length; i++)
        {
            var line = lines[i];
            var rawQuotes = Regex.Count(line, "\"\"\"");
            if (inRawString || rawQuotes % 2 == 1)
            {
                inRawString ^= rawQuotes % 2 == 1;
                continue;
            }

            var indent = line.Length - line.TrimStart().Length;
            var declaration = ClassLine().Match(line);
            if (declaration.Success)
            {
                open.RemoveAll(scope => scope.Indent >= indent);
                var name = string.Join("+", open.Select(scope => scope.Part.Name.Split('+')[^1]).Append(declaration.Groups["name"].Value));
                var traits = AttributesAbove(lines, i).SelectMany(attribute => TraitAttribute().Matches(attribute))
                    .Select(match => new Label(match.Groups["name"].Value, match.Groups["value"].Value)).ToList();
                var baseName = declaration.Groups["base"].Success ? declaration.Groups["base"].Value.Split('.')[^1] : null;
                var part = new Part(file.Split('/')[1], file, name, baseName, declaration.Groups["modifiers"].Value.Contains("abstract", StringComparison.Ordinal), traits);
                parts.Add(part);
                open.Add((indent, part));
            }
            else if (line.Trim() == "}")
            {
                open.RemoveAll(scope => scope.Indent >= indent);
            }
            else if (TestAttribute().IsMatch(line) && open.LastOrDefault(scope => scope.Indent < indent).Part is { } owner)
            {
                owner.HoldsTests = true;
            }
            else if (line.Contains($"{nameof(TestScale)}.{nameof(TestScale.Of)}(", StringComparison.Ordinal) && open.Count > 0)
            {
                open[^1].Part.Scaled = true;
            }
        }

        return parts;
    }

    /// <summary>The attribute lines above a declaration, through any comments between them.</summary>
    private static IEnumerable<string> AttributesAbove(string[] lines, int declaration)
    {
        for (var i = declaration - 1; i >= 0; i--)
        {
            var line = lines[i].Trim();
            if (line.StartsWith('['))
            {
                yield return line;
            }
            else if (!line.StartsWith("//", StringComparison.Ordinal))
            {
                yield break;
            }
        }
    }

    [GeneratedRegex(@"^\s*(?<modifiers>((public|internal|private|protected|file|sealed|static|abstract|partial) )*)class (?<name>[A-Za-z0-9_]+)(<[^>]*>)?(\([^)]*\))?(\s*:\s*(?<base>[A-Za-z0-9_.]+))?")]
    private static partial Regex ClassLine();

    [GeneratedRegex(@"^\s+\[(Fact|Theory)\b")]
    private static partial Regex TestAttribute();

    [GeneratedRegex(@"Trait\(\s*""(?<name>[^""]*)""\s*,\s*""(?<value>[^""]*)""\s*\)")]
    private static partial Regex TraitAttribute();
}
