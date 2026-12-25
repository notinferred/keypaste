using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;
using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>
/// Every script under <c>scripts/</c> is named by some other tracked file and opens with a line saying what it is for, so
/// nothing there is dead or anonymous. scripts/plan-areas.txt lists every script, and a script names itself, so neither
/// counts as a caller.
/// </summary>
[Trait("Level", "Rules")]
public sealed class ScriptRulesTests
{
    private const string _planTable = "scripts/plan-areas.txt";

    [Fact]
    public void Every_script_is_named_by_another_file()
    {
        var files = TrackedTextFiles();
        var scripts = Scripts(files.Keys);
        Assert.Contains("scripts/verify.sh", scripts);

        var unnamed = Unnamed(scripts, files);

        Assert.True(
            unnamed.Count == 0,
            "nothing but the plan table names these scripts, so nothing runs them:\n  " + string.Join("\n  ", unnamed)
            + "\n\nCall each from a workflow, verify.sh, another script or a project, or name it in a document or in the header"
            + " of the file it writes; or delete it.");
    }

    [Fact]
    public void A_script_named_only_by_the_plan_table_or_itself_is_unnamed()
    {
        Dictionary<string, string> files = new(StringComparer.Ordinal)
        {
            [".github/workflows/ci.yml"] = "run: bash scripts/called.sh",
            ["scripts/called.sh"] = "#!/usr/bin/env bash\n. \"$(dirname \"$0\")/lib/sourced.sh\"\n",
            ["scripts/lib/sourced.sh"] = "# shellcheck shell=bash\n",
            ["scripts/selfish.sh"] = "#!/usr/bin/env bash\n# Usage: selfish.sh\n",
            ["scripts/stray.py"] = "#!/usr/bin/env python3\n",
            ["scripts/not-stray.py"] = "#!/usr/bin/env python3\n",
            ["docs/notes.md"] = "the not-stray.py of a sentence, and a stray.pyc beside it",
            [_planTable] = "scripts/selfish.sh  scripts\nscripts/stray.py  scripts\n",
        };

        Assert.Equal(["scripts/selfish.sh", "scripts/stray.py"], Unnamed(Scripts(files.Keys), files));
    }

    [Fact]
    public void Every_script_opens_with_a_purpose_line()
    {
        var files = TrackedTextFiles();
        List<string> anonymous = [.. Scripts(files.Keys).Where(script => !OpensWithPurpose(files[script]))];

        Assert.True(
            anonymous.Count == 0,
            "these scripts do not open with a line saying what they are for:\n  " + string.Join("\n  ", anonymous)
            + "\n\nMake the first comment, after any #! line and shellcheck directive, one sentence of what the script does.");
    }

    [Theory]
    [InlineData("#!/usr/bin/env bash\n# Builds the thing.\nset -eu\n", true)]
    [InlineData("# shellcheck shell=bash\n# Helpers the gates share.\n", true)]
    [InlineData("#!/usr/bin/env python3\n\"\"\"Renders the icon.\n\"\"\"\n", true)]
    [InlineData("// Drives the app.\n", true)]
    [InlineData("# Runs verify.sh from PowerShell.\r\nparam()\r\n", true)]
    [InlineData("﻿# Runs verify.sh from PowerShell.\r\nparam()\r\n", true)]
    [InlineData("#!/usr/bin/env bash\nset -euo pipefail\n# Builds the thing.\n", false)]
    [InlineData("#!/usr/bin/env bash\n#\n# Builds the thing.\n", false)]
    [InlineData("#!/usr/bin/env bash\n# shellcheck disable=SC2016\n", false)]
    [InlineData("", false)]
    public void A_purpose_line_is_the_first_comment_after_the_shebang_and_directives(string text, bool expected) =>
        Assert.Equal(expected, OpensWithPurpose(text));

    [Fact]
    public void Every_shell_script_runs_on_the_bash_and_sed_macos_ships()
    {
        var files = TrackedTextFiles();
        List<string> found = [.. Scripts(files.Keys)
            .Where(script => script.EndsWith(".sh", StringComparison.Ordinal))
            .SelectMany(script => NewerBash(files[script]).Select(line => $"{script}: {line}"))];

        Assert.True(
            found.Count == 0,
            "these lines need a bash newer than the 3.2 macOS ships, or GNU sed, so they fail on a Mac and nowhere else:\n  "
            + string.Join("\n  ", found)
            + "\n\nUse what bash 3.2 has: named variables for a map, a while read loop for mapfile, tr for case; and sed -i.bak, then remove the .bak.");
    }

