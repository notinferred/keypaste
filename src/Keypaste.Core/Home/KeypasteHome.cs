
namespace Keypaste.Core.Home;

/// <summary>Where keypaste keeps the state that belongs to a machine rather than to a vault.</summary>
/// <remarks>Deliberately not beside the vault.</remarks>
public static class KeypasteHome
{
    /// <summary>The variable that overrides the location, mostly so tests need no home directory.</summary>
    public const string EnvironmentVariable = "KEYPASTE_HOME";

    /// <summary>The directory keypaste keeps under the user's profile.</summary>
    public const string DirectoryName = ".keypaste";

    /// <summary>The audit log's file name.</summary>
    public const string AuditFileName = "audit.jsonl";

    /// <summary>The retired policy file's name, which keypaste no longer reads.</summary>
    public const string PolicyFileName = "policy.toml";

    /// <summary>The desktop app's list of vaults it has opened on this machine.</summary>
    public const string RecentFileName = "recent.toml";

    /// <summary>The desktop app's settings, and the vault agents and the CLI use without <c>--vault</c>.</summary>
    public const string SettingsFileName = "app.toml";

    /// <summary>The empty file marking that this user's one chance to add Open at login automatically is past.</summary>
    public const string LoginDefaultFileName = "open-at-login";

    /// <summary>The browsers keypaste set up for its extension and those the person turned off.</summary>
    public const string BrowserHostsFileName = "browser-hosts.toml";

    /// <summary>The mark a finished uninstall leaves, so no request starts keypaste until the person opens it (<c>Install.UninstalledMark</c>).</summary>
    public const string UninstalledFileName = "uninstalled";

    /// <summary>Resolves keypaste's home directory. The directory is not created.</summary>
    /// <remarks>
    /// <see cref="Environment.SpecialFolder.UserProfile"/> rather than <c>ApplicationData</c> because
    /// it is one path on all three operating systems, which keeps the documentation and the
    /// troubleshooting steps identical everywhere. An empty variable counts as unset, like
    /// <c>KEYPASTE_VAULT</c>.
    /// </remarks>
    public static string Resolve(string? fromEnvironment)
    {
        if (!string.IsNullOrEmpty(fromEnvironment))
        {
            return Path.GetFullPath(fromEnvironment);
        }

        var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        return Path.GetFullPath(Path.Combine(profile, DirectoryName));
    }

    /// <summary>What a command says of a vault no app has open that it can see: with the variable set, an app opened without it uses another home, and may have the vault open.</summary>
    /// <param name="fromEnvironment">The variable's value.</param>
    /// <param name="claim">What the app does not have, such as <c>the vault open</c>.</param>
    /// <returns>The sentence, naming the home when the variable chose it.</returns>
    public static string NoApp(string? fromEnvironment, string claim) =>
        Using(fromEnvironment) is { } home ? $"no keypaste app {home} has {claim}" : $"the keypaste app does not have {claim}";

    /// <summary>Which home a command looked in, when the variable chose it.</summary>
    /// <param name="fromEnvironment">The variable's value.</param>
    /// <returns>Such as <c>using KEYPASTE_HOME=/tmp/home</c>, or null when the variable is unset or empty.</returns>
    public static string? Using(string? fromEnvironment) =>
        string.IsNullOrEmpty(fromEnvironment) ? null : $"using {EnvironmentVariable}={DisplayTextSanitizer.Sanitize(Resolve(fromEnvironment), 1024).Text}";

    /// <summary>Resolves the audit log's path. The file is not created.</summary>
    public static string AuditPath(string? fromEnvironment) =>
        Path.Combine(Resolve(fromEnvironment), AuditFileName);

    /// <summary>Resolves where the retired policy file was kept, so doctor can say it is no longer read.</summary>
    /// <remarks>Agents' rules are kept in <see cref="AgentsDirectory"/> now.</remarks>
    public static string PolicyPath(string? fromEnvironment) =>
        Path.Combine(Resolve(fromEnvironment), PolicyFileName);

