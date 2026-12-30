using System.Globalization;
using System.Text.RegularExpressions;
using Keypaste.Core.Agents;
using Keypaste.Core.Audit;
using Keypaste.Core.Browser;
using Keypaste.Core.Home;
using Keypaste.Core.Online;
using Keypaste.Core.Ownership;
using Keypaste.Core.Updates;

namespace Keypaste.Core.Removal;

/// <summary>What removing keypaste does with a file or folder of its own in its home.</summary>
internal enum HomeEntryKind
{
    /// <summary>The activity log, which goes to the Trash unless the person keeps it.</summary>
    Log,

    /// <summary>Another lasting file, such as a setting or an agent's rules, which goes to the Trash unless the person keeps them.</summary>
    Settings,

    /// <summary>The sign-in, the saved website icons, a lock or another file only the installed app uses, which is deleted.</summary>
    Delete,

    /// <summary>A folder keypaste made, which goes only once it is empty.</summary>
    Folder,
}

/// <summary>One of keypaste's own files or folders in its home.</summary>
/// <param name="Kind">What a removal does with it.</param>
/// <param name="Path">Its path under the home, with forward slashes.</param>
internal sealed record HomeEntry(HomeEntryKind Kind, string Path);

/// <summary>
/// keypaste's home as a removal sees it: the files keypaste writes there, by their known names, and what is there that keypaste did not write.
/// </summary>
/// <remarks>
/// A name decides, spelled as keypaste spells it, never a folder: <c>KEYPASTE_HOME</c> can name a folder that holds the person's own files, and a vault, its backups or a key
/// file can sit in <c>~/.keypaste</c>. A link is never keypaste's, so neither it nor what it leads to is touched.
/// </remarks>
public sealed partial class HomeContents
{
    // Every file keypaste writes at the top of its home, which a removal looks for even when it is written after the home was read.
    private static readonly string[] _settings =
    [
        KeypasteHome.PolicyFileName,
        KeypasteHome.AgentsFileName,
        KeypasteHome.HomeIdFileName,
        KeypasteHome.SettingsFileName,
        KeypasteHome.RecentFileName,
        KeypasteHome.RecommendationsFileName,
        KeypasteHome.DismissedEnvChangesFileName,
        KeypasteHome.ProjectsInViewFileName,
        KeypasteHome.BrowserHostsFileName,
        BrowserPairings.FileName,
        NeverSaveSites.FileName,
        AgentConnections.FileName,
    ];

    // 1.0.0's list of project folders, a name another program's file can have too, so it counts only in keypaste's own folder.
    private static readonly string[] _earlier = ["projects.json", "projects.json.1.0.0"];

    private static readonly string[] _passing =
    [
        KeypasteHome.AccountFileName,
        KeypasteHome.PendingSignInsFileName,
        KeypasteHome.AuditFileName + AuditLog.LockSuffix,
        KeypasteHome.HomeIdFileName + AuditLog.LockSuffix,
        KeypasteHome.BrowserHostsFileName + AuditLog.LockSuffix,
        BrowserPairings.FileName + AuditLog.LockSuffix,
        NeverSaveSites.FileName + AuditLog.LockSuffix,
        AgentConnections.FileName + AuditLog.LockSuffix,
        KeypasteHome.AccountFileName + AuditLog.LockSuffix,
        KeypasteHome.PendingSignInsFileName + AuditLog.LockSuffix,
    ];

    private static readonly (string Folder, HomeEntryKind Kind, Regex Name)[] _folders =
    [
        (KeypasteHome.AgentsDirectoryName, HomeEntryKind.Settings, VaultToml()),
        ($"{KeypasteHome.AgentsDirectoryName}/{AgentRulesFile.AsideDirectoryName}", HomeEntryKind.Settings, OldVaultToml()),
        (KeypasteHome.FoldersDirectoryName, HomeEntryKind.Settings, VaultJson()),
        (KeypasteHome.EnvFilesDirectoryName, HomeEntryKind.Settings, VaultJson()),
        (KeypasteHome.SaveCountsDirectoryName, HomeEntryKind.Settings, VaultKey()),
        (KeypasteHome.SiteIconsDirectoryName, HomeEntryKind.Delete, VaultKey()),
        (KeypasteHome.CrashReportsDirectoryName, HomeEntryKind.Delete, CrashFile()),
        (VaultClaim.DirectoryName, HomeEntryKind.Delete, SessionFile()),
    ];

    // What the Trash shows keypaste's files as, by which of them went there; the home holds them under that name for a moment on the way.
    private const string _both = "keypaste settings and activity log";
    private const string _settingsAlone = "keypaste settings";
    private const string _logAlone = "keypaste activity log";

