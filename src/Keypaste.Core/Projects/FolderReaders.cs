using System.Text.Json;
using System.Text.RegularExpressions;

namespace Keypaste.Core.Projects;

/// <summary>
/// The programs a folder's own files suggest read its <c>.env</c>, for the person to confirm: a script elsewhere or a project below may
/// read it another way, which no look at the folder rules out. The files are only read; nothing in the folder is run.
/// </summary>
internal static partial class FolderReaders
{
    private const long _largest = 4 * 1024 * 1024;

    private static readonly string[] _composeFiles = ["compose.yaml", "compose.yml", "docker-compose.yaml", "docker-compose.yml"];

    /// <summary>JavaScript packages seen to read these forms (<c>EnvReadersTests</c>).</summary>
    private static readonly Dictionary<string, KeptEnvSuggestion> _packages = new(StringComparer.Ordinal)
    {
        ["vite"] = new(KeptEnvReader.Expanding, ["Vite"]),
        ["next"] = new(KeptEnvReader.Expanding, ["Next.js"]),
        ["dotenv-expand"] = new(KeptEnvReader.Expanding, ["dotenv-expand"]),
        ["dotenv"] = new(KeptEnvReader.Literal, ["dotenv"]),
    };

    /// <summary>Looks at the files in the folder itself, not in the ones above or below it.</summary>
    /// <param name="folder">The folder.</param>
    /// <returns>The one form all it found take and their names, or null when they disagree or there are none.</returns>
    internal static KeptEnvSuggestion? Of(string folder)
    {
        List<KeptEnvSuggestion> found;

        try
        {
            found = [.. Found(folder)];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException)
        {
            return null;
        }

        var kinds = found.Select(each => each.Reader).ToHashSet();
        var agreed = kinds.Count == 1 ? kinds.Single()
            : kinds.SetEquals([KeptEnvReader.Literal, KeptEnvReader.Python]) ? KeptEnvReader.LiteralAndPython
            : KeptEnvReader.Any;
        return agreed == KeptEnvReader.Any ? null : new KeptEnvSuggestion(agreed, [.. found.SelectMany(each => each.Readers).Distinct(StringComparer.Ordinal)]);
    }

    private static IEnumerable<KeptEnvSuggestion> Found(string folder)
    {
        if (Text(folder, "package.json") is { Length: > 0 } text)
        {
            using var package = JsonDocument.Parse(text);

            foreach (var (name, _) in Pairs(package.RootElement, "dependencies").Concat(Pairs(package.RootElement, "devDependencies")))
            {
                if (_packages.TryGetValue(name, out var known))
                {
                    yield return known;
                }
            }

            if (Pairs(package.RootElement, "scripts").Any(script => NodeEnvFile().IsMatch(script.Value)))
            {
                yield return new(KeptEnvReader.Literal, ["node --env-file"]);
            }
        }

        if (Directory.EnumerateFiles(folder, "requirements*.txt").Select(file => Path.GetFileName(file)).Append("pyproject.toml").Any(name => PythonDotenv().IsMatch(Text(folder, name))))
        {
            yield return new(KeptEnvReader.Python, ["python-dotenv"]);
        }

        if (DotenvGem().IsMatch(Text(folder, "Gemfile")))
        {
            yield return new(KeptEnvReader.Literal, ["Ruby's dotenv"]);
        }

        if (Text(folder, "go.mod").Contains("github.com/joho/godotenv ", StringComparison.Ordinal))
        {
            yield return new(KeptEnvReader.Literal, ["godotenv"]);
        }

        if (_composeFiles.Any(name => File.Exists(Path.Combine(folder, name))))
        {
            yield return new(KeptEnvReader.Literal, ["Docker Compose"]);
        }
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

    [GeneratedRegex(@"\bnode\s.*--env-file(-if-exists)?[= ]", RegexOptions.CultureInvariant)]
    private static partial Regex NodeEnvFile();

    [GeneratedRegex(@"\bpython[-_.]dotenv\b", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex PythonDotenv();

    [GeneratedRegex(@"^\s*gem\s*\(?\s*['""]dotenv(-rails)?['""]", RegexOptions.CultureInvariant | RegexOptions.Multiline)]
    private static partial Regex DotenvGem();
}
