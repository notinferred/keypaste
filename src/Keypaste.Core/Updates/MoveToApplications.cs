using System.Globalization;
using System.Text.RegularExpressions;
using Keypaste.Core.Processes;
using Keypaste.Infrastructure;

namespace Keypaste.Core.Updates;

/// <summary>
/// Move to Applications, for a Mac's <c>keypaste.app</c> run from its disk image or from the temporary copy macOS made of
/// it: copies the app into Applications and checks the copy, then once the app quits puts it in place, opens it and ejects
/// the image.
/// </summary>
/// <remarks>
/// The copy passes the checks an update's does (<see cref="MacBundleUpdate"/>) before anything in Applications changes.
/// It is made without macOS's quarantine mark, which would have macOS run the copy from a temporary place again; Gatekeeper's
/// own assessment of it is one of those checks. A newer keypaste already in Applications is opened rather than replaced,
/// only once it passes the same checks. Only a volume <c>hdiutil</c> lists as a mounted disk image is ejected.
/// </remarks>
public sealed partial class MoveToApplications
{
    /// <summary>
    /// Waits for process $1 to end; unless $3 is empty, swaps bundle $3 in at $2 as an update does, keeping the old one at $4
    /// until the swap is done; opens whatever is at $2 with $5 and then ejects disk image $6 when one is named, or, with
    /// nothing at $2, opens the original bundle $7 again and ejects nothing.
    /// </summary>
    internal const string MoveScript = """
        while kill -0 "$1" 2>/dev/null; do sleep 0.2; done
        if [ -n "$3" ]; then
          if [ ! -e "$2" ]; then
            mv "$3" "$2" || rm -rf "$3"
          elif mv "$2" "$4"; then
            if mv "$3" "$2"; then rm -rf "$4"; else mv "$4" "$2"; rm -rf "$3"; fi
          else
            rm -rf "$3"
          fi
        fi
        if [ -e "$2" ]; then
          "$5" "$2"
          if [ -n "$6" ]; then /usr/bin/hdiutil detach "$6" -quiet; fi
        else
          "$5" "$7"
        fi
        """;

    private const string _updatePrefix = ".keypaste-update-";
    private const string _previousPrefix = ".keypaste-previous-";

    private static readonly TimeSpan _toolTime = TimeSpan.FromMinutes(3);

    private readonly IProcessRunner _runner;
    private readonly IUpdateLauncher _launcher;
    private readonly string _applications;
    private readonly SemanticVersion _running;

    internal MoveToApplications(IProcessRunner runner, IUpdateLauncher launcher, string bundle, string applications, SemanticVersion running)
    {
        _runner = runner;
        _launcher = launcher;
        Bundle = bundle;
        _applications = applications;
        _running = running;
    }

    /// <summary>The running <c>keypaste.app</c>.</summary>
    public string Bundle { get; }

    /// <summary>Move to Applications for the running app.</summary>
    /// <returns>Null where the app runs from no disk image, other disk or temporary copy, or its version is not semver.</returns>
    public static MoveToApplications? ForThisProcess()
    {
        if (!OperatingSystem.IsMacOS()
            || InstallRoute.ForThisProcess(KeypasteProgram.App).By is not (InstalledBy.DiskImage or InstalledBy.OtherVolume)
            || BundleOf(Environment.ProcessPath) is not { } bundle
            || !SemanticVersion.TryParse(CoreInfo.Version, out var running))
        {
            return null;
        }

        return new MoveToApplications(new SystemProcessRunner(), new DetachedLauncher(), bundle, "/Applications", running);
    }

    /// <summary>The <c>.app</c> folder a program in its <c>Contents/MacOS</c> belongs to.</summary>
    /// <param name="processPath">The program.</param>
    /// <returns>The bundle, or null for a program outside one.</returns>
    internal static string? BundleOf(string? processPath)
    {
        var bundle = Path.GetDirectoryName(Path.GetDirectoryName(Path.GetDirectoryName(processPath)));

        return bundle is not null && bundle.EndsWith(".app", StringComparison.Ordinal) ? bundle : null;
    }

