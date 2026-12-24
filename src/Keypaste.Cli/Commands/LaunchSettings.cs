using System.Text.Json;
using Keypaste.Core;

namespace Keypaste.Cli.Commands;

/// <summary>Finds the variables <c>dotnet run</c> takes from a project's launch profile in place of the ones it was started with.</summary>
/// <remarks>Read only to warn: the file's values are never shown, and one that cannot be read says nothing.</remarks>
internal static class LaunchSettings
{
    private const long _largest = 1024 * 1024;

    /// <summary>The names of a set that the launch profile <c>dotnet run</c> picks sets too.</summary>
    /// <param name="command">The command about to start.</param>
    /// <param name="variables">The set it is started with.</param>
    /// <param name="directory">Where it starts.</param>
    /// <returns>The names, none for any other command.</returns>
    internal static IReadOnlyList<string> Overridden(IReadOnlyList<string> command, IReadOnlyList<EnvVariable> variables, string directory)
    {
        var dotnet = Path.GetFileNameWithoutExtension(command[0].Replace('\\', '/'));

        if (!string.Equals(dotnet, "dotnet", StringComparison.OrdinalIgnoreCase)
            || !(command.Contains("run", StringComparer.Ordinal) || command.Contains("watch", StringComparer.Ordinal))
            || command.Contains("--no-launch-profile", StringComparer.Ordinal))
        {
            return [];
        }

        try
        {
            var file = new FileInfo(Path.Combine(ProjectFolder(command, directory), "Properties", "launchSettings.json"));

            if (!file.Exists || file.Length > _largest)
            {
                return [];
            }

            using var settings = JsonDocument.Parse(
                File.ReadAllText(file.FullName),
                new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });

            // With no profile named, dotnet run takes the first that starts the project itself.
            var chosen = After(command, "--launch-profile") ?? After(command, "-lp");
            var profile = settings.RootElement.GetProperty("profiles").EnumerateObject()
                .Where(named => chosen is null
                    ? named.Value.TryGetProperty("commandName", out var kind) && kind.GetString() is "Project"
                    : string.Equals(named.Name, chosen, StringComparison.OrdinalIgnoreCase))
                .Select(named => named.Value)
                .FirstOrDefault();

            return profile.ValueKind == JsonValueKind.Object && profile.TryGetProperty("environmentVariables", out var sets)
                ? [.. sets.EnumerateObject().Select(set => set.Name).Where(name => variables.Any(variable => Core.Launch.EnvironmentMerge.Comparer.Equals(variable.Key, name)))]
                : [];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException or KeyNotFoundException or ArgumentException)
        {
            return [];
        }
    }

    private static string ProjectFolder(IReadOnlyList<string> command, string directory)
    {
        var project = Path.GetFullPath(After(command, "--project") ?? ".", directory);
        return Path.GetExtension(project).EndsWith("proj", StringComparison.OrdinalIgnoreCase) ? Path.GetDirectoryName(project)! : project;
    }

    private static string? After(IReadOnlyList<string> command, string option) =>
        command.SkipWhile(word => word != option).Skip(1).FirstOrDefault();
}
