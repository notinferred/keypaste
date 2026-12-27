using System.Diagnostics;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>Build invariants of <c>.github/workflows</c>, the composite actions in <c>.github/actions</c>, the plan table <c>scripts/plan-areas.txt</c> and the container images the scripts run, which no compiler reads.</summary>
[Trait("Level", "Rules")]
public sealed class WorkflowRulesTests
{
    [Fact]
    public void EveryActionIsPinnedToACommitAndNotToATag()
    {
        List<string> unpinned = [];
        foreach (var file in WorkflowAndActionFiles())
        {
            var lines = File.ReadAllLines(file);
            for (var i = 0; i < lines.Length; i++)
            {
                var match = Regex.Match(lines[i], @"uses:\s*(?<ref>[^\s#]+)");
                if (!match.Success)
                {
                    continue;
                }

                var reference = match.Groups["ref"].Value;

                // A local action or reusable workflow is this repository's own file, versioned with it.
                if (reference.StartsWith('.'))
                {
                    continue;
                }

                var at = reference.LastIndexOf('@');
                var pin = at < 0 ? string.Empty : reference[(at + 1)..];

                if (!Regex.IsMatch(pin, "^[0-9a-f]{40}$"))
                {
                    unpinned.Add($"{RepoRelative(file)}:{i + 1} {reference}");
                }
            }
        }

        Assert.True(
            unpinned.Count == 0,
            "these actions are pinned to something mutable:\n  "
            + string.Join("\n  ", unpinned));
    }

    // A tag moves when its publisher pushes again, so the workflows and the scripts name each container image by digest,
    // as the workflows name each action by commit.
    [Fact]
    public void EveryContainerImageIsPinnedToADigest()
    {
        List<string> unpinned = [];
        foreach (var file in WorkflowAndActionFiles())
        {
            unpinned.AddRange(
                UnpinnedImages(File.ReadAllLines(file)).Select(found => $"{RepoRelative(file)}:{found.Line} {found.Text}"));
        }

        var scripts = IndexModes("scripts").Keys.ToList();
        Assert.NotEmpty(scripts);
        foreach (var script in scripts)
        {
            var lines = File.ReadAllLines(Path.Combine(RepoRoot(), script));
            var found = script.EndsWith(".sh", StringComparison.Ordinal) ? UnpinnedScriptImages(lines)
                : Path.GetFileName(script) == "Dockerfile" ? UnpinnedDockerfileImages(lines)
                : [];
            unpinned.AddRange(found.Select(image => $"{script}:{image.Line} {image.Text}"));
        }

        Assert.True(
            unpinned.Count == 0,
            "these container images are named by something mutable:\n  "
            + string.Join("\n  ", unpinned)
            + "\n\nName each as <name>@sha256:<digest> # <tag>: in a workflow, in an image key or a *_IMAGE variable a docker"
            + " command passes on; in a script, in a variable a docker command passes on; in a Dockerfile, on its FROM line.");
    }

    [Fact]
    public void ScriptImageDiscoveryReadsVariablesBuiltImagesAndDockerCommands()
    {
        var digest = new string('a', 64);
        var script = $$"""
            image='ubuntu@sha256:{{digest}}' # 24.04
            tagged="ubuntu:24.04"
            built=keypaste-local
            docker build -q -t "$built" scripts/container
            # docker run --rm ubuntu:24.04 is only a comment
            docker run --rm -v "$PWD:/w" "$image" true
            docker run --rm "${built}" true
            docker run --rm -v "$PWD:/w" \
              "$tagged" true
            docker run --rm -v "$PWD:/w" debian:12 true
            docker pull rhysd/actionlint@sha256:{{digest}}
            """;
        var dockerfile = $$"""
            # FROM ubuntu:24.04 in a comment
            FROM ubuntu:24.04@sha256:{{digest}}
            FROM debian:12 AS build
            """;

        Assert.Equal(
            ["docker run --rm -v \"$PWD:/w\" \"$tagged\" true", "docker run --rm -v \"$PWD:/w\" debian:12 true"],
            UnpinnedScriptImages(script.Split('\n')).Select(image => image.Text));
        Assert.Equal(["FROM debian:12 AS build"], UnpinnedDockerfileImages(dockerfile.Split('\n')).Select(image => image.Text));
    }

