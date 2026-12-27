using System.Globalization;
using Keypaste.Core.Install;

namespace Keypaste.Core.Ownership;

/// <summary>What came of starting the app for a request that found keypaste closed.</summary>
public enum ClosedAppOutcome
{
    /// <summary>Nothing was started: no app is installed with this one, an app already runs, or keypaste was uninstalled, which the reason then says; the requester goes on as with no app.</summary>
    NotStarted = 0,

    /// <summary>The app listens for the vault now, so the requester waits on its unlock screen.</summary>
    Appeared = 1,

    /// <summary>The start failed, or the app did not listen for the vault in time: the requester is refused with the reason (SECURITY.md law 7).</summary>
    Failed = 2,

    /// <summary>The app was started, or a start was under way, and nothing waited for it to listen; the start itself waits on it.</summary>
    Started = 3,
}

/// <summary>A request's start of the app: what starts it, and the vault the request is for, which the app opens at.</summary>
/// <param name="App">What starts the app installed with the requester.</param>
/// <param name="Vault">The vault's path.</param>
public sealed record ClosedAppStart(ClosedApp App, string Vault);

/// <summary>
/// Starts keypaste's desktop app, installed with this program, for a request that found no keypaste running (S-0008c), and waits for it
/// to listen for the request's vault at its unlock.
/// </summary>
/// <remarks>
/// <para>
/// A start opens no vault, asks for no password and counts as no unlock: the app opens at its unlock screen, its field asleep, as any
/// same-user program could open it (THREATS.md T-81). An app already running is never started again, and each requester kind starts it
/// for a vault at most once every <see cref="StartsAtMostEvery"/>, so a loop cannot spawn starts; one under way is waited on instead.
/// </para>
/// <para>
/// Nothing is started while the home's claim is held, listening or not, nor while <see cref="UninstalledMark"/> is there, so neither
/// <c>keypaste uninstall</c> nor the files a package removes after it can be raced into setting keypaste up again. A claim held without
/// listening is waited on; once it is let go with no mark left, the app is started as for keypaste closed.
/// </para>
/// <para>
/// The stamp of each start is a file under the home's <c>sessions</c> folder holding its time and whether it failed, since each command typed in a
/// terminal is a new process.
/// </para>
/// </remarks>
public sealed class ClosedApp
{
    /// <summary>How often, at most, one kind of requester starts the app for one vault.</summary>
    public static readonly TimeSpan StartsAtMostEvery = TimeSpan.FromSeconds(30);

    /// <summary>How long a started app has to listen for the vault before the request is refused.</summary>
    public static readonly TimeSpan AppearsWithin = WaitingToUnlock.Expiry;

    /// <summary>How often a requester looks for the started app's endpoint.</summary>
    public static readonly TimeSpan Poll = TimeSpan.FromMilliseconds(250);

    private const string _stampPrefix = "app-start-";
    private const string _failedMark = "failed";

    private readonly IAppStarter _starter;
    private readonly string _home;
    private readonly TimeProvider _clock;

    /// <summary>Starts the app through <paramref name="starter"/> for requests in <paramref name="home"/>.</summary>
    /// <param name="starter">What starts the app installed with this program.</param>
    /// <param name="home">keypaste's home, where a running app's endpoint is named and each start is stamped.</param>
    /// <param name="clock">The clock starts are limited and waited on.</param>
    public ClosedApp(IAppStarter starter, string home, TimeProvider clock)
    {
        ArgumentNullException.ThrowIfNull(starter);
        ArgumentException.ThrowIfNullOrEmpty(home);
        ArgumentNullException.ThrowIfNull(clock);

        _starter = starter;
        _home = home;
        _clock = clock;
    }

    /// <summary>The app installed with this process for requests in <paramref name="home"/>, or null where none is installed with it.</summary>
    /// <param name="home">keypaste's home.</param>
    /// <returns>The starter, or null for a command installed alone.</returns>
    public static ClosedApp? ForThisProcess(string home) =>
        InstalledApp.ForThisProcess() is { } app ? new ClosedApp(app, home, TimeProvider.System) : null;

