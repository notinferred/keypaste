using System.Globalization;
using System.Runtime.InteropServices;
using Keypaste.Core.Install;
using Keypaste.Core.Processes;
using Keypaste.Infrastructure;

namespace Keypaste.Core.Updates;

/// <summary>
/// Readies a release's DMG on macOS: copies its <c>keypaste.app</c> beside the installed one and checks the copy, then
/// leaves the swap to a script that runs once the app has quit.
/// </summary>
/// <remarks>
/// The copy must pass <c>codesign --verify --deep --strict</c>, be signed with the running app's team ID and bundle
/// identifier, be assessed by Gatekeeper as notarized Developer ID code, and say the offered version. Until the app
/// quits nothing replaces the installed bundle, whose code the running process still loads from.
/// </remarks>
internal sealed class MacBundleUpdate(IProcessRunner runner, IUpdateLauncher launcher) : IPlatformUpdate
{
    internal const string Ditto = "/usr/bin/ditto";
    internal const string Codesign = "/usr/bin/codesign";
    internal const string Spctl = "/usr/sbin/spctl";
    internal const string Plutil = "/usr/bin/plutil";
    internal const string Shell = "/bin/sh";
    internal const string Opener = "/usr/bin/open";

    /// <summary>What Gatekeeper's assessment names as the source of notarized Developer ID code.</summary>
    internal const string NotarizedSource = "source=Notarized Developer ID";

    /// <summary>
    /// Waits for process $1 to end, swaps bundle $3 in at $2 by two renames in one folder, puts the old bundle back from
    /// $4 if the second fails, and, when $6 is <c>reopen</c>, opens whatever is at $2 with $5. It ignores the hang-up and
    /// termination a logout sends, so a swap once begun is not cut between its two renames.
    /// </summary>
    internal const string FinishScript = """
        trap '' HUP INT TERM
        while kill -0 "$1" 2>/dev/null; do sleep 0.2; done
        if mv "$2" "$4"; then
          if mv "$3" "$2"; then rm -rf "$4"; else mv "$4" "$2"; rm -rf "$3"; fi
        else
          rm -rf "$3"
        fi
        if [ "$6" = reopen ]; then exec "$5" "$2"; fi
        """;

    /// <summary>The finish's last argument: opens the new version, or leaves it closed.</summary>
    internal const string Reopen = "reopen";

    internal const string Stay = "stay";

    private const string _updatePrefix = ".keypaste-update-";
    private const string _previousPrefix = ".keypaste-previous-";

    private const int _writable = 2;
    private const int _notPermitted = 1;
    private const int _permissionDenied = 13;

    private static readonly TimeSpan _toolTime = TimeSpan.FromMinutes(3);

    /// <inheritdoc/>
    public UpdateInstall Prepare(string package, SemanticVersion version, UpdateTarget target, string staging)
    {
        var bundle = target.InstalledPath;
        var parent = Path.GetDirectoryName(bundle)!;

        // A copy readied at an earlier start that still passes every check is used again rather than copied again.
        if (Reusable(parent, bundle, version) is { } kept)
        {
            return Ready(bundle, kept);
        }

        RemoveLeftovers(bundle);

        // The updater's empty folder under keypaste's home is the image's mount point.
        var mount = staging;

        if (!Run(MacAppLocation.Hdiutil, "attach", package, "-nobrowse", "-readonly", "-noautoopen", "-mountpoint", mount).Succeeded)
        {
            return UpdateInstall.Refused(UpdateRefusal.SignatureInvalid);
        }

        var staged = Path.Combine(parent, _updatePrefix + Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(6)) + ".app");

        try
        {
            var source = Path.Combine(mount, "keypaste.app");

            if (!Directory.Exists(source))
            {
                return UpdateInstall.Refused(UpdateRefusal.SignatureInvalid);
            }

            if (!Run(Ditto, source, staged).Succeeded)
            {
                Delete(staged);
                return UpdateInstall.Refused(UpdateRefusal.CannotReplace);
            }
        }
        finally
        {
            Run(MacAppLocation.Hdiutil, "detach", mount, "-force");
        }

        if (Check(staged, bundle, version) is { } refusal)
        {
            Delete(staged);
            return UpdateInstall.Refused(refusal);
        }