    [Fact]
    public void ImageDiscoveryReadsImageKeysImageVariablesAndDockerCommands()
    {
        var digest = new string('a', 64);
        var workflow = $$"""
            jobs:
              gate:
                container: debian:12
                services:
                  db:
                    image: postgres@sha256:{{digest}}
                steps:
                  - env:
                      PINNED_IMAGE: alpine@sha256:{{digest}} # 3
                      TAGGED_IMAGE: 'alpine:3'
                    run: |
                      docker run --rm "$PINNED_IMAGE" true
                      docker run --rm ${PINNED_IMAGE} true
                      docker run --rm alpine:3 true
                      docker pull \
                        ubuntu:24.04
                      export SHELL_PINNED_IMAGE='debian@sha256:{{digest}}' # 12
                      SHELL_TAGGED_IMAGE=debian:12
                  - run: docker run --rm ubuntu@sha256:{{digest}} true
            """;

        var found = UnpinnedImages(workflow.Split('\n')).Select(image => image.Text);
        Assert.Equal(
            ["container: debian:12", "TAGGED_IMAGE: 'alpine:3'", "docker run --rm alpine:3 true", "docker pull ubuntu:24.04", "SHELL_TAGGED_IMAGE=debian:12"],
            found);
    }

    // Dependabot moves a Dockerfile's digest and nothing else, so a tag pinned in two places must be moved in both.
    [Fact]
    public void NoImageTagIsPinnedToTwoDigests()
    {
        var files = WorkflowAndActionFiles().Select(RepoRelative)
            .Concat(IndexModes("scripts").Keys)
            .ToList();
        var split = files
            .SelectMany(file => PinnedImageTags(File.ReadAllLines(Path.Combine(RepoRoot(), file))).Select(pin => (pin.Image, pin.Digest, File: file)))
            .GroupBy(pin => pin.Image, StringComparer.Ordinal)
            .Where(image => image.Select(pin => pin.Digest).Distinct(StringComparer.Ordinal).Count() > 1)
            .Select(image => image.Key + ": " + string.Join(", ", image.Select(pin => $"{pin.File} {pin.Digest[..12]}")))
            .ToList();

        Assert.True(
            split.Count == 0,
            "these image tags are pinned to more than one digest:\n  " + string.Join("\n  ", split)
            + "\n\nWrite the current index digest (docker buildx imagetools inspect <name>:<tag>) in every place.");
    }

    [Fact]
    public void PinnedImageTagsReadTheTagInlineOrBesideTheDigest()
    {
        var digest = new string('a', 64);
        var lines = $$"""
            FROM ubuntu:24.04@sha256:{{digest}}
            image='ubuntu@sha256:{{digest}}' # 24.04
              DEBIAN_IMAGE: debian@sha256:{{digest}} # 12-slim
            docker run rhysd/actionlint@sha256:{{digest}} -color
            """.Split('\n');

        Assert.Equal(
            ["ubuntu:24.04", "ubuntu:24.04", "debian:12-slim"],
            PinnedImageTags(lines).Select(pin => pin.Image));
    }

    [Fact]
    public void EveryScriptAWorkflowRunsDirectlyIsCommittedExecutable()
    {
        var invocations = DirectScriptInvocations();

        Assert.NotEmpty(invocations);

        var modes = IndexModes("scripts");

        List<string> wrong = [];
        foreach (var (script, where) in invocations.OrderBy(i => i.Key, StringComparer.Ordinal))
        {
            if (!modes.TryGetValue(script, out var mode))
            {
                wrong.Add($"{script} is run by {where} and is not committed at all");
            }
            else if (mode != "100755")
            {
                wrong.Add($"{script} is run by {where} and is committed {mode}, not 100755");
            }
        }

        Assert.True(
            wrong.Count == 0,
            "these scripts would be 'Permission denied' on a runner:\n  "
            + string.Join("\n  ", wrong)
            + "\n\nFix with: git update-index --chmod=+x <path>");
    }

