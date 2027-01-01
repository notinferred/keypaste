using System.Reflection;
using System.Runtime.CompilerServices;
using Keypaste.Core.CrashReports;
using Keypaste.Core.Home;
using Keypaste.Core.Upgrades;
using Keypaste.Desktop.Navigation;
using Keypaste.Desktop.Preferences;
using Keypaste.Desktop.Session;

namespace Keypaste.Desktop;

/// <summary>
/// The desktop app's crash reports for one run: the hooks that catch what nothing else did, the reports kept until the person
/// turns Settings' switch off, the run marker and the sender.
/// </summary>
/// <remarks>
/// Nothing is kept or sent once <c>app.toml</c> says so, or while it can't be read. Every report is
/// <see cref="CrashScrubber"/>'s; this adds only when it failed, how long the app had run and the screen's name. Nothing
/// here throws: a report that cannot be made or kept is lost, and the app carries on or ends as it would have.
/// </remarks>
internal sealed class CrashReporting : IDisposable
{
    /// <summary>The assembly metadata only package.yml's packages carry, naming api.keypaste.com.</summary>
    internal const string EndpointMetadata = "KeypasteCrashEndpoint";

    private readonly DesktopPreferences _preferences;
    private readonly CrashOutbox _outbox;
    private readonly TimeProvider _clock;
    private readonly long _started;
    private readonly Func<HttpMessageHandler>? _transport;
    private bool _running;
    private readonly Lock _gate = new();
    private readonly ConditionalWeakTable<Exception, object> _reported = new();
    private HttpMessageHandler? _handler;
    private CancellationTokenSource? _sending;
    private string? _screen;
    private bool _hooked;
    private bool _disposed;

    /// <summary>Reports for one home.</summary>
    /// <param name="home">The value of <c>KEYPASTE_HOME</c>, or null for the default home.</param>
    /// <param name="preferences">The <c>app.toml</c> the app runs from, which holds the switch.</param>
    /// <param name="endpoint">Where reports go, from <see cref="EndpointFor"/>; null sends none.</param>
    /// <param name="clock">The clock reports are dated and the sender's passes timed on.</param>
    /// <param name="transport">Makes what the sender's transport sends over in place of the internet; none outside a test.</param>
    internal CrashReporting(
        string? home,
        DesktopPreferences preferences,
        Uri? endpoint,
        TimeProvider? clock = null,
        Func<HttpMessageHandler>? transport = null)
    {
        ArgumentNullException.ThrowIfNull(preferences);

        _preferences = preferences;
        _clock = clock ?? TimeProvider.System;
        _outbox = new CrashOutbox(KeypasteHome.CrashReportsPath(home), _clock);
        _started = _clock.GetTimestamp();
        _transport = transport;
        Endpoint = endpoint;
        _preferences.Changed += OnPreferencesChanged;
    }

    /// <summary>The reports of the process the app's start runs, sent where this build and <c>KEYPASTE_CRASH_URL</c> say.</summary>
    internal static CrashReporting ForThisProcess(string? home, DesktopPreferences preferences) =>
        new(
            home,
            preferences,
            EndpointFor(Environment.GetEnvironmentVariable(CrashSender.EnvironmentVariable), PackagedEndpoint(typeof(CrashReporting).Assembly)));

    /// <summary>Where reports go, or null where nothing is sent.</summary>
    internal Uri? Endpoint { get; }

    internal string Folder => _outbox.Folder;

    /// <summary>Whether reports are kept and sent, which they are until the person turns them off.</summary>
    internal bool IsOn => _preferences.Current.SendCrashReports != false;

    /// <summary>Whether the sender that posts waiting reports to <see cref="Endpoint"/> is running.</summary>
    internal bool HasSender => _sending is not null;

    /// <summary>The app's name for the screen open, which a report carries.</summary>
    internal string? Screen
    {
        get => Volatile.Read(ref _screen);
        set => Volatile.Write(ref _screen, value);
    }

    /// <summary>Where reports go: the loopback server <c>KEYPASTE_CRASH_URL</c> names in any build, else what the package names, else nowhere.</summary>
    /// <param name="fromEnvironment">The variable's value.</param>
    /// <param name="packaged">What <see cref="PackagedEndpoint"/> found.</param>
    internal static Uri? EndpointFor(string? fromEnvironment, Uri? packaged) =>
        string.IsNullOrEmpty(fromEnvironment) ? packaged
        : CrashSender.TryResolveEndpoint(fromEnvironment, out var loopback) ? loopback
        : null;