        return Ready(bundle, staged);
    }

    /// <inheritdoc/>
    public void RemovePrepared(UpdateTarget target)
    {
        ArgumentNullException.ThrowIfNull(target);
        RemoveLeftovers(target.InstalledPath);
    }

    /// <inheritdoc/>
    public UpdateRefusal? RefusalBeforeDownload(UpdateTarget target)
    {
        ArgumentNullException.ThrowIfNull(target);
        return NeedsAdministrator(target.InstalledPath) ? UpdateRefusal.NeedsAdministrator : null;
    }

    /// <summary>
    /// Whether this account is denied what the swap needs: to add and rename entries in the bundle's folder, and to remove the
    /// old bundle's own entries, as for a standard account with keypaste in /Applications or a bundle another user owns.
    /// </summary>
    /// <param name="bundle">The installed <c>keypaste.app</c>.</param>
    /// <remarks>
    /// The system's own access check answers, so groups and access control lists count as they will for the swap. Only a denial
    /// counts: a path that can't be asked, or a read-only disk, which no administrator changes, is left to the copy's refusal.
    /// </remarks>
    internal static bool NeedsAdministrator(string bundle) =>
        !OperatingSystem.IsWindows() && (Denied(Path.GetDirectoryName(bundle)!) || Denied(bundle));

    private UpdateInstall Ready(string bundle, string staged)
    {
        var previous = Path.Combine(Path.GetDirectoryName(bundle)!, _previousPrefix + Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(6)) + ".app");

        return UpdateInstall.Ready((processId, reopen) => launcher.Start(
            Shell,
            ["-c", FinishScript, "keypaste-update", processId.ToString(CultureInfo.InvariantCulture), bundle, staged, previous, Opener, reopen ? Reopen : Stay]));
    }

    // The one copy an earlier start readied, if it still passes every check; any other copy beside the app goes.
    private string? Reusable(string parent, string bundle, SemanticVersion version)
    {
        string[] copies;

        try
        {
            copies = [.. Directory.EnumerateDirectories(parent, _updatePrefix + "*.app")];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }

        if (copies.Length != 1 || !Directory.Exists(bundle) || Check(copies[0], bundle, version) is not null)
        {
            return null;
        }

        return copies[0];
    }

    /// <summary>Holds a staged copy to the running bundle's signer, Gatekeeper's notarized verdict and <paramref name="version"/>.</summary>
    internal UpdateRefusal? Check(string staged, string bundle, SemanticVersion version)
    {
        if (!Run(Codesign, "--verify", "--deep", "--strict", staged).Succeeded)
        {
            return UpdateRefusal.SignatureInvalid;
        }

        var running = Signer(bundle);

        if (running.Team is null)
        {
            return UpdateRefusal.UnsignedRunningCopy;
        }

        var update = Signer(staged);

        if (!string.Equals(update.Team, running.Team, StringComparison.Ordinal) || !string.Equals(update.Identifier, running.Identifier, StringComparison.Ordinal))
        {
            return UpdateRefusal.WrongPublisher;
        }

        var assessment = Run(Spctl, "--assess", "--type", "execute", "-vv", staged);

        if (!assessment.Succeeded || !(assessment.StandardError + assessment.StandardOutput).Contains(NotarizedSource, StringComparison.Ordinal))
        {
            return UpdateRefusal.NotNotarized;
        }

        var shown = Run(Plutil, "-extract", "CFBundleShortVersionString", "raw", "-o", "-", Path.Combine(staged, "Contents", "Info.plist"));

        return shown.Succeeded && string.Equals(shown.StandardOutput.Trim(), version.ToString(), StringComparison.Ordinal)
            ? null
            : UpdateRefusal.NotNewer;
    }

    /// <summary>The team ID and identifier <c>codesign</c> reads from a bundle's signature; no team for ad hoc or unsigned code.</summary>
    private (string? Team, string? Identifier) Signer(string path)
    {
        var shown = Run(Codesign, "-d", "--verbose=2", path);

        if (!shown.Succeeded)
        {
            return (null, null);
        }

        string? team = null;
        string? identifier = null;

        foreach (var line in (shown.StandardError + "\n" + shown.StandardOutput).Split('\n'))
        {
            if (line.StartsWith("TeamIdentifier=", StringComparison.Ordinal))
            {
                team = line["TeamIdentifier=".Length..].Trim();
            }
            else if (line.StartsWith("Identifier=", StringComparison.Ordinal))
            {
                identifier = line["Identifier=".Length..].Trim();
            }
        }

        return (team is { Length: > 0 } and not "not set" ? team : null, identifier);
    }

    private ProcessResult Run(string tool, params string[] arguments) =>
        runner.Run(tool, arguments, null, new UTF8Encoding(false), _toolTime);

    // An update the app never quit into, or an old bundle a finished swap could not remove, is the updater's own; an old
    // bundle with no keypaste.app beside it is a swap cut between its renames, so it goes back rather than away.
    private static void RemoveLeftovers(string bundle)
    {
        var parent = Path.GetDirectoryName(bundle)!;

        try
        {
            var previous = Directory.EnumerateDirectories(parent, _previousPrefix + "*.app").ToList();

            if (!Directory.Exists(bundle) && previous.Count == 1)
            {
                Directory.Move(previous[0], bundle);
                previous.Clear();
            }

            foreach (var leftover in Directory.EnumerateDirectories(parent, _updatePrefix + "*.app").Concat(previous))
            {
                Delete(leftover);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // What cannot be listed cannot be in the way: the new copy takes a name of its own.
        }
    }

    private static bool Denied(string path)
    {
        try
        {
            return Access(Encoding.UTF8.GetBytes(path + '\0'), _writable) != 0
                && Marshal.GetLastPInvokeError() is _permissionDenied or _notPermitted;
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
            return false;
        }
    }

    [DllImport("libc", EntryPoint = "access", ExactSpelling = true, SetLastError = true)]
    private static extern int Access(byte[] nulTerminatedPath, int mode);

    private static void Delete(string directory)
    {
        try
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // A hidden leftover beside the app, removed by the next update.
        }
    }
}