    /// <summary>Resolves the recent-vaults list. The file is not created.</summary>
    /// <remarks>
    /// keypaste writes this one: it is a convenience keypaste maintains rather than an authorization,
    /// and deleting it loses only a shortcut.
    /// </remarks>
    public static string RecentPath(string? fromEnvironment) =>
        Path.Combine(Resolve(fromEnvironment), RecentFileName);

    /// <summary>Resolves the desktop app's settings file. The file is not created.</summary>
    /// <remarks>
    /// Nothing in it is an authorization: the idle timeout is a convenience over a default that
    /// already locks, and the chosen vault only says which vault's owner to ask.
    /// </remarks>
    public static string SettingsPath(string? fromEnvironment) =>
        Path.Combine(Resolve(fromEnvironment), SettingsFileName);

    /// <summary>Resolves the browsers keypaste set up and those turned off. The file is not created.</summary>
    /// <remarks>It names browsers and nothing else; deleting it lets keypaste set up every browser its extension is in.</remarks>
    public static string BrowserHostsPath(string? fromEnvironment) =>
        Path.Combine(Resolve(fromEnvironment), BrowserHostsFileName);

    /// <summary>The changes of old <c>.env</c> items whose notice was dismissed on this machine.</summary>
    public const string DismissedEnvChangesFileName = "dismissed-env-changes.txt";

    /// <summary>Resolves the dismissed changes of old <c>.env</c> items. The file is not created.</summary>
    /// <remarks>It holds random identifiers alone, one a line.</remarks>
    public static string DismissedEnvChangesPath(string? fromEnvironment) =>
        Path.Combine(Resolve(fromEnvironment), DismissedEnvChangesFileName);

    /// <summary>Which environment of each project was last in view on this machine.</summary>
    public const string ProjectsInViewFileName = "projects-in-view.txt";

    /// <summary>Resolves what was last in view of each project. The file is not created.</summary>
    /// <remarks>It holds random identifiers alone, a project's and its environment's on each line.</remarks>
    public static string ProjectsInViewPath(string? fromEnvironment) =>
        Path.Combine(Resolve(fromEnvironment), ProjectsInViewFileName);

    /// <summary>The recommendations dismissed on this machine.</summary>
    public const string RecommendationsFileName = "recommendations.json";

    /// <summary>Resolves the dismissed recommendations. The file is not created.</summary>
    /// <remarks>It names vaults, entries and keys by identifier and never holds a title or a value.</remarks>
    public static string RecommendationsPath(string? fromEnvironment) =>
        Path.Combine(Resolve(fromEnvironment), RecommendationsFileName);

    /// <summary>The desktop app's crash reports waiting to be sent.</summary>
    public const string CrashReportsDirectoryName = "crash-reports";

    /// <summary>Resolves the folder of crash reports waiting to be sent. The folder is not created.</summary>
    /// <remarks>
    /// It holds only what <see cref="CrashReports.CrashScrubber"/> wrote and the run marker, which names the version and
    /// when the run started, never a name, path or value.
    /// </remarks>
    public static string CrashReportsPath(string? fromEnvironment) =>
        Path.Combine(Resolve(fromEnvironment), CrashReportsDirectoryName);

    /// <summary>The one file every vault's agent rules were kept in before each vault kept its own.</summary>
    public const string AgentsFileName = "agents.toml";

    /// <summary>The folder of each vault's agent rules, one file per vault.</summary>
    public const string AgentsDirectoryName = "agents";

    /// <summary>Resolves a vault's agent rules: what every agent's request to that vault is decided by, and each known agent's run switch. The file is not created.</summary>
    /// <remarks>Not <c>app.toml</c>, which holds the desktop's preferences.</remarks>
    public static string AgentsPath(string? fromEnvironment, VaultIdentity vault)
    {
        ArgumentNullException.ThrowIfNull(vault);

        return Path.Combine(Resolve(fromEnvironment), AgentsDirectoryName, vault.Key + ".toml");
    }