    private HashSet<string> _names = [];

    private HomeContents(string home, IReadOnlyList<HomeEntry> entries, IReadOnlyList<string> others, string? staysBecause)
    {
        Home = home;
        Entries = entries;
        Others = others;
        StaysBecause = staysBecause;
    }

    /// <summary>Gets whether any of the person's settings or their agents' rules are there; true when the home could not be read.</summary>
    public bool HasSettings { get; private init; } = true;

    /// <summary>Gets whether the activity log is there; true when the home could not be read.</summary>
    public bool HasLog { get; private init; } = true;

    /// <summary>Gets keypaste's home.</summary>
    public string Home { get; }

    /// <summary>Gets the names at the top of the home, or in one of keypaste's folders there, that keypaste did not write, which stay.</summary>
    public IReadOnlyList<string> Others { get; }

    /// <summary>Gets why the whole home stays, or null when keypaste's files in it can go.</summary>
    public string? StaysBecause { get; }

    /// <summary>Gets whether the home is the folder keypaste makes for itself, which goes once it is empty; a folder the person named stays.</summary>
    public bool IsOwnFolder => IsOwn(Home);

    /// <summary>Gets the name the Trash shows keypaste's files as, which nothing in the home has yet.</summary>
    internal string TrashName
    {
        get
        {
            var name = (Entries.Any(entry => entry.Kind == HomeEntryKind.Settings), Entries.Any(entry => entry.Kind == HomeEntryKind.Log)) switch
            {
                (true, false) => _settingsAlone,
                (false, true) => _logAlone,
                _ => _both,
            };
            var free = name;

            for (var number = 2; _names.Any(taken => string.Equals(taken, free, StringComparison.OrdinalIgnoreCase)); number++)
            {
                free = $"{name} {number.ToString(CultureInfo.InvariantCulture)}";
            }

            return free;
        }
    }

    /// <summary>Gets the paths of the files a removal takes that are there now, in full.</summary>
    public IReadOnlyList<string> TakenNow => [.. Entries.Where(entry => entry.Kind != HomeEntryKind.Folder).Select(entry => Path.Combine(Home, entry.Path)).Where(File.Exists)];

    /// <summary>Gets keypaste's own files in the home, then its folders, the deepest first.</summary>
    internal IReadOnlyList<HomeEntry> Entries { get; }

    /// <summary>Reads a home's names, and in a folder the person named whether its sign-in is keypaste's. Nothing is changed or followed.</summary>
    /// <param name="home">From <see cref="KeypasteHome.Resolve"/>.</param>
    /// <returns>What a removal takes and what it leaves.</returns>
    public static HomeContents Read(string home)
    {
        ArgumentException.ThrowIfNullOrEmpty(home);

        if (IsLink(home))
        {
            return new HomeContents(home, [], [], "it is a link to another folder");
        }

        if (OperatingSystem.IsWindows() && !OnFixedDrive(home))
        {
            // Windows deletes for good what it can't put in the Recycle Bin.
            return new HomeContents(home, [], [], "Windows keeps no Recycle Bin for this drive");
        }

        List<HomeEntry> files = [new HomeEntry(HomeEntryKind.Log, KeypasteHome.AuditFileName), .. _settings.Select(name => new HomeEntry(HomeEntryKind.Settings, name)), .. _passing.Select(name => new HomeEntry(HomeEntryKind.Delete, name))];
        List<HomeEntry> folders = [];
        List<string> others = [];
        HashSet<string> names = new(StringComparer.Ordinal);

        try
        {
            foreach (var entry in new DirectoryInfo(home).EnumerateFileSystemInfos())
            {
                names.Add(entry.Name);
                Sort(entry, IsOwn(home), files, folders, others);
            }
        }
        catch (DirectoryNotFoundException)
        {
            // Nothing is there yet but the mark the removal leaves.
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new HomeContents(home, [], [], "keypaste could not read it");
        }

        others.Sort(StringComparer.Ordinal);
        files.RemoveAll(file => IsAnothers(file.Path, names) || others.Contains(file.Path));
        return new HomeContents(home, [.. files.Distinct(), .. folders], others, null)
        {
            HasSettings = Holds(HomeEntryKind.Settings),
            HasLog = Holds(HomeEntryKind.Log),
            _names = names,
        };

        bool Holds(HomeEntryKind kind) => files.Exists(file => file.Kind == kind && File.Exists(Path.Combine(home, file.Path)));
    }