    /// <summary>The volume under <c>/Volumes</c> a path is on, which the move ejects only once it is known to be a disk image.</summary>
    /// <param name="bundle">A path inside the running bundle, or the bundle.</param>
    /// <returns>Such as <c>/Volumes/keypaste</c>.</returns>
    internal static string? VolumeOf(string bundle)
    {
        const string Volumes = "/Volumes/";

        if (!bundle.StartsWith(Volumes, StringComparison.Ordinal))
        {
            return null;
        }

        var end = bundle.IndexOf('/', Volumes.Length);
        return end < 0 ? null : bundle[..end];
    }

    /// <summary>Whether <paramref name="volume"/> is a mounted disk image, as <c>hdiutil info</c> lists its mount points.</summary>
    /// <param name="volume">Such as <c>/Volumes/keypaste</c>.</param>
    /// <param name="runner">Runs <c>hdiutil</c>.</param>
    /// <returns>False for a USB drive, another disk, a network share, or when <c>hdiutil</c> does not answer.</returns>
    internal static bool IsMountedDiskImage(string volume, IProcessRunner runner)
    {
        var listed = runner.Run(MacBundleUpdate.Hdiutil, ["info", "-plist"], null, new UTF8Encoding(false), TimeSpan.FromSeconds(10));

        return listed.Succeeded && MountPoint().Matches(listed.StandardOutput).Any(point =>
            string.Equals(System.Net.WebUtility.HtmlDecode(point.Groups[1].Value), volume, StringComparison.Ordinal));
    }

    /// <summary>Copies the app into Applications and checks the copy.</summary>
    /// <returns>Ready, with what finishes the move once the app quits, or refused with nothing in Applications changed.</returns>
    public UpdateInstall Prepare()
    {
        var installed = Path.Combine(_applications, "keypaste.app");
        var volume = VolumeOf(Bundle) is { } mounted && IsMountedDiskImage(mounted, _runner) ? mounted : string.Empty;
        var checks = new MacBundleUpdate(_runner, _launcher);

        // A newer keypaste already there opens instead, only once it passes the checks the copy would; one that fails is replaced.
        if (InstalledVersion(installed) is { } other && other > _running && checks.Check(installed, Bundle, other) is null)
        {
            return UpdateInstall.Ready((processId, _) => Finish(processId, installed, string.Empty, string.Empty, volume));
        }

        var staged = Path.Combine(_applications, _updatePrefix + Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(6)) + ".app");

        if (!Run(MacBundleUpdate.Ditto, "--noqtn", Bundle, staged).Succeeded)
        {
            Delete(staged);
            return UpdateInstall.Refused(UpdateRefusal.CannotReplace);
        }

        if (checks.Check(staged, Bundle, _running) is { } refusal)
        {
            Delete(staged);
            return UpdateInstall.Refused(refusal);
        }

        var previous = Path.Combine(_applications, _previousPrefix + Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(6)) + ".app");

        return UpdateInstall.Ready((processId, _) => Finish(processId, installed, staged, previous, volume), () => Delete(staged));
    }

    private void Finish(int processId, string installed, string staged, string previous, string volume) => _launcher.Start(
        MacBundleUpdate.Shell,
        ["-c", MoveScript, "keypaste-move", processId.ToString(CultureInfo.InvariantCulture), installed, staged, previous, MacBundleUpdate.Opener, volume, Bundle]);

    private SemanticVersion? InstalledVersion(string installed)
    {
        if (!Directory.Exists(installed))
        {
            return null;
        }

        var shown = Run(MacBundleUpdate.Plutil, "-extract", "CFBundleShortVersionString", "raw", "-o", "-", Path.Combine(installed, "Contents", "Info.plist"));

        return shown.Succeeded && SemanticVersion.TryParse(shown.StandardOutput.Trim(), out var version) ? version : null;
    }

    [GeneratedRegex("<key>mount-point</key>\\s*<string>([^<]*)</string>")]
    private static partial Regex MountPoint();

    private ProcessResult Run(string tool, params string[] arguments) =>
        _runner.Run(tool, arguments, null, new UTF8Encoding(false), _toolTime);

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
            // A hidden leftover in Applications, which the next update's clean-up removes.
        }
    }
}
