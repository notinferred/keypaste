using System.Globalization;
using Keypaste.Core.Agents;
using Keypaste.Core.Audit;
using Keypaste.Core.Projects;
using Keypaste.Core.Recent;
using Keypaste.Core.Recommendations;
using Keypaste.Core.Settings;

namespace Keypaste.Core.Health;

/// <summary>One of keypaste's settings files that exists, and whether it parses.</summary>
/// <param name="Name">Its file name, such as <c>app.toml</c>.</param>
/// <param name="Path">Its full path.</param>
/// <param name="Finding">What doctor says of it, or null when it parses.</param>
public sealed record SettingsReading(string Name, string Path, HealthFinding? Finding)
{
    private const string _subject = "settings";

    /// <summary>Reads each settings file under keypaste's home that exists, as the program that uses it reads it.</summary>
    /// <param name="home"><c>KEYPASTE_HOME</c>, or null for the default home.</param>
    /// <returns>One reading per file that exists, in a fixed order.</returns>
    public static IReadOnlyList<SettingsReading> ReadAll(string? home)
    {
        (string Name, string Path, Func<string, string, HealthFinding?> Check)[] files =
        [
            (KeypasteHome.SettingsFileName, KeypasteHome.SettingsPath(home), AppToml),
            (KeypasteHome.AgentsFileName, KeypasteHome.SharedAgentsPath(home), SharedAgentsToml),
            .. VaultRules(home),
            (KeypasteHome.RecentFileName, KeypasteHome.RecentPath(home), RecentToml),
            (KeypasteHome.ProjectsFileName, KeypasteHome.ProjectsPath(home), (name, path) => ProjectsJson(name, path, home)),
            (ProjectsJsonMigration.KeptFileName, ProjectsJsonMigration.KeptPath(home), KeptProjectsJson),
            (KeypasteHome.RecommendationsFileName, KeypasteHome.RecommendationsPath(home), RecommendationsJson),
            (KeypasteHome.PolicyFileName, KeypasteHome.PolicyPath(home), RetiredPolicy),
        ];

        return [.. files.Where(file => File.Exists(file.Path)).Select(file => new SettingsReading(file.Name, file.Path, file.Check(file.Name, file.Path)))];
    }

    /// <summary>What doctor says of the settings files: one line naming those that parse, and one per file that does not.</summary>
    /// <param name="files">From <see cref="ReadAll"/>.</param>
    /// <returns>The findings.</returns>
    public static IReadOnlyList<HealthFinding> Findings(IReadOnlyList<SettingsReading> files)
    {
        ArgumentNullException.ThrowIfNull(files);

        if (files.Count == 0)
        {
            return [new HealthFinding(HealthArea.Settings, _subject, HealthStatus.Ok, "no settings files yet")];
        }

        List<string> parsed = [.. files.Where(file => file.Finding is null).Select(file => file.Name)];
        List<HealthFinding> findings = [.. files.Select(file => file.Finding).OfType<HealthFinding>()];

        if (parsed.Count > 0)
        {
            var says = HealthCheck.Joined(parsed) + (parsed.Count == 1 ? " parses" : " parse");
            findings.Insert(0, new HealthFinding(HealthArea.Settings, _subject, HealthStatus.Ok, says));
        }

        return findings;
    }

    private static HealthFinding? AppToml(string name, string path)
    {
        if (AppSettings.TryLoad(path, out _, out var problem))
        {
            return null;
        }

        var fix = LineOf(problem) is { } line
            ? $"fix {line}, or delete it and run `keypaste use <path>`; deleting also resets the app's preferences, and how long the agent log is kept goes back to one year"
            : "fix or delete it, then run `keypaste use <path>`; deleting also resets the app's preferences, and how long the agent log is kept goes back to one year";

        return Unparsed(name, problem, path, fix);
    }

    /// <summary>Each vault's rules in the home, by name.</summary>
    private static IEnumerable<(string Name, string Path, Func<string, string, HealthFinding?> Check)> VaultRules(string? home)
    {
        var directory = KeypasteHome.AgentsDirectory(home);
        string[] files;

        try
        {
            files = Directory.Exists(directory) ? Directory.GetFiles(directory, "*.toml") : [];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            files = [];
        }

        return files
            .Order(StringComparer.Ordinal)
            .Select(path => (
                $"{KeypasteHome.AgentsDirectoryName}/{System.IO.Path.GetFileName(path)}",
                path,
                (Func<string, string, HealthFinding?>)((name, file) => AgentsToml(name, file, home))));
    }