    /// <summary>This home with the parts the person keeps left out of what a removal takes; the sign-in and temporary files go all the same.</summary>
    /// <param name="settings">Whether their settings and agents' rules stay.</param>
    /// <param name="log">Whether the activity log stays.</param>
    /// <returns>What the removal still takes.</returns>
    public HomeContents Keeping(bool settings, bool log) =>
        new(Home, [.. Entries.Where(entry => !(settings && entry.Kind == HomeEntryKind.Settings) && !(log && entry.Kind == HomeEntryKind.Log))], Others, StaysBecause)
        {
            HasSettings = HasSettings,
            HasLog = HasLog,
            _names = _names,
        };

    private static void Sort(FileSystemInfo entry, bool own, List<HomeEntry> files, List<HomeEntry> folders, List<string> others)
    {
        var name = entry.Name;

        if (IsLink(entry))
        {
            others.Add(name);
        }
        else if (entry is DirectoryInfo folder)
        {
            if (name == Updater.StagingDirectoryName)
            {
                SortUpdates(folder, files, folders, others);
            }
            else if (Gathered().IsMatch(name))
            {
                SortGathered(folder, files, folders, others);
            }
            else if (!SortKnown(folder, name, files, folders, others))
            {
                others.Add(name);
            }
        }
        else if (own && (name == KeypasteHome.LoginDefaultFileName || Array.IndexOf(_earlier, name) >= 0))
        {
            files.Add(new HomeEntry(HomeEntryKind.Settings, name));
        }
        else if ((own && name == ".DS_Store") || (Staged().Match(name) is { Success: true } written && IsKnown(written.Groups["name"].Value)))
        {
            files.Add(new HomeEntry(HomeEntryKind.Delete, name));
        }
        else if (!IsKnown(name) || (!own && !ReadsAsKeypastes(entry)))
        {
            others.Add(name);
        }
    }

    // One of keypaste's own folders, whose files each have a name keypaste gives; false when it is no such folder.
    private static bool SortKnown(DirectoryInfo folder, string path, List<HomeEntry> files, List<HomeEntry> folders, List<string> others)
    {
        return SortKnown(folder, folder.Name, path, files, folders, others);
    }

    private static bool SortKnown(DirectoryInfo folder, string knownAs, string path, List<HomeEntry> files, List<HomeEntry> folders, List<string> others)
    {
        if (Array.Find(_folders, known => known.Folder == knownAs) is not { Folder: not null } known)
        {
            return false;
        }

        foreach (var inside in folder.EnumerateFileSystemInfos())
        {
            var ours = inside is FileInfo && !IsLink(inside);

            if (ours && known.Name.IsMatch(inside.Name))
            {
                files.Add(new HomeEntry(known.Kind, $"{path}/{inside.Name}"));
            }
            else if (ours && Staged().Match(inside.Name) is { Success: true } staged && known.Name.IsMatch(staged.Groups["name"].Value))
            {
                files.Add(new HomeEntry(HomeEntryKind.Delete, $"{path}/{inside.Name}"));
            }
            else if (inside is not DirectoryInfo nested || IsLink(nested) || !SortKnown(nested, $"{knownAs}/{nested.Name}", $"{path}/{nested.Name}", files, folders, others))
            {
                others.Add($"{path}/{inside.Name}");
            }
        }

        folders.Add(new HomeEntry(HomeEntryKind.Folder, path));
        return true;
    }

    // The updater's folder holds one folder for each release it readies, named by its version, with the package and an empty folder to work in.
    private static void SortUpdates(DirectoryInfo updates, List<HomeEntry> files, List<HomeEntry> folders, List<string> others)
    {
        foreach (var release in updates.EnumerateFileSystemInfos())
        {
            var path = $"{updates.Name}/{release.Name}";

            if (release is not DirectoryInfo folder || IsLink(release) || !Release().IsMatch(release.Name))
            {
                others.Add(path);
                continue;
            }

            foreach (var inside in folder.EnumerateFileSystemInfos())
            {
                if (inside is DirectoryInfo { Name: "work" } work && !IsLink(work))
                {
                    others.AddRange(work.EnumerateFileSystemInfos().Select(another => $"{path}/{work.Name}/{another.Name}"));
                    folders.Add(new HomeEntry(HomeEntryKind.Folder, $"{path}/{work.Name}"));
                }
                else if (inside is FileInfo && !IsLink(inside) && Package().IsMatch(inside.Name) && inside.Name.StartsWith($"keypaste-app-{folder.Name}-", StringComparison.Ordinal))
                {
                    files.Add(new HomeEntry(HomeEntryKind.Delete, $"{path}/{inside.Name}"));
                }
                else
                {
                    others.Add($"{path}/{inside.Name}");
                }
            }

            folders.Add(new HomeEntry(HomeEntryKind.Folder, path));
        }

        folders.Add(new HomeEntry(HomeEntryKind.Folder, updates.Name));
    }

