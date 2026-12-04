using Keypaste.Core.Processes;
using Keypaste.Infrastructure;

namespace Keypaste.Core.Updates;

/// <summary>What one check of the feed found.</summary>
/// <param name="Answered">Whether dl.keypaste.com answered with a feed this version reads.</param>
/// <param name="Offer">The release offered, or null when the running copy is current or nothing answered.</param>
public sealed record UpdateCheck(bool Answered, UpdateFeed? Offer);

/// <summary>
/// The desktop app's updater: asks dl.keypaste.com's feed whether a later release exists, and on the person's click
/// downloads the package, holds it to the release's published SHA-256 and the platform's signature checks, and readies it.
/// </summary>
/// <remarks>
/// Nothing here opens a vault or reads a setting. A download goes to <c>updates/</c> under keypaste's home, which a
/// refusal, an interrupted download and the next start empty; the installed app is replaced only by a package that
/// passed every check (T-67).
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
    /// <param name="home">keypaste's home, from <see cref="Audit.KeypasteHome.Resolve"/>.</param>
    /// <returns>Null for a copy that cannot update itself, as <see cref="UpdateTarget.ForThisProcess"/> decides, or a version that is not semver.</returns>
    public static Updater? ForThisProcess(string home)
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
        var transport = UpdateClient.CreateTransport();

        return new Updater(new UpdateClient(transport, UpdateClient.Origin, running.ToString()), running, target, Path.Combine(home, StagingDirectoryName), platform, transport);
    }

    /// <summary>Asks the feed whether a later release is offered to this copy.</summary>
    /// <param name="ct">Cancels the request.</param>
    /// <returns>The offer, none, or that nothing usable answered.</returns>
    public async Task<UpdateCheck> CheckAsync(CancellationToken ct)
    {
        var bytes = await _client.ReadAsync(FeedPath, UpdateFeed.MaximumBytes, ct).ConfigureAwait(false);

        if (bytes is null || !UpdateFeed.TryRead(bytes, out var feed))
        {
            return new UpdateCheck(false, null);
        }

        return new UpdateCheck(true, feed.IsOfferedTo(Running) ? feed : null);
    }

    /// <summary>Downloads, verifies and readies <paramref name="offer"/>.</summary>
    /// <param name="offer">A release a check offered.</param>
    /// <param name="progress">Told each stage and the download's progress.</param>
    /// <param name="ct">Cancels it, leaving the installed app as it was.</param>
    /// <returns>Ready to relaunch, or why not; the installed app is unchanged on every refusal.</returns>
    public async Task<UpdateInstall> InstallAsync(UpdateFeed offer, IProgress<UpdateProgress>? progress, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(offer);

        if (!offer.IsOfferedTo(Running))
        {
            return UpdateInstall.Refused(UpdateRefusal.NotNewer);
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

        ClearStaging();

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

    /// <summary>Removes what an earlier download left: a refused or interrupted one, or an MSI already installed.</summary>
    public void ClearStaging()
    {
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
        text = text.EndsWith('\n') ? text[..^1] : text;
        text = text.EndsWith('\r') ? text[..^1] : text;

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
        HomeFiles.CreateOwnerOnlyFolder(_staging);
        HomeFiles.CreateOwnerOnlyFolder(folder);
        var package = Path.Combine(folder, name);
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
        byte[] actual;

        await using (var file = File.OpenRead(partial))
        {
            actual = await SHA256.HashDataAsync(file, ct).ConfigureAwait(false);
        }

        if (!CryptographicOperations.FixedTimeEquals(actual, expected))
        {
            return UpdateInstall.Refused(UpdateRefusal.ChecksumMismatch);
        }

        HomeFiles.MoveWithoutReplacing(partial, package);
        var work = Path.Combine(folder, "work");
        HomeFiles.CreateOwnerOnlyFolder(work);
        var install = await Task.Run(() => _platform.Prepare(package, version, Target, work), ct).ConfigureAwait(false);

        if (install.IsReady)
        {
            progress?.Report(new UpdateProgress(UpdateStage.Installing));
        }

        return install;
    }

    private sealed class Fraction(IProgress<UpdateProgress>? progress) : IProgress<double>
    {
        public void Report(double value) => progress?.Report(new UpdateProgress(UpdateStage.Downloading, value));
    }
}