    // ci ok is the only required check, so a job it does not wait for is a verdict no merge waits for. A job that waits
    // for ci ok, such as the advisory report, reads its verdict and cannot be part of it.
    [Fact]
    public void CiOkNeedsEveryOtherCiJob()
    {
        var lines = File.ReadAllLines(Path.Combine(RepoRoot(), ".github", "workflows", "ci.yml"));
        var jobsAt = Array.IndexOf(lines, "jobs:");
        Assert.True(jobsAt >= 0, "ci.yml has no top-level jobs: line");

        Dictionary<string, string[]> needsOf = [];
        string? current = null;
        foreach (var line in lines[(jobsAt + 1)..])
        {
            var job = Regex.Match(line, @"^  (?<id>[A-Za-z0-9_-]+):\s*$");
            if (job.Success)
            {
                current = job.Groups["id"].Value;
                needsOf[current] = [];
                continue;
            }

            var needs = Regex.Match(line, @"^    needs:\s*(\[(?<list>[^\]]*)\]|(?<one>[A-Za-z0-9_-]+))\s*$");
            if (current is not null && needs.Success)
            {
                var list = needs.Groups["one"].Success ? needs.Groups["one"].Value : needs.Groups["list"].Value;
                needsOf[current] = list.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
            }
        }

        Assert.True(needsOf.ContainsKey("ok"), "ci.yml has no ok job");
        Assert.NotEmpty(needsOf["ok"]);
        var missing = needsOf
            .Where(job => job.Key != "ok" && !job.Value.Contains("ok") && !needsOf["ok"].Contains(job.Key))
            .Select(job => job.Key)
            .ToList();

        Assert.True(missing.Count == 0, "ci ok does not wait for these ci.yml jobs: " + string.Join(", ", missing));
    }

    [Fact]
    public void DiscoveryReadsRunCommandsAndIgnoresMetadataAndInterpretedScripts()
    {
        var workflow = """
            on:
              push:
                paths:
                  - 'scripts/path-filter.sh'
            env:
              EXAMPLE: scripts/environment.sh
            jobs:
              gate:
                steps:
                  - name: scripts/step-name.sh
                    run: scripts/inline.sh
                  - run: 'scripts/quoted-inline.sh --check'
                  - run: |
                      # scripts/comment.sh
                      scripts/block.sh --check
                      bash scripts/bash-block.sh
                      sh scripts/sh-block.sh
                      source scripts/source-block.sh
                    env:
                      EXAMPLE: scripts/after-block.sh
                  - run: >-
                      scripts/folded.sh
                      --check
                  - run: bash scripts/bash-inline.sh
                  - run: sh scripts/sh-inline.sh
                  - run: source scripts/source-inline.sh
            """;

        var found = DirectScriptInvocations(workflow.Split('\n')).Select(invocation => invocation.Script);
        Assert.Equal(
            ["scripts/inline.sh", "scripts/quoted-inline.sh", "scripts/block.sh", "scripts/folded.sh"],
            found);
    }

    [Fact]
    public void CompiledSourcesFollowReferencesAndLinks()
    {
        Dictionary<string, string> projects = new(StringComparer.Ordinal)
        {
            ["src/App/App.csproj"] = """
                <Project>
                  <ItemGroup>
                    <ProjectReference Include="../Lib/Lib.csproj" />
                    <Compile Include="Inside/Own.cs" />
                    <Compile Include="../../tests/Shared/Linked.cs" />
                    <Compile Include="..\..\tests\Shared\Backslashed.cs" />
                  </ItemGroup>
                </Project>
                """,
            ["src/Lib/Lib.csproj"] = "<Project />",
        };

        Assert.Equal(
            ["src/App/", "tests/Shared/Linked.cs", "tests/Shared/Backslashed.cs", "src/Lib/"],
            CompiledSources(["src/App/App.csproj"], project => XDocument.Parse(projects[project])));
    }

    // The compat and aot gates, in the backend jobs, build AppDriver beside the solution.
    [Fact]
    public void EveryFileTheBackendBuildsPlansTheBackend() =>
        AssertPlanned("backend", [.. SolutionProjects("keypaste.slnx"), "tests/Keypaste.AppDriver/Keypaste.AppDriver.csproj"], []);

    // Processes.Tests starts the programs verify.sh builds for it, and the browser host gate builds the CLI and the fake
    // browser.
    [Fact]
    public void EveryFileTheDesktopBuildsPlansTheDesktop() =>
        AssertPlanned(
            "desktop",
            [.. DesktopProjects(), .. ProcessesPrograms(), "src/Keypaste.Cli/Keypaste.Cli.csproj", "tests/Keypaste.FakeBrowser/Keypaste.FakeBrowser.csproj"],
            []);

    [Fact]
    public void EveryFileTheExtensionsScriptsBuildPlansTheExtension() =>
        AssertPlanned("extension", [.. ScriptBuiltProjects("verify-extension-load.sh"), .. ScriptBuiltProjects("verify-browser-fill.sh")], []);