    [Theory]
    [InlineData("declare -A seen=()", true)]
    [InlineData("local -A map", true)]
    [InlineData("mapfile -t lines < file", true)]
    [InlineData("readarray -t lines < file", true)]
    [InlineData("[ \"${name^^}\" = X ]", true)]
    [InlineData("echo \"${name,,}\"", true)]
    [InlineData("local -n ref=$1", true)]
    [InlineData("cmd |& tee log", true)]
    [InlineData("sed -i 's/a/b/' file", true)]
    [InlineData("sed -i.bak 's/a/b/' file", false)]
    [InlineData("declare -a list=()", false)]
    [InlineData("echo \"${name:-default}\"", false)]
    [InlineData("# mapfile is not in bash 3.2", false)]
    public void A_line_needing_bash_4_or_later_is_found(string line, bool expected) =>
        Assert.Equal(expected, NewerBash(line).Count == 1);

    // Each line that uses what bash 3.2 lacks, associative arrays and namerefs, mapfile, case expansions and |&, or GNU sed's bare -i.
    private static List<string> NewerBash(string text) =>
        [.. text.Split('\n')
            .Select(line => line.Trim())
            .Where(line => !line.StartsWith('#')
                && Regex.IsMatch(line, @"\b(declare|local|typeset)\s+-[a-zA-Z]*[An]\b|\b(mapfile|readarray)\b|\$\{\w+(\^\^?|,,?)\}|\|&|\bsed\s+(-\w+\s+)*-i\s"))];

    // The programs a person or a job runs, as opposed to the data files and package manifests beside them.
    private static List<string> Scripts(IEnumerable<string> tracked) =>
        [.. tracked
            .Where(path => path.StartsWith("scripts/", StringComparison.Ordinal)
                && Path.GetExtension(path) is ".sh" or ".py" or ".js" or ".ps1")
            .Order(StringComparer.Ordinal)];

    // A script is named when another file holds its file name as a whole word, as a call, a source line or a link does.
    private static List<string> Unnamed(List<string> scripts, Dictionary<string, string> files)
    {
        List<string> unnamed = [];
        foreach (var script in scripts)
        {
            var name = script[(script.LastIndexOf('/') + 1)..];
            Regex word = new($@"(?<![\w.-]){Regex.Escape(name)}(?![\w-])");
            var named = files.Any(file => file.Key != script && file.Key != _planTable
                && file.Value.Contains(name, StringComparison.Ordinal) && word.IsMatch(file.Value));
            if (!named)
            {
                unnamed.Add(script);
            }
        }

        return unnamed;
    }

    private static bool OpensWithPurpose(string text)
    {
        // An editor may save a byte order mark before the first line.
        var first = text.TrimStart('﻿').Split('\n').Select(line => line.TrimEnd('\r'))
            .SkipWhile(line => line.StartsWith("#!", StringComparison.Ordinal) || line.StartsWith("# shellcheck ", StringComparison.Ordinal))
            .FirstOrDefault() ?? string.Empty;
        return Regex.IsMatch(first, @"^(#|//|"""""")\s*[A-Za-z`]");
    }

    // Each tracked or new file's text, without the binary ones; git leaves out what it ignores, so build output never counts.
    internal static Dictionary<string, string> TrackedTextFiles()
    {
        var root = VendoredWordList.RepoRoot();
        ProcessStartInfo start = new("git", "ls-files -z --cached --others --exclude-standard")
        {
            WorkingDirectory = root,
            RedirectStandardOutput = true,
            UseShellExecute = false,
        };
        using var git = Process.Start(start) ?? throw new InvalidOperationException("git did not start");
        var output = git.StandardOutput.ReadToEnd();
        git.WaitForExit();
        Assert.True(git.ExitCode == 0, $"git ls-files exited {git.ExitCode}; this test reads the index and needs git inside a checkout");

        Dictionary<string, string> files = new(StringComparer.Ordinal);
        foreach (var path in output.Split('\0', StringSplitOptions.RemoveEmptyEntries))
        {
            // A submodule is listed as a path with no file of its own here.
            var full = Path.Combine(root, path);
            if (!File.Exists(full))
            {
                continue;
            }

            var bytes = File.ReadAllBytes(full);
            if (!bytes.Contains((byte)0))
            {
                files[path] = Encoding.UTF8.GetString(bytes);
            }
        }

        Assert.NotEmpty(files);
        return files;
    }
}
