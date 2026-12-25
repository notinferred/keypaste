using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Keypaste.Core.Projects;

/// <summary>The programs a folder's own files say read its <c>.env</c>. The files are only read; nothing in the folder is run.</summary>
/// <param name="Reader">The one form they all take, or <see cref="KeptEnvReader.Any"/> when they disagree, there are none, or one isn't known.</param>
/// <param name="Names">What they are, or none with <see cref="KeptEnvReader.Any"/>.</param>
/// <remarks>
/// Only programs and versions seen to read these forms count (<c>EnvReadersTests</c>). Anything else that may read the file, such as
/// another language's project, makes the answer <see cref="KeptEnvReader.Any"/>: a Laravel app has Vite too, and PHP reads its <c>.env</c>.
/// </remarks>
internal sealed partial record FolderReaders(KeptEnvReader Reader, IReadOnlyList<string> Names)
{
    private const long _largest = 4 * 1024 * 1024;

    private static readonly FolderReaders _none = new(KeptEnvReader.Any, []);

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
        List<(string Name, KeptEnvReader Reader)?> found = [];

        try
        {
            if (_unknownFiles.Any(pattern => Directory.EnumerateFileSystemEntries(folder, pattern).Any())
                || _commandFiles.Any(name => Text(folder, name).Contains(".env", StringComparison.Ordinal)))
            {
                return _none;
            }

            found.AddRange(OfPackages(folder));
            found.AddRange(OfPython(folder));
            found.AddRange(OfGems(Text(folder, "Gemfile")));
            found.AddRange(OfModules(Text(folder, "go.mod")));

            if (_composeFiles.Any(name => File.Exists(Path.Combine(folder, name))))
            {
                found.Add(("Docker Compose", KeptEnvReader.Literal));
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException)
        {
            return _none;
        }

        var kinds = found.Select(each => each?.Reader ?? KeptEnvReader.Any).ToHashSet();
        var reader = kinds switch
        {
            { Count: 1 } => kinds.Single(),
            { Count: 2 } when kinds.SetEquals([KeptEnvReader.Literal, KeptEnvReader.Python]) => KeptEnvReader.LiteralAndPython,
            _ => KeptEnvReader.Any,
        };

        return reader == KeptEnvReader.Any ? _none : new FolderReaders(reader, [.. found.Select(each => each!.Value.Name).Distinct(StringComparer.Ordinal)]);
    }

    // A null is a reader keypaste hasn't seen.
    private static IEnumerable<(string Name, KeptEnvReader Reader)?> OfPackages(string folder)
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
                yield return Major(folder, name, range) is { } major && major >= known.Oldest && major <= known.Newest ? (known.Name, known.Reader) : null;
            }
            else if (_unknownPackages.Contains(name) || name.Contains("dotenv", StringComparison.OrdinalIgnoreCase))
            {
                yield return null;
            }
        }

        foreach (var (_, script) in Pairs(package.RootElement, "scripts").Where(script => ReadsEnv().IsMatch(script.Value)))
        {
            yield return NodeEnvFile().IsMatch(script) ? ("node --env-file", KeptEnvReader.Literal) : null;
        }
    }

    private static IEnumerable<(string Name, KeptEnvReader Reader)?> OfPython(string folder)
    {
        foreach (var text in Directory.EnumerateFiles(folder, "requirements*.txt").Append(Path.Combine(folder, "pyproject.toml")).Select(file => Text(folder, Path.GetFileName(file))))
        {
            if (UnknownPython().IsMatch(text))
            {
                yield return null;
            }
            else if (PythonDotenv().IsMatch(text))
            {
                yield return ("python-dotenv", KeptEnvReader.Python);
            }
        }
    }

    private static IEnumerable<(string Name, KeptEnvReader Reader)?> OfGems(string text)
    {
        foreach (Match gem in EnvGem().Matches(text))
        {
            yield return gem.Groups["name"].Value is "dotenv" or "dotenv-rails" ? ("Ruby's dotenv", KeptEnvReader.Literal) : null;
        }
    }

    private static IEnumerable<(string Name, KeptEnvReader Reader)?> OfModules(string text)
    {
        if (text.Contains("github.com/joho/godotenv ", StringComparison.Ordinal))
        {
            yield return ("godotenv", KeptEnvReader.Literal);
        }

        if (text.Contains("github.com/spf13/viper ", StringComparison.Ordinal) || text.Contains("/gotenv ", StringComparison.Ordinal))
        {
            yield return null;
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
        var file = new FileInfo(Path.Combine(folder, name));
        return !file.Exists ? string.Empty : file.Length <= _largest ? File.ReadAllText(file.FullName) : throw new IOException($"{name} is too large to be a project's own");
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
}
