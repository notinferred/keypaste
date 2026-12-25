using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Keypaste.Core.Projects;

/// <summary>The programs a folder's own files say read its <c>.env</c>. The files are only read; nothing in the folder is run.</summary>
/// <param name="Reader">The one form they all take, or <see cref="KeptEnvReader.Any"/> when they disagree, there are none, or one isn't known.</param>
/// <param name="Suggested">The one form the known ones take, where <paramref name="Reader"/> can't be relied on, for the person to confirm.</param>
/// <param name="Names">The known ones.</param>
/// <remarks>
/// Only programs and versions seen to read these forms count (<c>EnvReadersTests</c>). Anything else that may read the file, such as
/// another language's project, makes the answer <see cref="KeptEnvReader.Any"/>: a Laravel app has Vite too, and PHP reads its <c>.env</c>.
/// </remarks>
internal sealed partial record FolderReaders(KeptEnvReader Reader, KeptEnvReader Suggested, IReadOnlyList<string> Names)
{
    private const long _largest = 4 * 1024 * 1024;

    private static readonly FolderReaders _none = new(KeptEnvReader.Any, KeptEnvReader.Any, []);

    private static readonly Found _unknown = new(null, KeptEnvReader.Any, IsSeen: false);

    /// <summary>Files of projects and tools whose reading of a <c>.env</c> keypaste hasn't seen.</summary>
    private static readonly string[] _unknownFiles =
    [
        "composer.json", "Cargo.toml", "bun.lock", "bun.lockb", "bunfig.toml", "deno.json", "deno.jsonc", "mix.exs", "pom.xml", "build.gradle",
        "build.gradle.kts", "pubspec.yaml", "Package.swift", "Pipfile", "Procfile", ".envrc", "*.csproj", "*.fsproj", "*.vbproj", "*.sln", "*.slnx",
    ];

    /// <summary>Files that hold commands, which may read a <c>.env</c> their own way.</summary>
    private static readonly string[] _commandFiles = ["Makefile", "makefile", "GNUmakefile", "justfile", "Justfile", "Taskfile.yml", "Taskfile.yaml"];

    private static readonly string[] _composeFiles = ["compose.yaml", "compose.yml", "docker-compose.yaml", "docker-compose.yml"];

    /// <summary>JavaScript packages seen to read these forms, with the oldest and newest major version seen.</summary>
    private static readonly Dictionary<string, (string Name, KeptEnvReader Reader, int Oldest, int Newest)> _packages = new(StringComparer.Ordinal)
    {
        ["vite"] = ("Vite", KeptEnvReader.Expanding, 4, 8),
        ["next"] = ("Next.js", KeptEnvReader.Expanding, 14, 16),
        ["dotenv-expand"] = ("dotenv-expand", KeptEnvReader.Expanding, 10, 13),
        ["dotenv"] = ("dotenv", KeptEnvReader.Literal, 15, 18),
    };

    /// <summary>JavaScript packages that read a <c>.env</c> in a way keypaste hasn't seen, besides any with dotenv in its name.</summary>
    private static readonly HashSet<string> _unknownPackages = new(StringComparer.Ordinal)
    {
        "nuxt", "astro", "expo", "gatsby", "react-scripts", "react-native-config", "@vue/cli-service", "@rsbuild/core", "parcel", "@nestjs/config", "env-cmd",
        "prisma", "wrangler", "vercel", "netlify-cli", "firebase-tools", "supabase", "@types/bun", "bun-types",
    };