    // What a removal that was cut short gathered for the Trash, or what Put Back returned from it.
    private static void SortGathered(DirectoryInfo gathered, List<HomeEntry> files, List<HomeEntry> folders, List<string> others)
    {
        foreach (var inside in gathered.EnumerateFileSystemInfos())
        {
            var path = $"{gathered.Name}/{inside.Name}";

            if (IsLink(inside))
            {
                others.Add(path);
            }
            else if (inside is DirectoryInfo folder)
            {
                if (!SortKnown(folder, path, files, folders, others))
                {
                    others.Add(path);
                }
            }
            else if (inside.Name == KeypasteHome.AuditFileName)
            {
                files.Add(new HomeEntry(HomeEntryKind.Log, path));
            }
            else if (inside.Name == KeypasteHome.LoginDefaultFileName || Array.IndexOf(_settings, inside.Name) >= 0 || Array.IndexOf(_earlier, inside.Name) >= 0)
            {
                files.Add(new HomeEntry(HomeEntryKind.Settings, path));
            }
            else
            {
                others.Add(path);
            }
        }

        folders.Add(new HomeEntry(HomeEntryKind.Folder, gathered.Name));
    }

    // Another program can have a file under the sign-in's name, and what is deleted can't be put back.
    private static bool ReadsAsKeypastes(FileSystemInfo file) => file.Name switch
    {
        KeypasteHome.AccountFileName => new AccountStore(Path.GetDirectoryName(file.FullName)!).ReadAsIs() is not null,
        KeypasteHome.PendingSignInsFileName => new PendingSignIns(Path.GetDirectoryName(file.FullName)!, TimeProvider.System).HoldsAny,
        _ => true,
    };

    // On a disk that ignores case, the person's file under another case of a known name is what that name finds.
    private static bool IsAnothers(string path, HashSet<string> names)
    {
        var top = path.Split('/')[0];
        return !names.Contains(top) && names.Any(name => string.Equals(name, top, StringComparison.OrdinalIgnoreCase));
    }

    internal static bool IsLink(FileSystemInfo entry) => entry.LinkTarget is not null || entry.Attributes.HasFlag(FileAttributes.ReparsePoint);

    private static bool IsKnown(string name) =>
        name == KeypasteHome.AuditFileName || Array.IndexOf(_settings, name) >= 0 || Array.IndexOf(_passing, name) >= 0 || name == KeypasteHome.UninstalledFileName;

    private static bool IsOwn(string home) => string.Equals(Path.GetFileName(Path.TrimEndingDirectorySeparator(home)), KeypasteHome.DirectoryName, StringComparison.Ordinal);

    private static bool IsLink(string home)
    {
        try
        {
            return new DirectoryInfo(Path.TrimEndingDirectorySeparator(home)).LinkTarget is not null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return true;
        }
    }

    private static bool OnFixedDrive(string home)
    {
        try
        {
            return new DriveInfo(Path.GetPathRoot(home)!).DriveType == DriveType.Fixed;
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    [GeneratedRegex(@"\A[0-9a-f]{16}\.toml(\.lock|\.next)?\z")]
    private static partial Regex VaultToml();

    [GeneratedRegex(@"\A[0-9a-f]{16}-[0-9]{8}T[0-9]{9}\.toml\z")]
    private static partial Regex OldVaultToml();

    [GeneratedRegex(@"\A[0-9a-f]{16}\.json\z")]
    private static partial Regex VaultJson();

    [GeneratedRegex(@"\A[0-9a-f]{16}\z")]
    private static partial Regex VaultKey();

    [GeneratedRegex(@"\A(running|[0-9a-f]{64}\.json)\z")]
    private static partial Regex CrashFile();

    [GeneratedRegex(@"\A(app\.lock|[0-9a-f]{16}\.(lock|owner)|app-start-[0-9a-f]{16})\z")]
    private static partial Regex SessionFile();

    [GeneratedRegex(@"\A[0-9]+\.[0-9]+\.[0-9]+(-[0-9A-Za-z.-]+)?\z")]
    private static partial Regex Release();

    // What UpdateTarget names a release's package, and the updater while it downloads it.
    [GeneratedRegex(@"\Akeypaste-app-[0-9A-Za-z.-]+\.(dmg|msi|AppImage)(\.part)?\z")]
    private static partial Regex Package();

    [GeneratedRegex(@"\Akeypaste (settings and activity log|settings|activity log)( [0-9]{1,2})?\z")]
    private static partial Regex Gathered();

    // What AtomicFile names a replacement before it takes the file's place, which a crash can leave.
    [GeneratedRegex(@"\A\.(?<name>.+)\.[0-9a-f]{16}\.tmp\z")]
    internal static partial Regex Staged();
}