    /// <summary>The home's earlier shared rules, which move to the vault whose key sealed them at its next unlock, so only one that does not parse is worth a line.</summary>
    private static HealthFinding? SharedAgentsToml(string name, string path)
    {
        if (new AgentRulesFile(path, KeypasteHome.HomeIdPath(System.IO.Path.GetDirectoryName(path))).TryRead(out _, out var problem))
        {
            return null;
        }

        var said = problem.StartsWith(path + ": ", StringComparison.Ordinal) ? problem[(path.Length + 2)..] : problem;
        return Unparsed(name, $"{said}; no vault takes its rules, so every vault asks about every value", path, "delete it; each vault keeps its own rules now");
    }

    private static HealthFinding? AgentsToml(string name, string path, string? home)
    {
        if (new AgentRulesFile(path, KeypasteHome.HomeIdPath(home)).TryRead(out _, out var problem))
        {
            return null;
        }

        var said = problem.StartsWith(path + ": ", StringComparison.Ordinal) ? problem[(path.Length + 2)..] : problem;
        var place = LineOf(said) is { } line ? $"{line} of {path}" : path;
        return Unparsed(name, $"{said}; agents are refused until it is fixed", path, $"fix {place}, or delete it to ask about every value again");
    }

    private static HealthFinding? RecentToml(string name, string path) =>
        RecentVaults.TryLoad(path, out _, out var problem)
            ? null
            : Unparsed(name, problem, path, "delete it; the app forgets only its list of recent vaults");

    /// <summary>Release 1.0.0's folder links, which the app moves at each vault's unlock: a note while any wait.</summary>
    private static HealthFinding ProjectsJson(string name, string path, string? home)
    {
        if (ProjectsJsonMigration.Unmoved(home) is not { } waiting)
        {
            return Unparsed(name, "could not be read, so its folder links can't move to sealed files", path, "fix it, or run `keypaste project use <project>` in each folder and delete it");
        }

        var vaults = HealthCheck.Joined([.. waiting.Select(link => System.IO.Path.GetFileNameWithoutExtension(link.Vault)).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)]);
        var says = waiting.Count == 0
            ? "1.0.0's folder links; none is left to move"
            : string.Create(CultureInfo.InvariantCulture, $"1.0.0's folder links: {waiting.Count} wait for {vaults} to be unlocked in the keypaste app, which seals each folder's .env.keypaste unless that vault's move already finished, after which it never reads this file");
        return new HealthFinding(HealthArea.Settings, name, HealthStatus.Note, says) { Where = path };
    }

    private static HealthFinding KeptProjectsJson(string name, string path) =>
        new(HealthArea.Settings, name, HealthStatus.Note, $"1.0.0's folder links, kept unused. To go back to 1.0.0, rename it to projects.json and each folder's {ProjectsJsonMigration.KeptEnvFileName} back to {EnvReferenceFile.FileName}, and remove the .env.keypaste files that hold only a project line and seal; delete it once you won't go back") { Where = path };

    private static HealthFinding? RecommendationsJson(string name, string path) =>
        RecommendationDismissals.TryLoad(path, out _)
            ? null
            : Unparsed(name, "could not be read", path, "delete it; recommendations you dismissed show again");

    private static HealthFinding? RetiredPolicy(string name, string path) =>
        new(HealthArea.Settings, name, HealthStatus.Note, "keypaste no longer reads it; each vault's agent rules are kept in agents/") { Where = path };

    private static HealthFinding Unparsed(string name, string says, string path, string fix) =>
        new(HealthArea.Settings, name, HealthStatus.Fix, says) { Where = path, Fix = fix };

    // The "line N" a parser's problem starts with, or null when it names no line.
    private static string? LineOf(string problem)
    {
        const string Prefix = "line ";
        var colon = problem.IndexOf(':', StringComparison.Ordinal);

        return colon > Prefix.Length
            && problem.StartsWith(Prefix, StringComparison.Ordinal)
            && int.TryParse(problem.AsSpan(Prefix.Length, colon - Prefix.Length), NumberStyles.None, CultureInfo.InvariantCulture, out _)
            ? problem[..colon]
            : null;
    }
}