    [Fact]
    public void EveryRepositoryFileABackendTestReadsPlansTheBackend() =>
        AssertPlanned(
            "backend",
            [],
            [
                // BanExemptionsTests, CrashSourceRulesTests, SodiumSourceRulesTests and the Core and CLI source rules scan it.
                "src/",
                // BanExemptionsTests reads the analyzer settings and the build properties.
                ".editorconfig", "Directory.Build.props", "Directory.Build.targets", "Directory.Packages.props",
                // VendoredWordList, GenerateCommandTests, CommonPasswordsTests, PublicSuffixListTests and PasswordRulesTests read the vendored data.
                "third_party/eff-large-wordlist/", "third_party/seclists-common-passwords/", "third_party/publicsuffix/",
                "third_party/apple-password-rules/",
                // ExtensionVersionsTests reads both manifests and KeePassPlaceholdersTests compares the two copies of the refusal cases.
                "extension/",
                // ShareCryptoTests, CrashReportShapeTests and KeePassPlaceholdersTests read the shared vectors.
                "tests/vectors/",
                // PlatformUpdateTests reads the release definition.
                "release-targets.json",
                // ClaudeDesktopExtensionTests runs this.
                "packaging/claude-desktop/server/index.js",
            ]);

    // This class reads these too. ci's rules job runs it alone for any change beyond documents that plans no backend,
    // so each needs only a line beyond docs.
    [Fact]
    public void EveryFileTheseRulesReadPlansMoreThanDocuments()
    {
        var root = RepoRoot();
        List<string> projects = [.. SolutionProjects("keypaste.slnx"), .. DesktopProjects(), .. ProcessesPrograms(), .. ScriptBuiltProjects("verify-extension-load.sh"), .. ScriptBuiltProjects("verify-browser-fill.sh")];
        List<string> read =
        [
            "keypaste.slnx", "keypaste.app.slnx", ".github/", "scripts/plan-areas.txt", "scripts/plan.sh", "scripts/verify.sh",
            "scripts/verify-extension-load.sh", "scripts/verify-browser-fill.sh",
            .. ProjectClosure(projects, project => XDocument.Load(Path.Combine(root, project))),
            .. DirectScriptInvocations().Keys,
        ];
        var tracked = IndexModes().Keys;
        List<string> paths = [.. read.Distinct().SelectMany(entry => TrackedUnder(tracked, entry)).Distinct()];
        var planned = PlannedAreas(paths);
        List<string> unread = [.. paths.Where(path => planned[path] is null or ["docs"])];

        Assert.True(
            unread.Count == 0,
            "WorkflowRulesTests reads these, and scripts/plan-areas.txt plans no job that runs it for a change to them:\n  "
            + string.Join("\n  ", unread.Order(StringComparer.Ordinal)));
    }

    // The programs verify.sh builds for Processes.Tests, as its processes_programs names them.
    private static List<string> ProcessesPrograms()
    {
        var line = File.ReadAllLines(Path.Combine(RepoRoot(), "scripts", "verify.sh"))
            .Single(line => line.StartsWith("processes_programs=(", StringComparison.Ordinal));
        List<string> programs = [.. line[(line.IndexOf('(') + 1)..line.LastIndexOf(')')]
            .Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .Select(folder => $"{folder}/{folder[(folder.LastIndexOf('/') + 1)..]}.csproj")];
        Assert.NotEmpty(programs);
        return programs;
    }

    // The projects a gate script restores and builds in its "for project in ...; do" loop.
    private static List<string> ScriptBuiltProjects(string script)
    {
        var loop = File.ReadAllLines(Path.Combine(RepoRoot(), "scripts", script))
            .Select(line => Regex.Match(line, @"^for project in (?<projects>[^;]+); do"))
            .Single(match => match.Success);
        List<string> projects = [.. loop.Groups["projects"].Value.Split(' ', StringSplitOptions.RemoveEmptyEntries)];
        Assert.All(projects, project => Assert.EndsWith(".csproj", project, StringComparison.Ordinal));
        return projects;
    }

    // What verify.sh's desktop profile builds: the app solution and the consistency project.
    private static List<string> DesktopProjects() =>
        [.. SolutionProjects("keypaste.app.slnx"), "tests/Keypaste.Consistency.Tests/Keypaste.Consistency.Tests.csproj"];

