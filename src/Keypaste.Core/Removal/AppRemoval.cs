using System.Globalization;
using Keypaste.Core.Install;
using Keypaste.Core.Updates;

namespace Keypaste.Core.Removal;

/// <summary>What removing this copy asks of the computer it is on.</summary>
/// <param name="Program">Which program asks: the app reopens when it could not be removed and asks for a password in a window, the command does neither.</param>
/// <param name="ProgramPath">The running program, its links followed.</param>
/// <param name="UserHome">The user's home folder.</param>
/// <param name="DataHome">Linux's <c>XDG_DATA_HOME</c>, whose Trash is used; null for the usual one.</param>
/// <param name="WindowsFolder">The Windows folder, whose own tools run; empty elsewhere.</param>
/// <param name="Exists">Whether a file or folder exists.</param>
/// <param name="Denied">Whether this account may not remove a program it is given.</param>
/// <param name="ProductCode">The MSI's product code, or null when Windows has no record of keypaste.</param>
/// <param name="OtherPeople">Whether anyone else has a home folder on this computer.</param>
internal sealed record RemovalPlace(
    KeypasteProgram Program,
    string? ProgramPath,
    string UserHome,
    string? DataHome,
    string WindowsFolder,
    Func<string, bool> Exists,
    Func<string, bool> Denied,
    Func<string?> ProductCode,
    Func<bool> OtherPeople)
{
    /// <summary>What starts the removal; only the running program's own place has one, so a test that gives none can remove nothing.</summary>
    internal IUpdateLauncher? Launcher { get; init; }
}

/// <summary>What finishes a removal once keypaste has ended: a program and its arguments, passed without a shell.</summary>
/// <param name="FileName">An absolute path.</param>
/// <param name="Arguments">Its arguments.</param>
public sealed record RemovalHelper(string FileName, IReadOnlyList<string> Arguments);

/// <summary>
/// Removes this copy of keypaste, then its home, once keypaste has ended: the way it was installed removes the app and its own record, and
/// keypaste's files in its home go to the Trash.
/// </summary>
/// <remarks>
/// A running program can't remove itself on every system, so a script does it. The script is this class's own text, given to the shell in its
/// arguments, so no file holds it for another program to change, and every path reaches it as a value, never as code. It ends without removing
/// anything when the person opened keypaste again meanwhile, which clears <see cref="UninstalledMark"/>, and removes the home only once the app is gone.
/// </remarks>
public sealed class AppRemoval
{
    /// <summary>What the app is started again with when it could not be removed.</summary>
    public const string NotRemovedFlag = "--not-removed";

    /// <summary>The exit code of a removal that found keypaste opened again, before it removed the app or while it did, so its home was left.</summary>
    public const int OpenedAgain = 3;

    /// <summary>The exit code when the app is still there, so its home was left too.</summary>
    internal const int AppStayed = 4;

    /// <summary>The exit code when the app is gone and a file of keypaste's that was to go is still in its home.</summary>
    public const int HomeStayed = 5;

    internal const string Shell = "/bin/sh";
    internal const string MacTrash = "/usr/bin/trash";
    internal const string AskInAWindow = "/usr/bin/pkexec";
    internal const string AskInTheTerminal = "/usr/bin/sudo";

    private const string _apt = "/usr/bin/apt-get";
    private const string _dnf = "/usr/bin/dnf";

    // Run by an administrator, so nothing in them comes from the person's account.
    internal const string AptScript = "DEBIAN_FRONTEND=noninteractive /usr/bin/apt-get purge -y keypaste && rm -f /etc/apt/sources.list.d/keypaste.sources /etc/apt/keyrings/keypaste.gpg";
    internal const string DnfScript = "/usr/bin/dnf -y remove --setopt=clean_requirements_on_remove=False keypaste && rm -f /etc/yum.repos.d/keypaste.repo && /usr/bin/rpmkeys --delete B7B828BFC6A72D4E39CB8B8672C6AE44B93394E3";

