using System.Text.RegularExpressions;
using Keypaste.Core.Audit;
using Keypaste.Core.Browser;
using Keypaste.Core.Home;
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

    /// <summary>The sign-in, a lock or another file that serves only the running app, which is deleted.</summary>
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
/// A name decides, never a folder: <c>KEYPASTE_HOME</c> can name a folder that holds the person's own files, and a vault, its backups or a key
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
        KeypasteHome.BrowserHostsFileName,
        BrowserPairings.FileName,
    ];

    // 1.0.0's list of project folders, a name another program's file can have too, so it counts only in keypaste's own folder.
    private static readonly string[] _earlier = ["projects.json", "projects.json.1.0.0"];

    private static readonly string[] _passing =
    [
        KeypasteHome.AccountFileName,
        KeypasteHome.PendingSignInsFileName,
        KeypasteHome.AuditFileName + AuditLog.LockSuffix,
        KeypasteHome.BrowserHostsFileName + AuditLog.LockSuffix,
        BrowserPairings.FileName + AuditLog.LockSuffix,
        KeypasteHome.AccountFileName + AuditLog.LockSuffix,
        KeypasteHome.PendingSignInsFileName + AuditLog.LockSuffix,
        VaultClaim.DirectoryName + "/" + AppClaim.FileName,
    ];

    private static readonly (string Folder, HomeEntryKind Kind, Regex Name)[] _folders =
    [
        (KeypasteHome.AgentsDirectoryName, HomeEntryKind.Settings, VaultToml()),
        (KeypasteHome.FoldersDirectoryName, HomeEntryKind.Settings, VaultJson()),
        (KeypasteHome.SaveCountsDirectoryName, HomeEntryKind.Settings, VaultKey()),
        (KeypasteHome.CrashReportsDirectoryName, HomeEntryKind.Delete, CrashFile()),
        (VaultClaim.DirectoryName, HomeEntryKind.Delete, SessionFile()),
    ];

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

    /// <summary>Gets keypaste's own files in the home, then its folders, the deepest first.</summary>
    internal IReadOnlyList<HomeEntry> Entries { get; }

    /// <summary>Reads a home's names. Nothing is opened, changed or followed.</summary>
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

        try
        {
            foreach (var entry in new DirectoryInfo(home).EnumerateFileSystemInfos())
            {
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
        return new HomeContents(home, [.. files.Distinct(), .. folders], others, null)
        {
            HasSettings = files.Exists(file => file.Kind == HomeEntryKind.Settings && File.Exists(Path.Combine(home, file.Path))),
            HasLog = File.Exists(Path.Combine(home, KeypasteHome.AuditFileName)),
        };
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
        };

    private static void Sort(FileSystemInfo entry, bool own, List<HomeEntry> files, List<HomeEntry> folders, List<string> others)
    {
        var name = entry.Name;

        if (entry.LinkTarget is not null || entry.Attributes.HasFlag(FileAttributes.ReparsePoint))
        {
            others.Add(name);
        }
        else if (entry is DirectoryInfo folder)
        {
            if (name == Updater.StagingDirectoryName)
            {
                SortUpdates(folder, name, files, folders, others);
            }
            else if (Array.Find(_folders, known => known.Folder == name) is { Folder: not null } known)
            {
                foreach (var inside in folder.EnumerateFileSystemInfos())
                {
                    if (inside is FileInfo { LinkTarget: null } && known.Name.IsMatch(inside.Name))
                    {
                        files.Add(new HomeEntry(known.Kind, $"{name}/{inside.Name}"));
                    }
                    else if (inside is FileInfo { LinkTarget: null } && Staged().Match(inside.Name) is { Success: true } staged && known.Name.IsMatch(staged.Groups["name"].Value))
                    {
                        files.Add(new HomeEntry(HomeEntryKind.Delete, $"{name}/{inside.Name}"));
                    }
                    else
                    {
                        others.Add($"{name}/{inside.Name}");
                    }
                }

                folders.Add(new HomeEntry(HomeEntryKind.Folder, name));
            }
            else
            {
                others.Add(name);
            }
        }
        else if (own && Array.IndexOf(_earlier, name) >= 0)
        {
            files.Add(new HomeEntry(HomeEntryKind.Settings, name));
        }
        else if ((own && name == ".DS_Store") || (Staged().Match(name) is { Success: true } written && IsKnown(written.Groups["name"].Value)))
        {
            files.Add(new HomeEntry(HomeEntryKind.Delete, name));
        }
        else if (!IsKnown(name))
        {
            others.Add(name);
        }
    }

    // The updater's folder holds one folder for each release it readies, named by its version.
    private static void SortUpdates(DirectoryInfo updates, string name, List<HomeEntry> files, List<HomeEntry> folders, List<string> others)
    {
        foreach (var release in updates.EnumerateFileSystemInfos())
        {
            if (release is DirectoryInfo { LinkTarget: null } folder && Release().IsMatch(folder.Name) && IsDownload(folder) && Holds(folder, $"{name}/{folder.Name}") is { } held)
            {
                files.AddRange(held.Where(entry => entry.Kind != HomeEntryKind.Folder));
                folders.AddRange(held.Where(entry => entry.Kind == HomeEntryKind.Folder));
            }
            else
            {
                others.Add($"{name}/{release.Name}");
            }
        }

        folders.Add(new HomeEntry(HomeEntryKind.Folder, name));
    }

    // A release's folder holds its package and the folder it is readied in, so another program's folder of the same name is not taken for one.
    private static bool IsDownload(DirectoryInfo release) =>
        release.EnumerateFileSystemInfos().All(entry => entry is DirectoryInfo ? entry.Name == "work" : entry.Name.StartsWith("keypaste-app-", StringComparison.Ordinal));

    // Everything in a release's folder, each folder after what it holds, or null when one of them is a link.
    private static List<HomeEntry>? Holds(DirectoryInfo folder, string path)
    {
        List<HomeEntry> held = [];

        foreach (var inside in folder.EnumerateFileSystemInfos())
        {
            if (inside.LinkTarget is not null)
            {
                return null;
            }

            if (inside is not DirectoryInfo deeper)
            {
                held.Add(new HomeEntry(HomeEntryKind.Delete, $"{path}/{inside.Name}"));
            }
            else if (Holds(deeper, $"{path}/{deeper.Name}") is { } more)
            {
                held.AddRange(more);
            }
            else
            {
                return null;
            }
        }

        held.Add(new HomeEntry(HomeEntryKind.Folder, path));
        return held;
    }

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

    [GeneratedRegex(@"\A[0-9a-f]{16}\.toml\z")]
    private static partial Regex VaultToml();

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

    // What AtomicFile names a replacement before it takes the file's place, which a crash can leave.
    [GeneratedRegex(@"\A\.(?<name>.+)\.[0-9a-f]{16}\.tmp\z")]
    private static partial Regex Staged();
}
