using System.Globalization;
using Keypaste.Infrastructure;

namespace Keypaste.Core.Updates;

/// <summary>
/// Puts a release's AppImage in place on Linux: copied beside the installed one with its permissions and the owner's
/// executable bit, then renamed over it, which the running copy, mounted from the old file, outlives.
/// </summary>
/// <remarks>
/// An AppImage carries no signature a desktop checks, so the matched checksum is its only check beyond being an AppImage
/// at all.
/// </remarks>
internal sealed class LinuxAppImageUpdate(IUpdateLauncher launcher) : IPlatformUpdate
{
    internal const string Shell = "/bin/sh";

    /// <summary>Waits for process $1 to end and starts the AppImage at $2.</summary>
    internal const string FinishScript = """
        while kill -0 "$1" 2>/dev/null; do sleep 0.2; done
        exec "$2"
        """;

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
        var staged = Path.Combine(
            Path.GetDirectoryName(installed)!,
            $".{Path.GetFileName(installed)}.{Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(6))}.update");

        try
        {
            var mode = File.GetUnixFileMode(installed) | UnixFileMode.UserRead | UnixFileMode.UserExecute;
            File.Copy(package, staged);
            File.SetUnixFileMode(staged, mode);
            File.Move(staged, installed, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            try
            {
                File.Delete(staged);
            }
            catch (Exception again) when (again is IOException or UnauthorizedAccessException)
            {
                // A hidden leftover beside the AppImage, which nothing runs.
            }

            return UpdateInstall.Refused(UpdateRefusal.CannotReplace);
        }

        return UpdateInstall.Ready(processId => launcher.Start(
            Shell,
            ["-c", FinishScript, "keypaste-update", processId.ToString(CultureInfo.InvariantCulture), installed]));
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
}