    // $1 the process to wait for or 0, $2 keypaste's home, $3 the app, $4 the tool that removes it, $5 what the tool is given,
    // $6 what reopens the app, $7 the program it reopens, $8 the Trash, $9 the app's record there; then the home's record there, the Mac's
    // window settings, what the Trash shows the home's files as and the home's entries.
    private const string _begin = """
        trap '' HUP INT TERM
        cd /
        pid=$1 home=$2 app=$3 tool=$4 given=$5 reopen=$6 program=$7 trash=$8 appinfo=$9
        shift 9
        homeinfo=$1 settings=$2 name=$3
        shift 3
        while [ "$pid" != 0 ] && kill -0 "$pid" 2>/dev/null; do sleep 0.2; done
        waited() { [ -f "$home/uninstalled" ]; }
        waited || exit 3

        """;

    private const string _macDiscard = """
        discard() { "$trash" "$1"; }

        """;

    // The freedesktop Trash: a record naming where the item was, claimed first so no other program takes the name, then the item.
    private const string _linuxDiscard = """
        discard() {
          mkdir -p -m 700 "$trash/files" "$trash/info" || return 1
          base=${1##*/} n=1
          item=$base
          until (set -C; printf '%s' "$2" > "$trash/info/$item.trashinfo") 2>/dev/null; do
            n=$((n + 1))
            [ "$n" -le 99 ] || return 1
            item="$base $n"
          done
          mv -- "$1" "$trash/files/$item" || { rm -f -- "$trash/info/$item.trashinfo"; return 1; }
        }

        """;

    private const string _discardApp = """
        discard "$app" "$appinfo"

        """;

    private const string _homebrew = """
        HOMEBREW_NO_AUTO_UPDATE=1 HOMEBREW_NO_AUTOREMOVE=1 "$tool" uninstall "$given" keypaste

        """;

    private const string _asAdministrator = """
        "$tool" /bin/sh -c "$given"

        """;

    // A copy an update readied beside the Mac's app or the AppImage, or an old one it replaced, which only the updater names so.
    private const string _macReadied = """
        readied() {
          for left in "${app%/*}"/.keypaste-update-*.app "${app%/*}"/.keypaste-previous-*.app; do
            [ -d "$left" ] && [ ! -L "$left" ] && rm -rf -- "$left"
          done
        }

        """;

    private const string _appImageReadied = """
        readied() {
          for left in "${app%/*}/.${app##*/}."*.update; do
            [ -f "$left" ] && rm -f -- "$left"
          done
        }

        """;

    private const string _nothingReadied = """
        readied() { :; }

        """;

    // Each file is moved only while neither it nor a folder above it is a link, all to one folder that goes to the Trash whole, and back if it can't.
    private const string _finish = """
        if [ -e "$app" ] || [ -L "$app" ]; then
          case $reopen in
            '') rm -f -- "$home/uninstalled" ;;
            open) "$program" "$app" --args --not-removed ;;
            *) exec "$program" --not-removed ;;
          esac
          exit 4
        fi
        [ -z "$settings" ] || rm -f -- "$settings"
        readied
        [ "$#" -gt 0 ] || exit 0
        waited && [ ! -L "$home" ] || exit 3
        moved=$home/$name
        mkdir "$moved" || exit 5
        each() {
          kind=${1%%:*} rel=${1#*:}
          path=$home/$rel under=
          case $rel in */*) under=/${rel%/*} ;; esac
          up=/$rel
          while [ -n "$up" ]; do
            [ ! -L "$home$up" ] || return 1
            up=${up%/*}
          done
        }
        for entry do
          each "$entry" && [ "$kind" = trash ] && [ -f "$path" ] || continue
          mkdir -p "$moved$under" && mv -- "$path" "$moved/$rel" || rmdir "$moved$under" 2>/dev/null
        done
        if ! rmdir "$moved" 2>/dev/null && ! discard "$moved" "$homeinfo"; then
          for entry do
            each "$entry" && [ "$kind" = trash ] && [ -f "$moved/$rel" ] || continue
            mv -- "$moved/$rel" "$path"
            [ -z "$under" ] || (cd "$moved" && rmdir -p "${under#/}") 2>/dev/null
          done
          rmdir "$moved" 2>/dev/null
          exit 5
        fi
        for entry do
          each "$entry" || continue
          case $kind in
            delete) [ -f "$path" ] && rm -f -- "$path" ;;
            folder) rmdir -- "$path" 2>/dev/null ;;
          esac
        done
        ended=0
        for entry do
          case $entry in folder:*) ;; *) [ ! -e "$home/${entry#*:}" ] || ended=5 ;; esac
        done
        rm -f -- "$home/uninstalled"
        case $home in */.keypaste) rmdir -- "$home" 2>/dev/null ;; esac
        exit "$ended"
        """;