    private static List<string> SolutionProjects(string solution) =>
        [.. XDocument.Load(Path.Combine(RepoRoot(), solution)).Descendants()
            .Where(element => element.Name.LocalName == "Project")
            .Select(project => project.Attribute("Path")?.Value ?? string.Empty)];

    // Each tracked file of the projects named and of every project they reference, each file they compile from
    // elsewhere, and each repository path named, must plan the area; a submodule is planned by its pinned commit's bare path.
    private static void AssertPlanned(string area, List<string> projects, List<string> paths)
    {
        var root = RepoRoot();
        var tracked = IndexModes().Keys;
        List<string> read = [.. CompiledSources(projects, project => XDocument.Load(Path.Combine(root, project))).Concat(paths).Distinct()
            .SelectMany(entry => TrackedUnder(tracked, entry)).Distinct()];
        var planned = PlannedAreas(read);

        List<string> unplanned = [];
        foreach (var path in read)
        {
            var areas = planned[path];

            // A project folder's Markdown is for people; the build only lists it.
            if (path.EndsWith(".md", StringComparison.Ordinal) && areas is ["docs"])
            {
                continue;
            }

            if (areas is null || !(areas.Contains(area) || areas.Contains("full")))
            {
                unplanned.Add($"{path} plans {(areas is null ? "no rule" : string.Join(",", areas))}");
            }
        }

        Assert.True(
            unplanned.Count == 0,
            $"the {area} jobs build or read these, and scripts/plan-areas.txt plans no {area} jobs for a change to them:\n  "
            + string.Join("\n  ", unplanned.Distinct().Order(StringComparer.Ordinal)));
    }

    // A folder, ending in a slash, stands for each tracked path under it and for itself as a submodule; a file for itself.
    private static List<string> TrackedUnder(IEnumerable<string> tracked, string entry)
    {
        List<string> paths = entry.EndsWith('/')
            ? [.. tracked.Where(path => path.StartsWith(entry, StringComparison.Ordinal) || path == entry.TrimEnd('/'))]
            : [entry];
        Assert.True(paths.Count > 0, $"{entry} holds no tracked file");
        return paths;
    }

    // The project files named and every project they reference.
    private static List<string> ProjectClosure(List<string> projects, Func<string, XDocument> load)
    {
        HashSet<string> seen = new(StringComparer.Ordinal);
        Queue<string> pending = new(projects);
        while (pending.TryDequeue(out var project))
        {
            if (!seen.Add(project))
            {
                continue;
            }

            var folder = project[..(project.LastIndexOf('/') + 1)];
            foreach (var reference in load(project).Descendants().Where(item => item.Name.LocalName == "ProjectReference"))
            {
                if (reference.Attribute("Include")?.Value is { } include)
                {
                    pending.Enqueue(Resolve(folder, include));
                }
            }
        }

        return [.. seen];
    }

    // The areas scripts/plan-areas.txt gives each path, or null where no rule names it, as plan.sh reads the table, so
    // the table has one reader.
    private static Dictionary<string, string[]?> PlannedAreas(List<string> paths)
    {
        // Forward slashes, which Git Bash also reads in a Windows path.
        var list = Path.GetTempFileName().Replace('\\', '/');
        try
        {
            File.WriteAllText(list, string.Concat(paths.Select(path => path + "\n")));
            ProcessStartInfo start = new(Bash())
            {
                ArgumentList = { "scripts/plan.sh", "--areas", list },
                WorkingDirectory = RepoRoot(),
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
            };
            using var plan = Process.Start(start) ?? throw new InvalidOperationException("bash did not start");
            var error = plan.StandardError.ReadToEndAsync();
            var output = plan.StandardOutput.ReadToEnd();
            plan.WaitForExit();
            Assert.True(plan.ExitCode == 0, $"plan.sh --areas exited {plan.ExitCode}: {error.Result}");

            Dictionary<string, string[]?> planned = new(StringComparer.Ordinal);
            foreach (var line in output.Split('\n', StringSplitOptions.RemoveEmptyEntries))
            {
                var fields = line.TrimEnd('\r').Split('\t');
                Assert.True(fields.Length == 2, $"plan.sh --areas printed a line that is not a path and its areas: {line}");
                planned[fields[0]] = fields[1].Length == 0 ? null : fields[1].Split(',');
            }

            Assert.Equal(paths.Count, planned.Count);
            return planned;
        }
        finally
        {
            File.Delete(list);
        }
    }