    /// <summary>api.keypaste.com when the assembly is one package.yml packaged, which names it in <see cref="EndpointMetadata"/>; otherwise null.</summary>
    internal static Uri? PackagedEndpoint(Assembly assembly)
    {
        ArgumentNullException.ThrowIfNull(assembly);

        var named = assembly.GetCustomAttributes<AssemblyMetadataAttribute>().FirstOrDefault(metadata => metadata.Key == EndpointMetadata)?.Value;

        return Uri.TryCreate(named, UriKind.Absolute, out var uri) && uri.AbsoluteUri == CrashSender.KeypasteApi.AbsoluteUri
            ? CrashSender.KeypasteApi
            : null;
    }

    /// <summary>A screen's name as a report carries it, the place the person sees.</summary>
    internal static string ScreenOf(DestinationKind kind) => kind switch
    {
        DestinationKind.Entries => "items",
        DestinationKind.EnvSets => "projects",
        DestinationKind.AgentActivity => "agents",
        DestinationKind.Log => "activity",
        DestinationKind.Settings => "settings",
        DestinationKind.Recommendations => "recommendations",
        DestinationKind.Trash => "trash",
        DestinationKind.Sharing => "share-links",
        DestinationKind.Diagnostics => "diagnostics",
        DestinationKind.Suggestions => "suggestions",
        _ => "other",
    };

    /// <summary>Takes Settings' switch.</summary>
    /// <param name="send">Whether to send reports.</param>
    /// <returns>Why it was not saved, or null once it is (<see cref="DesktopPreferences.Update"/>).</returns>
    internal string? SetSending(bool send)
    {
        var why = _preferences.Update(settings => settings with { SendCrashReports = send });
        Apply(takeEnded: false);
        return why;
    }

    /// <summary>
    /// Starts the run: while on, an earlier run that ended with nothing able to report it is reported, the marker is set and
    /// the sender started; once they are switched off, whatever waits is deleted.
    /// </summary>
    internal void Start()
    {
        _running = true;
        Apply(takeEnded: true);
    }

    /// <summary>Catches what nothing else does in this process: an exception on a thread but the UI's, whose own handler the app sets, and a failed task nobody awaited.</summary>
    /// <remarks>Only the app's start calls this, since the hooks are the process's and a test's process is shared.</remarks>
    internal void Hook()
    {
        lock (_gate)
        {
            if (_hooked || _disposed)
            {
                return;
            }

            _hooked = true;
            AppDomain.CurrentDomain.UnhandledException += OnUnhandled;
            TaskScheduler.UnobservedTaskException += OnUnobserved;
            HookUpgrades();
        }
    }

    /// <summary>Keeps a report of each error nobody expected in a vault's conversion, which its caller answers as a failure, until disposed.</summary>
    /// <remarks>One place for the process, as <see cref="Hook"/>'s are, since an import has no session.</remarks>
    internal void HookUpgrades() => VaultUpgrade.Unexpected = OnUpgradeStopped;

    private bool OnUpgradeStopped(Exception exception) => Unexpected(exception, CrashSites.UpgradeSite);

    /// <summary>Keeps a report of an exception nothing caught.</summary>
    /// <returns>Whether a report was kept.</returns>
    internal bool Crash(Exception exception)
    {
        Remember(exception);
        return Keep(() => CrashScrubber.Crash(exception, Context()));
    }

    /// <summary>Keeps a report of an exception a catch-everything block caught at <paramref name="site"/>, one of this class's constants.</summary>
    /// <returns>Whether a report was kept.</returns>
    internal bool Unexpected(Exception exception, string site)
    {
        Remember(exception);
        return Keep(() => CrashScrubber.Unexpected(exception, site, Context()));
    }

    /// <summary>The reports waiting, oldest first.</summary>
    internal IReadOnlyList<CrashReport> Waiting() => _outbox.Waiting();