    private readonly IUpdateLauncher? _launcher;
    private readonly Way _way;
    private readonly RemovalPlace _place;
    private readonly string _app;
    private readonly string _tool;
    private readonly string _given;

    private AppRemoval(Way way, RemovalPlace place, string app, string tool, string given, bool forEveryone)
    {
        _launcher = place.Launcher;
        _way = way;
        _place = place;
        _app = app;
        _tool = tool;
        _given = given;
        ForEveryone = forEveryone;
    }

    private enum Way
    {
        MacTrash,
        Homebrew,
        LinuxTrash,
        LinuxPackage,
        WindowsInstaller,
        Scoop,
    }

    /// <summary>Gets whether the system asks for an administrator's password on the way.</summary>
    public bool AsksForAdministrator => _way == Way.LinuxPackage;

    /// <summary>Gets whether other people use this computer and lose keypaste with this account.</summary>
    public bool ForEveryone { get; }

    /// <summary>Gets whether the way keypaste was installed put the <c>keypaste</c> command there too, so it goes with the app.</summary>
    public bool RemovesTheCommand => _way is not (Way.MacTrash or Way.LinuxTrash);

    /// <summary>Gets whether the running program must end before anything can be removed, as Windows holds a running program's file.</summary>
    public bool WaitsForTheProgram => _way is Way.WindowsInstaller or Way.Scoop;

    /// <summary>What removes the running copy, or null when keypaste can't: it was unpacked from an archive, runs from a disk image, is not this account's to change, or was installed in a way keypaste doesn't know.</summary>
    /// <param name="route">How it was installed.</param>
    /// <param name="program">Which program asks.</param>
    public static AppRemoval? ForThisProcess(InstallRoute route, KeypasteProgram program) => Find(
        route,
        new RemovalPlace(
            program,
            InstallRoute.Followed(Environment.ProcessPath),
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            Environment.GetEnvironmentVariable("XDG_DATA_HOME"),
            Environment.GetFolderPath(Environment.SpecialFolder.Windows),
            path => File.Exists(path) || Directory.Exists(path),
            MacBundleUpdate.NeedsAdministrator,
            () => OperatingSystem.IsWindows() ? WindowsInstallerRecord.ProductCode() : null,
            OtherPeopleHere)
        {
            Launcher = new DetachedLauncher(),
        });

    /// <summary>Decides what removes a copy.</summary>
    /// <param name="route">How it was installed.</param>
    /// <param name="place">What its computer has.</param>
    /// <returns>What removes it, or null when keypaste can't.</returns>
    internal static AppRemoval? Find(InstallRoute route, RemovalPlace place)
    {
        ArgumentNullException.ThrowIfNull(route);
        ArgumentNullException.ThrowIfNull(place);

        if (place.ProgramPath is not { Length: > 0 } running)
        {
            return null;
        }

        return route switch
        {
            { By: InstalledBy.App, SelfUpdate: { Kind: UpdateKind.MacBundle, InstalledPath: var bundle } } => ForMac(route, place, bundle),
            { By: InstalledBy.App, SelfUpdate: { Kind: UpdateKind.LinuxAppImage, InstalledPath: var image } } when !place.Denied(image) =>
                new AppRemoval(Way.LinuxTrash, place, image, string.Empty, string.Empty, forEveryone: false),
            { By: InstalledBy.App, SelfUpdate: { Kind: UpdateKind.WindowsInstaller, InstalledPath: var installed } } when place.ProductCode() is { } product =>
                new AppRemoval(Way.WindowsInstaller, place, installed, WindowsInstallerUpdate.MsiexecIn(place.WindowsFolder), product, forEveryone: false),
            { By: InstalledBy.Homebrew } when Before(running, "/Cellar/keypaste/") + "/bin/brew" is var brew && place.Exists(brew) =>
                new AppRemoval(Way.Homebrew, place, running, brew, "--formula", forEveryone: false),
            { By: InstalledBy.Scoop } => ForScoop(place, running),
            { By: InstalledBy.Apt } => ForPackage(place, running, _apt, AptScript),
            { By: InstalledBy.Dnf } => ForPackage(place, running, _dnf, DnfScript),
            _ => null,
        };
    }