    // Git Bash on Windows, found above git.exe, since Windows' own bash.exe starts WSL.
    private static string Bash()
    {
        if (!OperatingSystem.IsWindows())
        {
            return "bash";
        }

        var git = (Environment.GetEnvironmentVariable("PATH") ?? string.Empty)
            .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
            .Select(directory => Path.Combine(directory, "git.exe"))
            .FirstOrDefault(File.Exists)
            ?? throw new InvalidOperationException("git.exe is not on PATH, so Git Bash cannot be found");
        for (var directory = Path.GetDirectoryName(git); directory is not null; directory = Path.GetDirectoryName(directory))
        {
            var bash = Path.Combine(directory, "bin", "bash.exe");
            if (File.Exists(bash))
            {
                return bash;
            }
        }

        throw new InvalidOperationException($"Git Bash was not found above {git}");
    }

    private static Dictionary<string, string> DirectScriptInvocations()
    {
        Dictionary<string, string> found = new(StringComparer.Ordinal);
        foreach (var file in WorkflowAndActionFiles())
        {
            foreach (var (script, line) in DirectScriptInvocations(File.ReadAllLines(file)))
            {
                found.TryAdd(script, $"{RepoRelative(file)}:{line}");
            }
        }

        return found;
    }

    // A composite action's steps run in the job that uses it, so they keep the workflows' rules.
    private static List<string> WorkflowAndActionFiles()
    {
        var github = Path.Combine(RepoRoot(), ".github");
        var workflows = Directory.GetFiles(Path.Combine(github, "workflows"), "*.yml");
        var actions = Directory.GetFiles(Path.Combine(github, "actions"), "action.yml", SearchOption.AllDirectories);

        Assert.NotEmpty(workflows);
        Assert.NotEmpty(actions);

        return [.. workflows, .. actions];
    }

    private static string RepoRelative(string file) =>
        Path.GetRelativePath(RepoRoot(), file).Replace('\\', '/');

    private static IEnumerable<(string Script, int Line)> DirectScriptInvocations(string[] lines)
    {
        foreach (var (command, line) in RunCommands(lines))
        {
            foreach (Match match in Regex.Matches(command, @"scripts/[A-Za-z0-9._-]+\.sh"))
            {
                var before = command[..match.Index].TrimEnd();
                if (before.EndsWith("bash", StringComparison.Ordinal)
                    || before.EndsWith("sh", StringComparison.Ordinal)
                    || before.EndsWith("source", StringComparison.Ordinal))
                {
                    continue;
                }

                yield return (match.Value, line);
            }
        }
    }

    // An image key or *_IMAGE variable whose value has no digest, and a docker command that names its image neither by
    // digest nor through a *_IMAGE variable; a command continued with a backslash is read whole.
    private static IEnumerable<(string Text, int Line)> UnpinnedImages(string[] lines)
    {
        const string Digest = "@sha256:[0-9a-f]{64}";
        for (var i = 0; i < lines.Length; i++)
        {
            var image = Regex.Match(lines[i], @"^\s*(?:-\s+)?(?:image|container|[A-Z0-9_]+_IMAGE):\s*(?<value>[^\s#][^#]*?)\s*(?:#.*)?$");
            if (image.Success && !Regex.IsMatch(image.Groups["value"].Value.Trim('\'', '"'), "^[^@\\s]+" + Digest + "$"))
            {
                yield return (lines[i].Trim(), i + 1);
            }
        }

        string? continued = null;
        var startLine = 0;
        foreach (var (command, line) in RunCommands(lines))
        {
            if (continued is null)
            {
                startLine = line;
            }

            var whole = continued is null ? command : continued + " " + command;
            if (whole.EndsWith('\\'))
            {
                continued = whole[..^1].TrimEnd();
                continue;
            }

            continued = null;
            var assigned = Regex.Match(whole, @"^(?:export\s+)?[A-Z0-9_]+_IMAGE=(?<value>[^\s#]+)");
            if (assigned.Success && !Regex.IsMatch(assigned.Groups["value"].Value.Trim('\'', '"'), "^[^@\\s]+" + Digest + "$"))
            {
                yield return (whole, startLine);
            }

            if (Regex.IsMatch(whole, @"\bdocker\s+(?:run|pull|create)\b")
                && !Regex.IsMatch(whole, Digest)
                && !Regex.IsMatch(whole, @"\$\{?[A-Z0-9_]+_IMAGE\b"))
            {
                yield return (whole, startLine);
            }
        }
    }

