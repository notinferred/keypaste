using Keypaste.Core.Home;
using Keypaste.Core.Install;
using Keypaste.Core.Online;
using Keypaste.Core.Processes;
using Keypaste.Infrastructure;

namespace Keypaste.Core.Updates;

/// <summary>What one check of the feed found.</summary>
/// <param name="Answered">Whether dl.keypaste.com answered with a feed this version reads.</param>
/// <param name="Offer">The release offered, or null when the running copy is current or nothing answered.</param>
/// <param name="Named">The release the feed named, offered or not, such as the running one; null when nothing answered.</param>
public sealed record UpdateCheck(bool Answered, UpdateFeed? Offer, UpdateFeed? Named = null);

/// <summary>
/// The desktop app's updater: asks dl.keypaste.com's feed whether a later release exists, downloads the package, holds it
/// to the release's published SHA-256 and the platform's signature checks, and readies it for the app to quit into.
/// </summary>
/// <remarks>
/// Nothing here opens a vault or reads a setting. A download goes to <c>updates/</c> under keypaste's home, which a
/// refusal and an interrupted download empty; a package that matched is kept there, so readying the same release again
/// after a restart checks it again without downloading it again. The installed app is replaced only by a package that
/// passed every check, and only once the app has quit (T-67).
/// </remarks>
public sealed class Updater : IDisposable
{
    /// <summary>The feed's path under dl.keypaste.com.</summary>
    internal const string FeedPath = "latest.json";

    /// <summary>The folder under keypaste's home that downloads are staged in.</summary>
    internal const string StagingDirectoryName = "updates";

    /// <summary>The largest published checksum file read.</summary>
    private const int _checksumBytes = 1024;

    private readonly UpdateClient _client;
    private readonly IPlatformUpdate _platform;
    private readonly string _staging;
    private readonly IDisposable? _transport;

    internal Updater(UpdateClient client, SemanticVersion running, UpdateTarget target, string staging, IPlatformUpdate platform, IDisposable? transport = null)
    {
        _client = client;
        Running = running;
        Target = target;
        _staging = staging;
        _platform = platform;
        _transport = transport;
    }

    /// <summary>The running app's version.</summary>
    public SemanticVersion Running { get; }

    /// <summary>The installed copy an update replaces.</summary>
    public UpdateTarget Target { get; }

    /// <summary>The updater for the running copy.</summary>
    /// <param name="home">keypaste's home, from <see cref="KeypasteHome.Resolve"/>.</param>
    /// <param name="internet">The app's way to the internet.</param>
    /// <returns>Null for a copy that cannot update itself, as <see cref="UpdateTarget.ForThisProcess"/> decides, or a version that is not semver.</returns>
    public static Updater? ForThisProcess(string home, InternetAccess internet)
    {
        if (UpdateTarget.ForThisProcess() is not { } target || !SemanticVersion.TryParse(CoreInfo.Version, out var running))
        {
            return null;
        }

        var launcher = new DetachedLauncher();
        IPlatformUpdate platform = target.Kind switch
        {
            UpdateKind.MacBundle => new MacBundleUpdate(new SystemProcessRunner(), launcher),
            UpdateKind.WindowsInstaller => new WindowsInstallerUpdate(new SystemProcessRunner(), launcher, Environment.GetFolderPath(Environment.SpecialFolder.Windows)),
            _ => new LinuxAppImageUpdate(launcher),
        };
        var transport = UpdateClient.CreateTransport(internet);

        return new Updater(new UpdateClient(transport, UpdateClient.Origin, running.ToString()), running, target, Path.Combine(home, StagingDirectoryName), platform, transport);
    }

    /// <summary>Whether only an administrator can update <paramref name="target"/>, as readying an update finds before it downloads.</summary>
    /// <param name="target">The installed copy, from <see cref="InstallRoute.SelfUpdate"/>.</param>
    /// <returns>True for a Mac's <c>keypaste.app</c> this account may not replace; false for every other copy.</returns>
    public static bool NeedsAdministrator(UpdateTarget target)
    {
        ArgumentNullException.ThrowIfNull(target);
        return target.Kind == UpdateKind.MacBundle && MacBundleUpdate.NeedsAdministrator(target.InstalledPath);
    }

    /// <summary>Asks the feed whether a later release is offered to this copy.</summary>
    /// <param name="ct">Cancels the request.</param>
    /// <returns>The offer, none, or that nothing usable answered.</returns>
    public async Task<UpdateCheck> CheckAsync(CancellationToken ct)
    {
        var feed = await LatestRelease.AskAsync(_client, ct).ConfigureAwait(false);

        return feed is null ? new UpdateCheck(false, null) : new UpdateCheck(true, feed.IsOfferedTo(Running) ? feed : null, feed);
    }

    /// <summary>Downloads, verifies and readies <paramref name="offer"/>, leaving the installed app as it is until <see cref="UpdateInstall.Finish"/>.</summary>
    /// <param name="offer">A release a check offered.</param>
    /// <param name="progress">Told each stage and the download's progress.</param>
    /// <param name="ct">Cancels it, leaving the installed app as it was.</param>
    /// <returns>Ready to finish once the app quits, or why not; the installed app is unchanged either way.</returns>
    public async Task<UpdateInstall> PrepareAsync(UpdateFeed offer, IProgress<UpdateProgress>? progress, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(offer);

        if (!offer.IsOfferedTo(Running))
        {
            return UpdateInstall.Refused(UpdateRefusal.NotNewer);
        }

        // An install this account may not replace is refused before the feed is read again or anything downloads.
        if (_platform.RefusalBeforeDownload(Target) is { } blocked)
        {
            return UpdateInstall.Refused(blocked);
        }

        // The offer may predate a withdrawal that moved the feed back, so the feed is read again before anything downloads.
        var now = await CheckAsync(ct).ConfigureAwait(false);

        if (!now.Answered)
        {
            return UpdateInstall.Refused(UpdateRefusal.Unreachable);
        }

        if (now.Offer?.Version != offer.Version)
        {
            return UpdateInstall.Refused(UpdateRefusal.NoLongerOffered);
        }

        try
        {
            var install = await StageAsync(offer.Version, progress, ct).ConfigureAwait(false);

            if (!install.IsReady)
            {
                ClearStaging();
            }

            return install;
        }
        catch
        {
            ClearStaging();
            throw;
        }
    }