    /// <summary>Starts the removal, which waits for this process to end.</summary>
    /// <param name="processId">The process whose end it waits for.</param>
    /// <param name="home">keypaste's home, read now.</param>
    /// <param name="now">When the files go to the Trash.</param>
    /// <exception cref="InvalidOperationException">Nothing was given to start it with, as in a test.</exception>
    /// <exception cref="System.ComponentModel.Win32Exception">The system could not start it.</exception>
    public void Start(int processId, HomeContents home, DateTimeOffset now)
    {
        var helper = Helper(processId, home, now);
        (_launcher ?? throw new InvalidOperationException("nothing starts a removal here")).Start(helper.FileName, helper.Arguments);
    }

    /// <summary>What removes keypaste, to start once quitting is certain.</summary>
    /// <param name="processId">The process whose end it waits for, or 0 when it removes keypaste while the command still runs.</param>
    /// <param name="home">keypaste's home, read now.</param>
    /// <param name="now">When the files go to the Trash.</param>
    /// <returns>The program and its arguments.</returns>
    public RemovalHelper Helper(int processId, HomeContents home, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(home);

        return WaitsForTheProgram
            ? new RemovalHelper(WindowsInstallerUpdate.PowerShellIn(_place.WindowsFolder), ["-NoProfile", "-NonInteractive", "-WindowStyle", "Hidden", "-Command", WindowsScript(processId, home)])
            : new RemovalHelper(Shell, ["-c", Script, "keypaste-uninstall", processId.ToString(CultureInfo.InvariantCulture), home.Home, _app, _tool, _given, .. Reopening, Trash, Record(_app, now), Record(Path.Combine(home.Home, home.TrashName), now), WindowSettings, home.TrashName, .. home.Entries.Select(Written)]);
    }

    private static AppRemoval? ForMac(InstallRoute route, RemovalPlace place, string bundle)
    {
        if (place.Denied(bundle))
        {
            return null;
        }

        var everyone = bundle.StartsWith("/Applications/", StringComparison.Ordinal) && place.OtherPeople();

        if (route.RemoveCommand is null)
        {
            return place.Exists(MacTrash) ? new AppRemoval(Way.MacTrash, place, bundle, string.Empty, string.Empty, everyone) : null;
        }

        return InstallRoute.CaskRecords.FirstOrDefault(place.Exists) is { } record && Before(record, "/Caskroom/") + "/bin/brew" is var brew && place.Exists(brew)
            ? new AppRemoval(Way.Homebrew, place, bundle, brew, "--cask", everyone)
            : null;
    }