    // Each image pinned by digest whose tag is written inline (name:tag@sha256:...) or in a comment beside it, as
    // "name:tag"; a pin without a tag is left out, since nothing says which tag it stands for.
    private static IEnumerable<(string Image, string Digest)> PinnedImageTags(string[] lines)
    {
        foreach (var line in lines)
        {
            foreach (Match pin in Regex.Matches(line, @"(?<name>[a-z0-9][a-z0-9._/-]*)(?::(?<tag>[\w.-]+))?@sha256:(?<digest>[0-9a-f]{64})['""]?(?:\s*#\s*(?<comment>[\w.-]+))?"))
            {
                var tag = pin.Groups["tag"].Success ? pin.Groups["tag"].Value
                    : pin.Groups["comment"].Success ? pin.Groups["comment"].Value
                    : null;
                if (tag is not null)
                {
                    yield return ($"{pin.Groups["name"].Value}:{tag}", pin.Groups["digest"].Value);
                }
            }
        }
    }

    // A docker command in a script that names its image neither by digest nor through a variable assigned a digest, or
    // one the same script builds; a command continued with a backslash is read whole.
    private static IEnumerable<(string Text, int Line)> UnpinnedScriptImages(string[] lines)
    {
        const string Digest = "@sha256:[0-9a-f]{64}";
        HashSet<string> pinned = new(StringComparer.Ordinal);
        foreach (var line in lines)
        {
            var assigned = Regex.Match(line, @"^\s*(?:local\s+|readonly\s+)?(?<name>[A-Za-z_][A-Za-z0-9_]*)=(?<quote>['""]?)(?<value>[^'""\s]+)\k<quote>\s*(?:#.*)?$");
            if (assigned.Success && Regex.IsMatch(assigned.Groups["value"].Value, "^[^@\\s]+" + Digest + "$"))
            {
                pinned.Add(assigned.Groups["name"].Value);
            }

            var built = Regex.Match(line, @"\bdocker\s+build\b.*\s-t\s+""?\$\{?(?<name>[A-Za-z_][A-Za-z0-9_]*)");
            if (built.Success)
            {
                pinned.Add(built.Groups["name"].Value);
            }
        }

        string? continued = null;
        var startLine = 0;
        for (var i = 0; i < lines.Length; i++)
        {
            var line = lines[i].Trim();
            if (continued is null && (line.Length == 0 || line.StartsWith('#')))
            {
                continue;
            }

            if (continued is null)
            {
                startLine = i + 1;
            }

            var whole = continued is null ? line : continued + " " + line;
            if (whole.EndsWith('\\'))
            {
                continued = whole[..^1].TrimEnd();
                continue;
            }

            continued = null;
            if (Regex.IsMatch(whole, @"\bdocker\s+(?:run|pull|create)\b")
                && !Regex.IsMatch(whole, Digest)
                && !Regex.Matches(whole, @"\$\{?(?<name>[A-Za-z_][A-Za-z0-9_]*)").Any(use => pinned.Contains(use.Groups["name"].Value)))
            {
                yield return (whole, startLine);
            }
        }
    }

    private static IEnumerable<(string Text, int Line)> UnpinnedDockerfileImages(string[] lines)
    {
        for (var i = 0; i < lines.Length; i++)
        {
            var from = Regex.Match(lines[i], @"^\s*FROM\s+(?:--platform=\S+\s+)?(?<image>\S+)", RegexOptions.IgnoreCase);
            if (from.Success && !Regex.IsMatch(from.Groups["image"].Value, "@sha256:[0-9a-f]{64}$"))
            {
                yield return (lines[i].Trim(), i + 1);
            }
        }
    }