    /// <summary>
    /// Removes what an earlier download left, under keypaste's home and beside the installed app: a refused or interrupted
    /// one, a release no longer offered, or an MSI already installed.
    /// </summary>
    public void ClearStaging()
    {
        _platform.RemovePrepared(Target);

        try
        {
            if (Directory.Exists(_staging))
            {
                HomeFiles.DeleteFolder(_staging);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // A file still held, such as an MSI msiexec has open, goes on a later start.
        }
    }

    /// <inheritdoc/>
    public void Dispose() => _transport?.Dispose();

    /// <summary>Reads a published <c>.sha256</c> file: one line, 64 hex digits, two spaces or a space and an asterisk, the package's name.</summary>
    internal static bool TryReadChecksum(byte[] published, string name, out byte[] hash)
    {
        hash = [];
        var text = System.Text.Encoding.UTF8.GetString(published);
        text = text.EndsWith('\n', StringComparison.Ordinal) ? text[..^1] : text;
        text = text.EndsWith('\r', StringComparison.Ordinal) ? text[..^1] : text;

        if (text.Length != 66 + name.Length
            || (text[64..66] is not ("  " or " *"))
            || !string.Equals(text[66..], name, StringComparison.Ordinal)
            || !text[..64].All(char.IsAsciiHexDigit))
        {
            return false;
        }

        hash = Convert.FromHexString(text[..64]);
        return true;
    }

    private async Task<UpdateInstall> StageAsync(SemanticVersion version, IProgress<UpdateProgress>? progress, CancellationToken ct)
    {
        var name = Target.PackageName(version);
        var release = $"v{version}/";

        progress?.Report(new UpdateProgress(UpdateStage.Downloading, 0));
        var published = await _client.ReadAsync(release + name + ".sha256", _checksumBytes, ct).ConfigureAwait(false);

        if (published is null)
        {
            return UpdateInstall.Refused(UpdateRefusal.Unreachable);
        }

        if (!TryReadChecksum(published, name, out var expected))
        {
            return UpdateInstall.Refused(UpdateRefusal.ChecksumMismatch);
        }

        var folder = Path.Combine(_staging, version.ToString());
        var package = Path.Combine(folder, name);

        // A package kept from an earlier run is used only if it still matches the checksum just read; anything else goes.
        if (!await MatchesAsync(package, expected, ct).ConfigureAwait(false))
        {
            ClearStaging();
            HomeFiles.CreateOwnerOnlyFolder(_staging);
            HomeFiles.CreateOwnerOnlyFolder(folder);
            var partial = package + ".part";
            bool whole;

            await using (var file = HomeFiles.Create(partial))
            {
                whole = await _client.DownloadAsync(release + name, file, new Fraction(progress), ct).ConfigureAwait(false);
            }

            if (!whole)
            {
                return UpdateInstall.Refused(UpdateRefusal.Unreachable);
            }

            progress?.Report(new UpdateProgress(UpdateStage.Verifying));

            if (!await MatchesAsync(partial, expected, ct).ConfigureAwait(false))
            {
                return UpdateInstall.Refused(UpdateRefusal.ChecksumMismatch);
            }

            HomeFiles.MoveWithoutReplacing(partial, package);
        }
        else
        {
            progress?.Report(new UpdateProgress(UpdateStage.Verifying));
            RemoveAllBut(package);
        }

        var work = Path.Combine(folder, "work");
        HomeFiles.CreateOwnerOnlyFolder(work);
        var install = await Task.Run(() => _platform.Prepare(package, version, Target, work), ct).ConfigureAwait(false);

        if (install.IsReady)
        {
            progress?.Report(new UpdateProgress(UpdateStage.Installing));
        }

        return install;
    }

    private static async Task<bool> MatchesAsync(string path, byte[] expected, CancellationToken ct)
    {
        if (!File.Exists(path))
        {
            return false;
        }

        byte[] actual;

        await using (var file = File.OpenRead(path))
        {
            actual = await SHA256.HashDataAsync(file, ct).ConfigureAwait(false);
        }

        return CryptographicOperations.FixedTimeEquals(actual, expected);
    }

    // Everything under the staging folder but the package being readied again: other releases, and the last run's work folder.
    private void RemoveAllBut(string package)
    {
        foreach (var entry in Directory.EnumerateFileSystemEntries(_staging, "*", SearchOption.AllDirectories).OrderByDescending(entry => entry.Length))
        {
            if (string.Equals(entry, package, StringComparison.Ordinal) || string.Equals(entry, Path.GetDirectoryName(package), StringComparison.Ordinal))
            {
                continue;
            }

            try
            {
                if (Directory.Exists(entry))
                {
                    HomeFiles.DeleteFolder(entry);
                }
                else if (File.Exists(entry))
                {
                    HomeFiles.Delete(entry);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // A file still held goes with the next release's download or on a later start.
            }
        }
    }

    private sealed class Fraction(IProgress<UpdateProgress>? progress) : IProgress<double>
    {
        public void Report(double value) => progress?.Report(new UpdateProgress(UpdateStage.Downloading, value));
    }
}