    /// <summary>Starts the app, unless one runs, and waits until it listens on one of <paramref name="endpoints"/>.</summary>
    /// <param name="endpoints">Where the app listens for the request's vault while it is locked; any one will do.</param>
    /// <param name="limited">What one start is limited for, such as the requester's kind and the vault's endpoint.</param>
    /// <param name="vault">The vault the request is for, which the started app opens at.</param>
    /// <param name="cancellationToken">Ends the wait.</param>
    /// <returns>What came of it, with the reason when it failed.</returns>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> was cancelled.</exception>
    public async Task<(ClosedAppOutcome Outcome, string Reason)> StartAsync(IReadOnlyList<string> endpoints, string limited, string vault, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(endpoints);
        ArgumentException.ThrowIfNullOrEmpty(limited);
        ArgumentException.ThrowIfNullOrEmpty(vault);

        if (endpoints.Count == 0)
        {
            return (ClosedAppOutcome.NotStarted, string.Empty);
        }

        var (outcome, reason, deadline, onHolder) = Start(limited, vault, waits: true);

        if (outcome != ClosedAppOutcome.Started)
        {
            return (outcome, reason);
        }

        while (true)
        {
            if (await AppearedAsync(endpoints, cancellationToken).ConfigureAwait(false))
            {
                return (ClosedAppOutcome.Appeared, string.Empty);
            }

            if (UninstalledMark.IsLeft(_home))
            {
                return (ClosedAppOutcome.NotStarted, UninstalledMark.Reason);
            }

            // The holder let the claim go without listening, as an unfinished uninstall or an app that failed to start does.
            if (onHolder && !AppClaim.IsTaken(_home))
            {
                (outcome, reason, deadline, onHolder) = Start(limited, vault, waits: true);

                if (outcome != ClosedAppOutcome.Started)
                {
                    return (outcome, reason);
                }

                continue;
            }

            if (_clock.GetUtcNow() >= deadline)
            {
                return (ClosedAppOutcome.Failed, onHolder
                    ? string.Create(CultureInfo.InvariantCulture, $"keypaste was not started: another keypaste process held its home for {AppearsWithin.TotalSeconds:0} seconds without opening at this vault's unlock")
                    : string.Create(CultureInfo.InvariantCulture, $"keypaste was started but did not open at this vault's unlock within {AppearsWithin.TotalSeconds:0} seconds"));
            }

            await Task.Delay(Poll, _clock, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>Whether the app is there on one of the endpoints; the file an app ended by force left on macOS and Linux is no app, so the wait goes on until the started one listens.</summary>
    private static async ValueTask<bool> AppearedAsync(IReadOnlyList<string> endpoints, CancellationToken cancellationToken)
    {
        foreach (var endpoint in endpoints)
        {
            if (await VaultConnection.AnswersAsync(endpoint, cancellationToken).ConfigureAwait(false) is not (false, false))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Starts the app, unless one runs or a start is under way, and returns at once.</summary>
    /// <param name="limited">What one start is limited for, such as the requester's kind and the vault's endpoint.</param>
    /// <param name="vault">The vault the request is for, which the started app opens at; null where there is no vault yet, which opens it on its first page.</param>
    /// <returns><see cref="ClosedAppOutcome.Started"/>, <see cref="ClosedAppOutcome.NotStarted"/>, or a failure with its reason, also while a failed start still holds back the next.</returns>
    public (ClosedAppOutcome Outcome, string Reason) StartWithoutWaiting(string limited, string? vault)
    {
        ArgumentException.ThrowIfNullOrEmpty(limited);

        var (outcome, reason, _, _) = Start(limited, vault, waits: false);
        return (outcome, reason);
    }

    // Started also for a start under way, whose own deadline the requester then waits to; OnHolder when it is only the claim's holder that is waited on.
    private (ClosedAppOutcome Outcome, string Reason, DateTimeOffset Deadline, bool OnHolder) Start(string limited, string? vault, bool waits)
    {
        var now = _clock.GetUtcNow();

        if (AppClaim.IsHeld(_home))
        {
            return (ClosedAppOutcome.NotStarted, string.Empty, now, false);
        }

        if (UninstalledMark.IsLeft(_home))
        {
            return (ClosedAppOutcome.NotStarted, UninstalledMark.Reason, now, false);
        }

        // Held without listening: an app still starting, or keypaste uninstall, whose mark ends the wait.
        if (AppClaim.IsTaken(_home))
        {
            return (ClosedAppOutcome.Started, string.Empty, now + AppearsWithin, true);
        }

        var stamp = StampPath(limited);

        // A start under way, this requester's own or its kind's, is waited on, never repeated.
        if (LastStart(stamp) is { } last && now - last.At < StartsAtMostEvery && now >= last.At)
        {
            // A requester that waits still finds an app the person opens meanwhile; one that doesn't would be told of an app that never comes.
            return last.Failed && !waits
                ? (ClosedAppOutcome.Failed, string.Create(CultureInfo.InvariantCulture, $"keypaste could not be started, and is tried again {StartsAtMostEvery.TotalSeconds:0} seconds after that"), now, false)
                : (ClosedAppOutcome.Started, string.Empty, last.At + AppearsWithin, false);
        }

        // Stamped before the start, so a request that comes while it is under way starts no second one.
        Stamp(stamp, now, failed: false);

        if (_starter.Start(vault) is { } failure)
        {
            Stamp(stamp, now, failed: true);
            return (ClosedAppOutcome.Failed, $"keypaste could not be started: {failure}", now, false);
        }

        return (ClosedAppOutcome.Started, string.Empty, now + AppearsWithin, false);
    }

    private string StampPath(string limited)
    {
        var key = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(limited)))[..16];
        return Path.Combine(_home, VaultClaim.DirectoryName, _stampPrefix + key);
    }

    private static (DateTimeOffset At, bool Failed)? LastStart(string stamp)
    {
        try
        {
            var parts = File.ReadAllText(stamp).Split(' ');
            return DateTimeOffset.TryParse(parts[0], CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var at) ? (at, parts is [_, _failedMark]) : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    // A stamp that cannot be written limits nothing more than the app's own single start does.
    private static void Stamp(string stamp, DateTimeOffset at, bool failed)
    {
        try
        {
            HomeFiles.CreateOwnerOnlyFolder(Path.GetDirectoryName(stamp)!);
            var time = at.ToString("O", CultureInfo.InvariantCulture);
            HomeFiles.Replace(stamp, Encoding.UTF8.GetBytes(failed ? $"{time} {_failedMark}" : time));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Unstamped, a later request may start it again, which a running app's single start then turns away.
        }
    }
}