    // Scoop is one of its own apps, except beside those installed for everyone, which only an administrator removes.
    private static AppRemoval? ForScoop(RemovalPlace place, string running)
    {
        var path = running.Replace('/', '\\');
        var apps = path.IndexOf(@"\scoop\apps\", StringComparison.OrdinalIgnoreCase);

        if (apps < 0)
        {
            return null;
        }

        var root = path[..(apps + @"\scoop".Length)];
        var name = path[(root.Length + @"\apps\".Length)..].Split('\\')[0];
        var scoop = root + @"\apps\scoop\current\bin\scoop.ps1";
        return place.Exists(scoop) ? new AppRemoval(Way.Scoop, place, running, scoop, name, forEveryone: false) : null;
    }

    private static AppRemoval? ForPackage(RemovalPlace place, string running, string manager, string script)
    {
        var ask = place.Program == KeypasteProgram.App ? AskInAWindow : AskInTheTerminal;
        return place.Exists(manager) && place.Exists(ask) ? new AppRemoval(Way.LinuxPackage, place, running, ask, script, place.OtherPeople()) : null;
    }

    private static string Before(string path, string part) => path[..Math.Max(path.IndexOf(part, StringComparison.Ordinal), 0)];

    // Everyone who uses a Mac or a Linux computer has a folder beside this one's; a shared folder and a package manager's are no person's.
    private static bool OtherPeopleHere()
    {
        var own = Path.TrimEndingDirectorySeparator(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));

        try
        {
            return !OperatingSystem.IsWindows() && Directory.EnumerateDirectories(OperatingSystem.IsMacOS() ? "/Users" : "/home")
                .Any(folder => folder != own && Path.GetFileName(folder) is var name && name[0] != '.' && name is not ("Shared" or "Guest" or "lost+found" or "linuxbrew"));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static string Written(HomeEntry entry) => entry.Kind switch
    {
        HomeEntryKind.Settings or HomeEntryKind.Log => "trash:",
        HomeEntryKind.Delete => "delete:",
        _ => "folder:",
    } + entry.Path;

    /// <summary>The script a Mac's or Linux's shell runs, the same for every person and path.</summary>
    internal string Script => _begin + (OnMac ? _macDiscard : _linuxDiscard) + _way switch
    {
        Way.Homebrew => _homebrew,
        Way.LinuxPackage => _asAdministrator,
        _ => _discardApp,
    } + (_way == Way.LinuxTrash ? _appImageReadied : _app.EndsWith(".app", StringComparison.Ordinal) ? _macReadied : _nothingReadied) + _finish;

    private bool OnMac => _way == Way.MacTrash || (_way == Way.Homebrew && OperatingSystem.IsMacOS());

    // Where macOS keeps the window's place and size for the app, outside keypaste's home.
    private string WindowSettings => OnMac && _app.EndsWith(".app", StringComparison.Ordinal) ? Path.Combine(_place.UserHome, "Library", "Preferences", "com.keypaste.app.plist") : string.Empty;

    private string[] Reopening => _place.Program == KeypasteProgram.Cli
        ? [string.Empty, string.Empty]
        : _app.EndsWith(".app", StringComparison.Ordinal) ? ["open", MacBundleUpdate.Opener] : ["start", _way == Way.LinuxTrash ? _app : _place.ProgramPath!];

    private string Trash => OnMac
        ? MacTrash
        : Path.Combine(_place.DataHome is { Length: > 0 } data && Path.IsPathRooted(data) ? data : Path.Combine(_place.UserHome, ".local", "share"), "Trash");

    private static string Record(string path, DateTimeOffset now) => string.Create(
        CultureInfo.InvariantCulture,
        $"[Trash Info]\nPath={string.Join('/', path.Split('/').Select(Uri.EscapeDataString))}\nDeletionDate={now.LocalDateTime:yyyy-MM-ddTHH:mm:ss}\n");

    // Windows's own Recycle Bin, asked through the library PowerShell carries; each value is a quoted literal.
    private string WindowsScript(int processId, HomeContents home)
    {
        static string Q(string text) => WindowsInstallerUpdate.Quoted(text);
        string Names(params HomeEntryKind[] kinds) => "@(" + string.Join(", ", home.Entries.Where(entry => kinds.Contains(entry.Kind)).Select(entry => Q(entry.Path))) + ")";

        var values = string.Create(CultureInfo.InvariantCulture, $"$owner = {processId}; $keep = {Q(home.Home)}; $app = {Q(_app)}; $shown = {Q(home.TrashName)}; $trash = {Names(HomeEntryKind.Settings, HomeEntryKind.Log)}; $delete = {Names(HomeEntryKind.Delete)}; $folders = {Names(HomeEntryKind.Folder)}; $reopen = {(_place.Program == KeypasteProgram.App ? "$true" : "$false")}; ");
        var remove = _way == Way.WindowsInstaller
            ? $"$ended = (Start-Process -FilePath {Q(_tool)} -ArgumentList @('/x', {Q(_given)}, '/passive', '/norestart') -Wait -PassThru).ExitCode"
            : $"$ended = 0; & {Q(WindowsInstallerUpdate.PowerShellIn(_place.WindowsFolder))} -NoProfile -ExecutionPolicy Bypass -File {Q(_tool)} uninstall {Q(_given)} | Out-Null";

        return values + WindowsBegin + remove + WindowsFinish;
    }

    internal const string WindowsBegin = """
        [Environment]::CurrentDirectory = [IO.Path]::GetPathRoot($keep)
        Wait-Process -Id $owner -ErrorAction SilentlyContinue
        function Mine($path) { $i = Get-Item -LiteralPath $path -Force -ErrorAction SilentlyContinue; $i -and -not ($i.Attributes -band [IO.FileAttributes]::ReparsePoint) }
        function Waited { Mine (Join-Path $keep 'uninstalled') }
        if (-not (Waited)) { exit 3 }

        """;

    // Exit code 3010 is Windows saying the rest of the app goes at the next restart.
    // A move refused once its copy was made leaves both files, so the copy goes while the one in its place is still there.
    internal const string WindowsFinish = """

        if ((Test-Path -LiteralPath $app) -and $ended -ne 3010) {
          if ($reopen) { Start-Process -FilePath $app -ArgumentList '--not-removed' } else { try { [IO.File]::Delete((Join-Path $keep 'uninstalled')) } catch { } }
          exit 4
        }
        if ($trash.Count + $delete.Count + $folders.Count -eq 0) { exit 0 }
        if (-not (Waited) -or -not (Mine $keep)) { exit 3 }
        $moved = Join-Path $keep $shown
        try { New-Item -ItemType Directory -Path $moved -ErrorAction Stop | Out-Null } catch { exit 5 }
        function Ours($name) { $p = $keep; foreach ($part in $name.Split('/')) { $p = Join-Path $p $part; if (-not (Mine $p)) { return $false } }; $true }
        function Takes($name) { (Ours $name) -and (Test-Path -LiteralPath (Join-Path $keep $name) -PathType Leaf) }
        function Emptied($name) { $p = Split-Path -Parent (Join-Path $moved $name); while ($p.Length -gt $moved.Length) { try { [IO.Directory]::Delete($p) } catch { }; $p = Split-Path -Parent $p } }
        $taken = @()
        foreach ($name in $trash) {
          if (-not (Takes $name)) { continue }
          $to = Join-Path $moved $name
          [IO.Directory]::CreateDirectory((Split-Path -Parent $to)) | Out-Null
          try { [IO.File]::Move((Join-Path $keep $name), $to); $taken += $name } catch {
            if (Test-Path -LiteralPath (Join-Path $keep $name)) { try { [IO.File]::Delete($to) } catch { } }
            Emptied $name
          }
        }
        if ($taken.Count -eq 0) { [IO.Directory]::Delete($moved) } else { try {
          Add-Type -AssemblyName Microsoft.VisualBasic
          [Microsoft.VisualBasic.FileIO.FileSystem]::DeleteDirectory($moved, 'OnlyErrorDialogs', 'SendToRecycleBin')
        } catch { } }
        if (Test-Path -LiteralPath $moved) {
          foreach ($name in $taken) { try { [IO.File]::Move((Join-Path $moved $name), (Join-Path $keep $name)); Emptied $name } catch { } }
          try { [IO.Directory]::Delete($moved) } catch { }
          exit 5
        }
        foreach ($name in $delete) { if (Takes $name) { try { [IO.File]::Delete((Join-Path $keep $name)) } catch { } } }
        foreach ($name in $folders) { if (Ours $name) { try { [IO.Directory]::Delete((Join-Path $keep $name)) } catch { } } }
        $left = @($trash + $delete | Where-Object { Test-Path -LiteralPath (Join-Path $keep $_) })
        try { [IO.File]::Delete((Join-Path $keep 'uninstalled')) } catch { }
        if ((Split-Path -Leaf $keep) -eq '.keypaste') { try { [IO.Directory]::Delete($keep) } catch { } }
        if ($left.Count -gt 0) { exit 5 }
        exit 0
        """;
}