    /// <summary>Deletes a waiting report, as Diagnostics' Delete does.</summary>
    /// <returns>Whether it no longer waits as it was.</returns>
    internal bool Delete(CrashReport report) => _outbox.Remove(report);

    /// <summary>Ends the run cleanly: the hooks come off, sending stops without waiting, and the marker goes.</summary>
    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            _preferences.Changed -= OnPreferencesChanged;

            if (VaultUpgrade.Unexpected == OnUpgradeStopped)
            {
                VaultUpgrade.Unexpected = null;
            }

            if (_hooked)
            {
                AppDomain.CurrentDomain.UnhandledException -= OnUnhandled;
                TaskScheduler.UnobservedTaskException -= OnUnobserved;
            }

            StopSending();

            _outbox.ClearRunning();
        }
    }

    private void OnPreferencesChanged(object? sender, EventArgs e)
    {
        // Only a run already started has a sender to stop or start again.
        if (_running)
        {
            Apply(takeEnded: false);
        }
    }

    private void Apply(bool takeEnded)
    {
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            if (IsOn)
            {
                if (takeEnded && _outbox.TakeEndedRun() is { } ended)
                {
                    _outbox.Add(ended);
                }

                _outbox.MarkRunning();

                // Offline mode keeps what waits, for when it is off.
                if (_preferences.Internet.IsOffline)
                {
                    StopSending();
                }
                else
                {
                    StartSending();
                }

                return;
            }

            StopSending();
            _outbox.Clear();
        }
    }

    private void StartSending()
    {
        if (_sending is not null || Endpoint is not { } endpoint)
        {
            return;
        }

#pragma warning disable RS0030 // The crash client's transport.
        _handler = _transport is null ? CrashSender.CreateTransport(_preferences.Internet) : _preferences.Internet.Over(_transport());
#pragma warning restore RS0030
        _sending = new CancellationTokenSource();

        // Its first await is the 30-second wait, and every await after it leaves the calling thread, the UI's included.
        _ = new CrashSender(_handler, endpoint, _outbox, _clock).RunAsync(_sending.Token);
    }

    private void StopSending()
    {
        _sending?.Cancel();
        _sending?.Dispose();
        _sending = null;
#pragma warning disable RS0030 // The crash client's transport.
        _handler?.Dispose();
#pragma warning restore RS0030
        _handler = null;
    }

    private bool Keep(Func<CrashReport> report)
    {
        if (!IsOn)
        {
            return false;
        }

        try
        {
            return _outbox.Add(report());
        }
        catch (Exception)
        {
            // A report that cannot be made is lost; the failure it would have described goes on as it would have.
            return false;
        }
    }

    private CrashContext Context() => new(_clock.GetUtcNow(), _clock.GetElapsedTime(_started), Screen);

    /// <summary>What <see cref="Hook"/> has an exception off the UI thread do: keep its report, which then stands for the run's end.</summary>
    /// <remarks><c>internal</c> so a test runs it as the runtime does, which a test process cannot survive.</remarks>
    internal void OnUnhandled(object? sender, UnhandledExceptionEventArgs e)
    {
        ArgumentNullException.ThrowIfNull(e);

        // The next start makes no second report from the marker.
        if (e.ExceptionObject is Exception exception && Crash(exception) && e.IsTerminating)
        {
            _outbox.ClearRunning();
        }
    }

    /// <summary>What <see cref="Hook"/> has a failed task nobody awaited do: keep its report, and the app runs on.</summary>
    /// <remarks>
    /// Work posted to the UI thread that throws is the run's crash, and the dispatcher also faults that work's task
    /// with the same exception, which nobody awaits; a task whose every exception was reported already is that crash
    /// again, so it is not reported twice.
    /// </remarks>
    internal void OnUnobserved(object? sender, UnobservedTaskExceptionEventArgs e)
    {
        ArgumentNullException.ThrowIfNull(e);

        if (e.Exception.InnerExceptions.Count > 0 && e.Exception.InnerExceptions.All(Reported))
        {
            e.SetObserved();
            return;
        }

        Keep(() => CrashScrubber.UnobservedTask(e.Exception, Context()));
    }

    private void Remember(Exception exception) => _reported.AddOrUpdate(exception, _reported);

    private bool Reported(Exception exception) => _reported.TryGetValue(exception, out _);
}