    /// <summary>Looks at the files in the folder itself, not in the ones above or below it.</summary>
    /// <param name="folder">The folder.</param>
    /// <returns>What was found.</returns>
    internal static FolderReaders Of(string folder)
    {
        List<Found> found = [];

        try
        {
            if (_unknownFiles.Any(pattern => Directory.EnumerateFileSystemEntries(folder, pattern).Any())
                || _commandFiles.Any(name => Text(folder, name).Contains(".env", StringComparison.Ordinal)))
            {
                found.Add(_unknown);
            }

            found.AddRange(OfPackages(folder));
            found.AddRange(OfPython(folder));
            found.AddRange(OfGems(Text(folder, "Gemfile")));
            found.AddRange(OfModules(Text(folder, "go.mod")));

            if (_composeFiles.Any(name => File.Exists(Path.Combine(folder, name))))
            {
                found.Add(new Found("Docker Compose", KeptEnvReader.Literal));
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException)
        {
            return _none;
        }

        var known = found.Where(each => each.Name is not null).ToList();
        var kinds = known.Select(each => each.Reader).ToHashSet();
        var agreed = kinds switch
        {
            { Count: 1 } => kinds.Single(),
            { Count: 2 } when kinds.SetEquals([KeptEnvReader.Literal, KeptEnvReader.Python]) => KeptEnvReader.LiteralAndPython,
            _ => KeptEnvReader.Any,
        };

        return new FolderReaders(found.TrueForAll(each => each.IsSeen) ? agreed : KeptEnvReader.Any, agreed, [.. known.Select(each => each.Name!).Distinct(StringComparer.Ordinal)]);
    }

    private static IEnumerable<Found> OfPackages(string folder)
    {
        if (Text(folder, "package.json") is not { Length: > 0 } text)
        {
            yield break;
        }

        using var package = JsonDocument.Parse(text);

        foreach (var (name, range) in Pairs(package.RootElement, "dependencies").Concat(Pairs(package.RootElement, "devDependencies")).Concat(Pairs(package.RootElement, "optionalDependencies")))
        {
            if (_packages.TryGetValue(name, out var known))
            {
                yield return Major(folder, name, range) is { } major && major >= known.Oldest && major <= known.Newest
                    ? new Found(known.Name, known.Reader) : new Found(known.Name, known.Reader, IsSeen: false);
            }
            else if (_unknownPackages.Contains(name) || name.Contains("dotenv", StringComparison.OrdinalIgnoreCase))
            {
                yield return _unknown;
            }
        }

        foreach (var (_, script) in Pairs(package.RootElement, "scripts").Where(script => ReadsEnv().IsMatch(script.Value)))
        {
            yield return NodeEnvFile().IsMatch(script) ? new Found("node --env-file", KeptEnvReader.Literal) : _unknown;
        }
    }

    private static IEnumerable<Found> OfPython(string folder)
    {
        foreach (var text in Directory.EnumerateFiles(folder, "requirements*.txt").Append(Path.Combine(folder, "pyproject.toml")).Select(file => Text(folder, Path.GetFileName(file))))
        {
            if (UnknownPython().IsMatch(text))
            {
                yield return _unknown;
            }
            else if (PythonDotenv().IsMatch(text))
            {
                yield return new Found("python-dotenv", KeptEnvReader.Python);
            }
        }
    }

    private static IEnumerable<Found> OfGems(string text)
    {
        foreach (Match gem in EnvGem().Matches(text))
        {
            yield return gem.Groups["name"].Value is "dotenv" or "dotenv-rails" ? new Found("Ruby's dotenv", KeptEnvReader.Literal) : _unknown;
        }
    }

    private static IEnumerable<Found> OfModules(string text)
    {
        if (text.Contains("github.com/joho/godotenv ", StringComparison.Ordinal))
        {
            yield return new Found("godotenv", KeptEnvReader.Literal);
        }

        if (text.Contains("github.com/spf13/viper ", StringComparison.Ordinal) || text.Contains("/gotenv ", StringComparison.Ordinal))
        {
            yield return _unknown;
        }
    }

    /// <summary>The major version installed, otherwise the one the range names, or null when neither says.</summary>
    private static int? Major(string folder, string package, string range)
    {
        if (Text(folder, Path.Combine("node_modules", package, "package.json")) is { Length: > 0 } text)
        {
            using var installed = JsonDocument.Parse(text);
            range = installed.RootElement.TryGetProperty("version", out var version) ? version.GetString() ?? string.Empty : string.Empty;
        }

        return OneMajor().Match(range) is { Success: true } match && int.TryParse(match.Groups["major"].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var major) ? major : null;
    }

    private static IEnumerable<(string Name, string Value)> Pairs(JsonElement package, string section) =>
        package.TryGetProperty(section, out var pairs) && pairs.ValueKind == JsonValueKind.Object
            ? pairs.EnumerateObject().Select(pair => (pair.Name, pair.Value.ValueKind == JsonValueKind.String ? pair.Value.GetString()! : string.Empty)) : [];

    /// <summary>A file's text, or empty when there is none.</summary>
    private static string Text(string folder, string name)
    {
        var problem = KeptEnvDisk.Read(PathIdentity.Canonical(Path.Combine(folder, name)), out var bytes, _largest);
        return problem == KeptEnvDiskProblem.None ? Encoding.UTF8.GetString(bytes ?? []) : throw new IOException($"{name} can't be read");
    }

    // An exact version, or a range that stays within one major version.
    [GeneratedRegex(@"^[\^~=v]?(?<major>[0-9]{1,4})(\.[0-9x*]+){0,2}(-[0-9A-Za-z.-]+)?$", RegexOptions.CultureInvariant)]
    private static partial Regex OneMajor();

    [GeneratedRegex(@"^\s*(\w+=\S+\s+)*node\s(?!.*(&&|\|\||;)).*--env-file(-if-exists)?[= ]", RegexOptions.CultureInvariant)]
    private static partial Regex NodeEnvFile();

    // --env-file of any program, or a shell's source.
    [GeneratedRegex(@"--env-file|(^|[\s;&(])(source|\.)\s+\S*\.env", RegexOptions.CultureInvariant)]
    private static partial Regex ReadsEnv();

    [GeneratedRegex(@"\bpython[-_.]dotenv\b", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex PythonDotenv();

    [GeneratedRegex(@"\b(django[-_.]environ|django[-_.]dotenv|python[-_.]decouple|environs|dynaconf|pydantic[-_.]settings|(uvicorn|fastapi)\[)", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex UnknownPython();

    [GeneratedRegex(@"^\s*gem\s*\(?\s*['""](?<name>[\w-]*dotenv[\w-]*|foreman|overmind|figaro)['""]", RegexOptions.CultureInvariant | RegexOptions.Multiline)]
    private static partial Regex EnvGem();

    /// <summary>One program that may read the file: its name where it is known, the form it takes, and whether that version was seen to.</summary>
    private sealed record Found(string? Name, KeptEnvReader Reader, bool IsSeen = true);
}
