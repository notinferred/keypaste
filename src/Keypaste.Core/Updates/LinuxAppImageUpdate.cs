using System.Globalization;
using Keypaste.Core.Install;
using Keypaste.Infrastructure;

namespace Keypaste.Core.Updates;

/// <summary>
/// Readies a release's AppImage on Linux: copied beside the installed one with its permissions and the owner's
/// executable bit, then renamed over it once the app has quit, which the running copy, mounted from the old file, outlives.
/// </summary>
/// <remarks>
/// An AppImage carries no signature a desktop checks, so the matched checksum is its only check beyond being an AppImage
/// at all.
/// </remarks>
internal sealed class LinuxAppImageUpdate(IUpdateLauncher launcher) : IPlatformUpdate
{
    internal const string Shell = "/bin/sh";

    /// <summary>The finish's last argument: opens the new version, or leaves it closed.</summary>
    internal const string Reopen = "reopen";

    internal const string Stay = "stay";

    /// <summary>Waits for process $1 to end, renames the copy $3 over the AppImage $2, and, when $4 is <c>reopen</c>, starts $2.</summary>
    internal const string FinishScript = """
        while kill -0 "$1" 2>/dev/null; do sleep 0.2; done
        mv -f "$3" "$2" || rm -f "$3"
        if [ "$4" = reopen ]; then exec "$2"; fi
        """;

    private const string _updateSuffix = ".update";

    /// <inheritdoc/>
    public UpdateInstall Prepare(string package, SemanticVersion version, UpdateTarget target, string staging)
    {
        if (OperatingSystem.IsWindows())
        {
            return UpdateInstall.Refused(UpdateRefusal.CannotReplace);
        }

        if (!IsAppImage(package))
        {
            return UpdateInstall.Refused(UpdateRefusal.SignatureInvalid);
        }

        var installed = target.InstalledPath;
        var folder = Path.GetDirectoryName(installed)!;
        var prefix = $".{Path.GetFileName(installed)}.";
        RemoveLeftovers(folder, prefix);
        var staged = Path.Combine(folder, prefix + Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(6)) + _updateSuffix);

        try
        {
            var mode = File.GetUnixFileMode(installed) | UnixFileMode.UserRead | UnixFileMode.UserExecute;
            File.Copy(package, staged);
            File.SetUnixFileMode(staged, mode);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Delete(staged);
            return UpdateInstall.Refused(UpdateRefusal.CannotReplace);
        }

        return UpdateInstall.Ready((processId, reopen) => launcher.Start(
            Shell,
            ["-c", FinishScript, "keypaste-update", processId.ToString(CultureInfo.InvariantCulture), installed, staged, reopen ? Reopen : Stay]));
    }

    /// <inheritdoc/>
    public void RemovePrepared(UpdateTarget target)
    {
        ArgumentNullException.ThrowIfNull(target);
        RemoveLeftovers(Path.GetDirectoryName(target.InstalledPath)!, $".{Path.GetFileName(target.InstalledPath)}.");
    }

    /// <summary>Whether the file starts as a type 2 AppImage does: an ELF header with <c>AI</c> and 2 in its padding.</summary>
    internal static bool IsAppImage(string path)
    {
        Span<byte> head = stackalloc byte[11];

        try
        {
            using var file = File.OpenRead(path);

            if (file.ReadAtLeast(head, head.Length, throwOnEndOfStream: false) < head.Length)
            {
                return false;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }

        return head[..4].SequenceEqual("\u007fELF"u8) && head[8..11].SequenceEqual("AI\u0002"u8);
    }

    // A copy readied for an update the app never quit into is the updater's own.
    private static void RemoveLeftovers(string folder, string prefix)
    {
        try
        {
            foreach (var leftover in Directory.EnumerateFiles(folder, prefix + "*" + _updateSuffix))
            {
                Delete(leftover);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // What cannot be listed cannot be in the way: the new copy takes a name of its own.
        }
    }

    private static void Delete(string file)
    {
        try
        {
            File.Delete(file);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // A hidden leftover beside the AppImage, which nothing runs and the next update removes.
        }
    }
}
