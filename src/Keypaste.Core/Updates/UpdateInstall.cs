namespace Keypaste.Core.Updates;

/// <summary>Why an update was not installed. Each leaves the running app as it was.</summary>
public enum UpdateRefusal
{
    /// <summary>dl.keypaste.com did not answer with the release, its checksum or the whole package.</summary>
    Unreachable,

    /// <summary>The package's SHA-256 is not the one the release published, or the published checksum does not read.</summary>
    ChecksumMismatch,

    /// <summary>The package is not intact signed keypaste code.</summary>
    SignatureInvalid,

    /// <summary>The package is signed by someone other than the running app's developer.</summary>
    WrongPublisher,

    /// <summary>The running app carries no signature to compare an update's with.</summary>
    UnsignedRunningCopy,

    /// <summary>Apple has not notarized the package's app.</summary>
    NotNotarized,

    /// <summary>The package is not a later version than the running app.</summary>
    NotNewer,

    /// <summary>The feed no longer names the release offered, as after a withdrawn release (docs/RELEASE.md).</summary>
    NoLongerOffered,

    /// <summary>keypaste could not write beside the installed app to put the update in place.</summary>
    CannotReplace,

    /// <summary>This account may not change the installed Mac app or its folder, so only an administrator can update it; found before anything downloads.</summary>
    NeedsAdministrator,
}

/// <summary>Where an update is.</summary>
public enum UpdateStage
{
    /// <summary>Fetching the package.</summary>
    Downloading,

    /// <summary>Checking the package's checksum and signature.</summary>
    Verifying,

    /// <summary>Putting the update in place.</summary>
    Installing,
}

/// <summary>How far an update has come.</summary>
/// <param name="Stage">What it is doing.</param>
/// <param name="Fraction">How much of the download is done, from 0 to 1, while downloading a package whose size is known.</param>
public readonly record struct UpdateProgress(UpdateStage Stage, double? Fraction = null);

/// <summary>What readying an update came to: refused, or verified and waiting for the app to quit into it.</summary>
public sealed class UpdateInstall
{
    private readonly Action<int, bool>? _finish;
    private readonly Action? _discard;

    private UpdateInstall(UpdateRefusal? refusal, Action<int, bool>? finish, Action? discard = null)
    {
        Refusal = refusal;
        _finish = finish;
        _discard = discard;
    }

    /// <summary>Why it was refused, or null once it is ready.</summary>
    public UpdateRefusal? Refusal { get; }

    /// <summary>Whether everything was checked and the update waits only for the app to quit; the installed app is still as it was.</summary>
    public bool IsReady => Refusal is null;

    /// <summary>Starts what puts the update in place once process <paramref name="processId"/> has ended.</summary>
    /// <param name="processId">The running app's process, which quits next.</param>
    /// <param name="reopen">Whether the new version then opens: after Update now, but not after a quit.</param>
    /// <exception cref="InvalidOperationException">The update was refused.</exception>
    public void Finish(int processId, bool reopen) =>
        (_finish ?? throw new InvalidOperationException("a refused update has nothing to finish"))(processId, reopen);

    /// <summary>Removes what was readied, for an install the app will not quit into after all.</summary>
    public void Discard() => _discard?.Invoke();

    internal static UpdateInstall Refused(UpdateRefusal refusal) => new(refusal, null);

    internal static UpdateInstall Ready(Action<int, bool> finish, Action? discard = null) => new(null, finish, discard);
}
