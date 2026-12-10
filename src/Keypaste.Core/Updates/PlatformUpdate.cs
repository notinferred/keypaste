using System.Diagnostics;
using Keypaste.Core.Install;
using Keypaste.Infrastructure;

namespace Keypaste.Core.Updates;

/// <summary>One platform's checks on a downloaded package whose checksum matched, and how it is put in place.</summary>
internal interface IPlatformUpdate
{
    /// <summary>Checks <paramref name="package"/> and readies it, leaving the installed app as it was on any refusal.</summary>
    /// <param name="package">The downloaded package, its checksum already matched.</param>
    /// <param name="version">The release it is.</param>
    /// <param name="target">The installed copy it replaces.</param>
    /// <param name="staging">An empty folder of the updater's own, under keypaste's home, to work in.</param>
    /// <returns>Ready, with what finishes it once the app quits, or refused.</returns>
    UpdateInstall Prepare(string package, SemanticVersion version, UpdateTarget target, string staging);

    /// <summary>Why <paramref name="target"/> can't be updated whatever the package, found before anything downloads.</summary>
    /// <param name="target">The installed copy an update would replace.</param>
    /// <returns>The refusal, or null when nothing stands in the way yet.</returns>
    UpdateRefusal? RefusalBeforeDownload(UpdateTarget target) => null;

    /// <summary>Removes what <see cref="Prepare"/> left beside the installed app, as when its release is dropped.</summary>
    /// <param name="target">The installed copy the update would have replaced.</param>
    void RemovePrepared(UpdateTarget target);
}

/// <summary>Starts a program that outlives the app, to finish an update once the app has quit.</summary>
internal interface IUpdateLauncher
{
    /// <summary>Starts <paramref name="fileName"/> and does not wait for it.</summary>
    /// <param name="fileName">An absolute path.</param>
    /// <param name="arguments">Passed without shell interpretation.</param>
    void Start(string fileName, IReadOnlyList<string> arguments);
}

/// <summary>Starts the program as a child of its own, which carries on after the app ends.</summary>
internal sealed class DetachedLauncher : IUpdateLauncher
{
    /// <inheritdoc/>
    public void Start(string fileName, IReadOnlyList<string> arguments)
    {
        var info = new ProcessStartInfo { FileName = fileName, UseShellExecute = false, CreateNoWindow = true };

        foreach (var argument in arguments)
        {
            info.ArgumentList.Add(argument);
        }

        Process.Start(info)?.Dispose();
    }
}