    private static IEnumerable<(string Command, int Line)> RunCommands(string[] lines)
    {
        int? blockIndent = null;
        for (var i = 0; i < lines.Length; i++)
        {
            var line = lines[i].TrimEnd('\r');
            var trimmed = line.TrimStart();
            if (trimmed.Length == 0 || trimmed.StartsWith('#'))
            {
                continue;
            }

            if (blockIndent is int indent && line.Length - trimmed.Length > indent)
            {
                yield return (trimmed, i + 1);
                continue;
            }

            blockIndent = null;
            var run = Regex.Match(line, @"^\s*(?:-\s+)?run:\s*(.*)$");
            if (!run.Success)
            {
                continue;
            }

            var value = run.Groups[1].Value.Trim();
            if (Regex.IsMatch(value, @"^[|>][+-]?(?:\s+#.*)?$"))
            {
                blockIndent = line.IndexOf("run:", StringComparison.Ordinal);
            }
            else
            {
                yield return (value.Trim('\'', '"'), i + 1);
            }
        }
    }

    // Each project's folder, ending in a slash, and each file it compiles from outside that folder, for the
    // projects named and every project they reference.
    private static List<string> CompiledSources(List<string> projects, Func<string, XDocument> load)
    {
        List<string> sources = [];
        HashSet<string> seen = new(StringComparer.Ordinal);
        Queue<string> pending = new(projects);
        while (pending.TryDequeue(out var project))
        {
            if (!seen.Add(project))
            {
                continue;
            }

            var folder = project[..(project.LastIndexOf('/') + 1)];
            sources.Add(folder);
            foreach (var item in load(project).Descendants())
            {
                if (item.Name.LocalName is not ("Compile" or "ProjectReference") || item.Attribute("Include")?.Value is not { } include)
                {
                    continue;
                }

                var path = Resolve(folder, include);
                if (item.Name.LocalName == "ProjectReference")
                {
                    pending.Enqueue(path);
                }
                else if (!path.StartsWith(folder, StringComparison.Ordinal))
                {
                    sources.Add(path);
                }
            }
        }

        return sources;
    }

    private static string Resolve(string folder, string include)
    {
        List<string> parts = [.. folder.Split('/', StringSplitOptions.RemoveEmptyEntries)];
        foreach (var part in include.Replace('\\', '/').Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            if (part == "..")
            {
                Assert.True(parts.Count > 0, $"{include} leaves the repository from {folder}");
                parts.RemoveAt(parts.Count - 1);
            }
            else if (part != ".")
            {
                parts.Add(part);
            }
        }

        return string.Join("/", parts);
    }

    // Each tracked path under the pathspec, or in the whole index, with its mode.
    private static Dictionary<string, string> IndexModes(string pathspec = ".")
    {
        // Windows with core.filemode=false cannot report the executable bits a runner will receive.
        ProcessStartInfo start = new("git", $"ls-files -s -- {pathspec}")
        {
            WorkingDirectory = RepoRoot(),
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };

        string output;
        string error;
        try
        {
            using var git = Process.Start(start)
                ?? throw new InvalidOperationException("git did not start");
            output = git.StandardOutput.ReadToEnd();
            error = git.StandardError.ReadToEnd();
            git.WaitForExit();
            Assert.True(
                git.ExitCode == 0,
                $"git ls-files exited {git.ExitCode}; this test cannot read the index: {error}");
        }
        catch (Exception exception) when (exception is not Xunit.Sdk.XunitException)
        {
            throw new InvalidOperationException(
                "This test reads committed file modes and needs git on PATH inside a checkout. "
                + "It is never skipped: a mode nobody could read is how the defect it exists to "
                + "catch reached two releases.",
                exception);
        }

        Dictionary<string, string> modes = new(StringComparer.Ordinal);
        foreach (var line in output.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            // git ls-files emits "<mode> <object> <stage>\t<path>".
            var tab = line.IndexOf('\t', StringComparison.Ordinal);
            Assert.True(tab > 0, $"unexpected git ls-files output: {line}");
            modes[line[(tab + 1)..].TrimEnd('\r')] = line[..line.IndexOf(' ', StringComparison.Ordinal)];
        }

        Assert.NotEmpty(modes);
        return modes;
    }

    private static string RepoRoot()
    {
        var directory = AppContext.BaseDirectory;
        while (!File.Exists(Path.Combine(directory, "keypaste.slnx")))
        {
            var parent = Path.GetDirectoryName(directory.TrimEnd(Path.DirectorySeparatorChar));
            if (string.IsNullOrEmpty(parent))
            {
                throw new InvalidOperationException(
                    $"Could not locate keypaste.slnx above '{AppContext.BaseDirectory}'. " +
                    "This test asserts on repository files and must run from inside a checkout.");
            }

            directory = parent;
        }

        return directory;
    }
}
