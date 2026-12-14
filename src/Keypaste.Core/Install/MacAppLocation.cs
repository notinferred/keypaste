using System.Text.RegularExpressions;
using Keypaste.Core.Processes;

namespace Keypaste.Core.Install;

/// <summary>Where on a Mac a copy of keypaste runs from, and whether that place lasts.</summary>
internal static partial class MacAppLocation
{
    /// <summary>The tool that mounts, lists and ejects disk images.</summary>
    internal const string Hdiutil = "/usr/bin/hdiutil";

    private const string _volumes = "/Volumes/";
    private const string _translocated = "/AppTranslocation/";

    /// <summary>Whether <paramref name="path"/> is in the read-only copy Gatekeeper runs a downloaded app from, which is gone once it quits.</summary>
    /// <param name="path">A path inside the app.</param>
    /// <returns><see langword="true"/> for a translocated path.</returns>
    internal static bool IsTranslocated(string path)
    {
        ArgumentNullException.ThrowIfNull(path);

        return path.Contains(_translocated, StringComparison.Ordinal);
    }

    /// <summary>Whether a copy at <paramref name="canonical"/> is gone once its disk image is ejected or its translocated app quits.</summary>
    /// <param name="canonical">The copy's path with every link resolved.</param>
    internal static bool IsTransient(string canonical) =>
        canonical.StartsWith(_volumes, StringComparison.Ordinal) || IsTranslocated(canonical);

    /// <summary>The volume under <c>/Volumes</c> a path is on, which the move ejects only once it is known to be a disk image.</summary>
    /// <param name="bundle">A path inside the running bundle, or the bundle.</param>
    /// <returns>Such as <c>/Volumes/keypaste</c>.</returns>
    internal static string? VolumeOf(string bundle)
    {
        if (!bundle.StartsWith(_volumes, StringComparison.Ordinal))
        {
            return null;
        }

        var end = bundle.IndexOf('/', _volumes.Length, StringComparison.Ordinal);
        return end < 0 ? null : bundle[..end];
    }

    /// <summary>Whether <paramref name="volume"/> is a mounted disk image, as <c>hdiutil info</c> lists its mount points.</summary>
    /// <param name="volume">Such as <c>/Volumes/keypaste</c>.</param>
    /// <param name="runner">Runs <c>hdiutil</c>.</param>
    /// <returns>False for a USB drive, another disk, a network share, or when <c>hdiutil</c> does not answer.</returns>
    internal static bool IsMountedDiskImage(string volume, IProcessRunner runner)
    {
        var listed = runner.Run(Hdiutil, ["info", "-plist"], null, new UTF8Encoding(false), TimeSpan.FromSeconds(10));

        return listed.Succeeded && MountPoint().Matches(listed.StandardOutput).Any(point =>
            string.Equals(System.Net.WebUtility.HtmlDecode(point.Groups[1].Value), volume, StringComparison.Ordinal));
    }

    [GeneratedRegex("<key>mount-point</key>\\s*<string>([^<]*)</string>")]
    private static partial Regex MountPoint();
}