    /// <summary>Resolves the folder of each vault's agent rules. The folder is not created.</summary>
    public static string AgentsDirectory(string? fromEnvironment) =>
        Path.Combine(Resolve(fromEnvironment), AgentsDirectoryName);

    /// <summary>Resolves the one <c>agents.toml</c> every vault shared before, whose rules move to the vault whose key sealed them. The file is not created.</summary>
    public static string SharedAgentsPath(string? fromEnvironment) =>
        Path.Combine(Resolve(fromEnvironment), AgentsFileName);

    /// <summary>The folder of the save count of the copy of each vault this home last opened or saved, one file per vault.</summary>
    public const string SaveCountsDirectoryName = "save-counts";

    /// <summary>Resolves where this home remembers a vault's save count. The file is not created.</summary>
    /// <remarks>It holds one number and is named by the vault's identity, never its path.</remarks>
    public static string SaveCountPath(string? fromEnvironment, VaultIdentity vault)
    {
        ArgumentNullException.ThrowIfNull(vault);

        return Path.Combine(Resolve(fromEnvironment), SaveCountsDirectoryName, vault.Key);
    }

    /// <summary>The folder of each vault's saved website icons, one encrypted file per vault.</summary>
    public const string SiteIconsDirectoryName = "site-icons";

    /// <summary>Resolves the folder of each vault's saved website icons. The folder is not created.</summary>
    public static string SiteIconsDirectory(string? fromEnvironment) =>
        Path.Combine(Resolve(fromEnvironment), SiteIconsDirectoryName);

    /// <summary>Resolves a vault's saved website icons (<see cref="SiteIcons.SavedSiteIcons"/>). The file is not created.</summary>
    /// <remarks>It is encrypted under a key the vault holds and named by the vault's identity, never its path or a website.</remarks>
    public static string SiteIconsPath(string? fromEnvironment, VaultIdentity vault)
    {
        ArgumentNullException.ThrowIfNull(vault);

        return Path.Combine(SiteIconsDirectory(fromEnvironment), vault.Key);
    }

    /// <summary>The folder of each vault's allowed project folders, one file per vault.</summary>
    public const string FoldersDirectoryName = "folders";

    /// <summary>The folder of each vault's marks of the <c>.env</c> files it keeps up to date, one file per vault.</summary>
    public const string EnvFilesDirectoryName = "env-files";

    /// <summary>Resolves the marks that tell a change by hand to a <c>.env</c> this home keeps from a vault, which hold no value. The file is not created.</summary>
    public static string EnvFilesPath(string? fromEnvironment, VaultIdentity vault)
    {
        ArgumentNullException.ThrowIfNull(vault);

        return Path.Combine(Resolve(fromEnvironment), EnvFilesDirectoryName, vault.Key + ".json");
    }

    /// <summary>The keypaste account this computer is signed in to, which makes links on keypaste.com.</summary>
    public const string AccountFileName = "account.json";

    /// <summary>Resolves the keypaste account's sign-in, shared by the app and the CLI. The file is not created.</summary>
    public static string AccountPath(string? fromEnvironment) =>
        Path.Combine(Resolve(fromEnvironment), AccountFileName);

    /// <summary>The sign-ins this computer asked for and has not finished, which a sign-in link must match.</summary>
    public const string PendingSignInsFileName = "account-pending.json";

    /// <summary>Resolves the sign-ins waiting on their emailed link, shared by the app and the CLI. The file is not created.</summary>
    public static string PendingSignInsPath(string? fromEnvironment) =>
        Path.Combine(Resolve(fromEnvironment), PendingSignInsFileName);

    /// <summary>The home's random identity.</summary>
    public const string HomeIdFileName = "agents.id";

    /// <summary>Resolves this home's random identity, which every vault's sealed rules cover. The file is not created.</summary>
    public static string HomeIdPath(string? fromEnvironment) =>
        Path.Combine(Resolve(fromEnvironment), HomeIdFileName);
}
