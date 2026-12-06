using System.Globalization;
using Keypaste.Core.Clients;
using Keypaste.Infrastructure;

namespace Keypaste.Core.Browser;

/// <summary>Who answers a browser's request for <see cref="HostPlaces.HostName"/>.</summary>
public enum HostState
{
    /// <summary>No manifest is where the browser looks.</summary>
    NotSetUp,

    /// <summary>keypaste's manifest, naming a program that exists.</summary>
    Keypaste,

    /// <summary>keypaste's manifest, naming a program that no longer exists.</summary>
    KeypasteMissing,

    /// <summary>A manifest keypaste did not write.</summary>
    Other,
}

/// <summary>One browser's host and extension.</summary>
/// <param name="Browser">The browser.</param>
/// <param name="State">Who answers it.</param>
/// <param name="Program">The program its manifest names, or the file another program wrote when it names none; null when not set up.</param>
/// <param name="Extension">Whether keypaste's extension is in its profiles.</param>
/// <param name="SharesWith">The other browsers that read the same manifest, which turn on and off with it: LibreWolf and Firefox, and Brave and Chrome on Windows and macOS.</param>
/// <param name="TurnedOff">Whether the person turned it off, so keypaste never sets it up on its own.</param>
public sealed record HostStatus(HostBrowser Browser, HostState State, string? Program, ExtensionState Extension, IReadOnlyList<HostBrowser> SharesWith, bool TurnedOff = false);

/// <summary>What turning a browser's host on or off did.</summary>
public enum HostOutcome
{
    /// <summary>The manifest now names this keypaste.</summary>
    On,

    /// <summary>keypaste's manifest is gone.</summary>
    Off,

    /// <summary>Nothing needed changing.</summary>
    Unchanged,

    /// <summary>Another program's manifest is there, which turning off leaves and turning on replaces only when asked to.</summary>
    LeftOther,

    /// <summary>The change was attempted and did not happen.</summary>
    Failed,
}

/// <summary>What turning a browser's host on or off did.</summary>
/// <param name="Browser">The browser.</param>
/// <param name="Outcome">The outcome.</param>
/// <param name="Replaced">The program another manifest named, which turning on replaced; otherwise null.</param>
/// <param name="Reason">What went wrong, when it failed.</param>
public sealed record HostChange(HostBrowser Browser, HostOutcome Outcome, string? Replaced = null, string? Reason = null);

/// <summary>What one check of the browsers did.</summary>
/// <param name="SetUp">The manifests it wrote or failed to write: where keypaste's extension is installed and no manifest was, or where keypaste's named a keypaste since gone.</param>
/// <param name="TakenOver">The browsers whose manifest was keypaste's and is now another program's, each said once.</param>
public sealed record HostCheck(IReadOnlyList<HostChange> SetUp, IReadOnlyList<HostStatus> TakenOver)
{
    /// <summary>A check that did nothing.</summary>
    public static HostCheck Nothing { get; } = new([], []);
}

/// <summary>
/// Turns keypaste on and off as each browser's host for its extension, at the user-level place the browser reads before a
/// system one: a manifest in its own directory, or on Windows a file under <c>%LOCALAPPDATA%\keypaste</c> that a key under
/// <c>HKCU</c> names.
/// </summary>
/// <remarks>
/// Turning off and keeping current touch only a manifest keypaste wrote, and turning on replaces another program's only when
/// asked to. <see cref="BrowserHostChoices"/> keeps which browsers are keypaste's and which the person turned off, which
/// <see cref="SetUpFound"/> never sets up.
/// </remarks>
public sealed class BrowserHosts
{
    private const UnixFileMode _readable = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead | UnixFileMode.OtherRead;
    private const string _bundled = "/Contents/MacOS/keypaste";

    private readonly HostPlaces _places;
    private readonly IHostRegistry? _registry;
    private readonly HostProgram _named;
    private readonly string _program;
    private readonly string? _choices;
    private readonly Lock _gate = new();

    /// <summary>Initializes the hosts for one user and one program.</summary>
    /// <param name="places">The user's folders.</param>
    /// <param name="registry">The registry on Windows; null elsewhere.</param>
    /// <param name="program">The <c>keypaste</c> a manifest names.</param>
    /// <param name="choices">The <c>browser-hosts.toml</c> that keeps which browsers are keypaste's and which were turned off; null to keep none.</param>
    public BrowserHosts(HostPlaces places, IHostRegistry? registry, HostProgram program, string? choices = null)
    {
        ArgumentNullException.ThrowIfNull(places);
        ArgumentNullException.ThrowIfNull(program);

        // A browser starts a host only from an absolute path.
        if (!Path.IsPathFullyQualified(program.Path))
        {
            throw new ArgumentException($"{program.Path} is not an absolute path", nameof(program));
        }

        if (places.Platform == McpClientPlatform.Windows && registry is null)
        {
            throw new ArgumentException("Windows reads manifests through the registry", nameof(registry));
        }

        _places = places;
        _registry = registry;
        _named = program;
        _program = program.Path;
        _choices = choices;
    }

    /// <summary>Gets the program a manifest names.</summary>
    public string Program => _program;

    /// <summary>Reads each browser's host and extension.</summary>
    /// <returns>The six, in <see cref="HostPlaces.Browsers"/>' order.</returns>
    public IReadOnlyList<HostStatus> Read()
    {
        var turnedOff = Choices()?.TurnedOff;
        return [.. HostPlaces.Browsers.Select(browser => Read(browser, turnedOff))];
    }

    /// <summary>Reads one browser's host and extension.</summary>
    /// <param name="browser">The browser.</param>
    /// <returns>Its status.</returns>
    public HostStatus Read(HostBrowser browser) => Read(browser, Choices()?.TurnedOff);

    /// <summary>Writes keypaste's manifest for <paramref name="browser"/>, over another program's only when <paramref name="replace"/> says to.</summary>
    /// <param name="browser">The browser.</param>
    /// <param name="replace">Whether the person agreed to replace another program's manifest, which keypaste cannot put back.</param>
    /// <returns>What happened, naming the program a replaced manifest named; <see cref="HostOutcome.LeftOther"/> when another program's is there and was not to be replaced.</returns>
    public HostChange TurnOn(HostBrowser browser, bool replace = false)
    {
        lock (_gate)
        {
            var (state, program) = Inspect(browser);
            var change = state switch
            {
                HostState.Keypaste when string.Equals(program, _program, StringComparison.Ordinal) => new HostChange(browser, HostOutcome.Unchanged),
                HostState.Other when !replace => new HostChange(browser, HostOutcome.LeftOther, Replaced: program),
                HostState.Other => Replacing(Write(browser), program),
                _ => Write(browser),
            };

            if (change.Outcome is HostOutcome.On or HostOutcome.Unchanged)
            {
                Choose(browser, on: true);
            }

            return change;
        }
    }

    /// <summary>Removes keypaste's manifest for <paramref name="browser"/>, and only keypaste's, and keeps the browser turned off.</summary>
    /// <param name="browser">The browser.</param>
    /// <returns>What happened.</returns>
    public HostChange TurnOff(HostBrowser browser)
    {
        lock (_gate)
        {
            var (state, program) = Inspect(browser);
            var change = state switch
            {
                HostState.NotSetUp => new HostChange(browser, HostOutcome.Unchanged),
                HostState.Other => new HostChange(browser, HostOutcome.LeftOther, Replaced: program),
                _ => Remove(browser),
            };

            if (change.Outcome != HostOutcome.Failed)
            {
                Choose(browser, on: false);
            }

            return change;
        }
    }

    /// <summary>
    /// Sets up each browser keypaste's extension is installed in: writes keypaste's manifest where none is and the person did not
    /// turn the browser off, re-points one of keypaste's naming a keypaste since gone, and finds each browser another program took from keypaste.
    /// </summary>
    /// <returns>What it wrote and what it found taken; nothing while <c>browser-hosts.toml</c> cannot be read, so nothing is set up on a guess.</returns>
    /// <remarks>Another program's manifest is never replaced here.</remarks>
    public HostCheck SetUpFound()
    {
        lock (_gate)
        {
            if (Choices() is not { } choices)
            {
                return HostCheck.Nothing;
            }

            var kept = choices;
            var setUp = new List<HostChange>();
            var takenOver = new List<HostStatus>();

            foreach (var slot in HostPlaces.Browsers.Where(browser => _places.Slot(browser) == browser))
            {
                var together = _places.SharingSlot(slot);
                var (state, _) = Inspect(slot);

                if (state == HostState.Keypaste)
                {
                    kept = kept.WithSetUp(together, setUp: true);
                }
                else if (state == HostState.Other)
                {
                    if (kept.SetUp.Contains(slot))
                    {
                        takenOver.Add(Read(slot, kept.TurnedOff));
                    }

                    kept = kept.WithSetUp(together, setUp: false);
                }
                else if (!kept.TurnedOff.Contains(slot)
                    && (state == HostState.KeypasteMissing || together.Any(browser => ExtensionPresence.Of(_places, browser) == ExtensionState.Installed)))
                {
                    var written = Write(slot);
                    setUp.Add(written);
                    kept = kept.WithSetUp(together, setUp: written.Outcome == HostOutcome.On);
                }
                else if (state == HostState.NotSetUp)
                {
                    kept = kept.WithSetUp(together, setUp: false);
                }
            }

            if (_choices is not null && !kept.Holds(choices))
            {
                _ = kept.Save(_choices);
            }

            return new HostCheck(setUp, takenOver);
        }
    }

    /// <summary>
    /// What <see cref="SetUpFound"/> reads, from file attributes and registry values alone: it differs whenever a check could
    /// find something new, so a check every few seconds opens no file while this stays the same.
    /// </summary>
    /// <returns>A text to compare with the last one, and for nothing else.</returns>
    public string Glance()
    {
        var seen = new StringBuilder();

        foreach (var slot in HostPlaces.Browsers.Where(browser => _places.Slot(browser) == browser))
        {
            var file = _registry is null ? _places.ManifestFile(slot) : _registry.Read(_places.RegistryKey(slot));
            seen.Append(file).Append('|').Append(Stat(file)).Append('\n');
        }

        foreach (var browser in HostPlaces.Browsers)
        {
            seen.Append(ExtensionPresence.Of(_places, browser)).Append('\n');
        }

        return seen.Append(Stat(_choices)).Append('|').Append(Stat(_program)).ToString();
    }

    /// <summary>Re-points each manifest of keypaste's that names a program that is gone or another copy of the app, as each start of the app does.</summary>
    /// <returns>The browsers whose manifest was rewritten.</returns>
    public IReadOnlyList<HostBrowser> KeepCurrent()
    {
        lock (_gate)
        {
            return Repointed();
        }
    }

    private static HostChange Replacing(HostChange written, string? replaced) =>
        written.Outcome == HostOutcome.On ? written with { Replaced = replaced } : written;

    private static string Stat(string? file)
    {
        if (file is null)
        {
            return "none";
        }

        try
        {
            var info = new FileInfo(file);
            return info.Exists ? string.Create(CultureInfo.InvariantCulture, $"{info.Length}@{info.LastWriteTimeUtc.Ticks}") : "absent";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return "unreadable";
        }
    }

    private HostStatus Read(HostBrowser browser, IReadOnlySet<HostBrowser>? turnedOff)
    {
        var (state, program) = Inspect(browser);
        return new HostStatus(browser, state, program, ExtensionPresence.Of(_places, browser), [.. _places.SharingSlot(browser).Where(other => other != browser)], turnedOff?.Contains(browser) == true);
    }

    private BrowserHostChoices? Choices() => _choices is null ? BrowserHostChoices.None : BrowserHostChoices.Load(_choices);

    // An unreadable file is left as it is: the person's change still happens, and is not kept over what the file held.
    private void Choose(HostBrowser browser, bool on)
    {
        if (_choices is null || BrowserHostChoices.Load(_choices) is not { } choices)
        {
            return;
        }

        var together = _places.SharingSlot(browser);
        var chosen = choices.WithTurnedOff(together, !on).WithSetUp(together, on);

        if (!chosen.Holds(choices))
        {
            _ = chosen.Save(_choices);
        }
    }

    private List<HostBrowser> Repointed()
    {
        var rewritten = new List<HostBrowser>();

        foreach (var browser in HostPlaces.Browsers.Where(browser => _places.Slot(browser) == browser))
        {
            var (state, program) = Inspect(browser);
            var stale = state == HostState.KeypasteMissing
                || (state == HostState.Keypaste && program != _program && program!.EndsWith(_bundled, StringComparison.Ordinal));

            if (stale && Write(browser).Outcome == HostOutcome.On)
            {
                rewritten.Add(browser);
            }
        }

        return rewritten;
    }

    private (HostState State, string? Program) Inspect(HostBrowser browser)
    {
        var slot = _places.Slot(browser);
        var ours = _places.ManifestFile(slot);
        var file = ours;

        if (_registry is not null)
        {
            file = _registry.Read(_places.RegistryKey(slot));

            if (file is null)
            {
                return (HostState.NotSetUp, null);
            }

            if (ours is null || !IsAt(file, ours))
            {
                return (HostState.Other, ReadFile(slot, file)?.Program ?? file);
            }
        }

        if (file is null || !File.Exists(file))
        {
            return (_registry is null ? HostState.NotSetUp : HostState.Other, _registry is null ? null : file);
        }

        return ReadFile(slot, file) switch
        {
            { IsKeypaste: true, Program: var program } => (File.Exists(program) ? HostState.Keypaste : HostState.KeypasteMissing, program),
            var other => (HostState.Other, other?.Program ?? file),
        };
    }

    // Windows paths compare without case; a value that is no path at all names some other file.
    private static bool IsAt(string named, string ours)
    {
        try
        {
            return string.Equals(Path.GetFullPath(named), ours, StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return false;
        }
    }

    private static ReadManifest? ReadFile(HostBrowser slot, string file)
    {
        try
        {
            var info = new FileInfo(file);
            return info.Exists && info.Length <= HostManifest.MaximumLength ? HostManifest.Read(slot, File.ReadAllBytes(file)) : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return null;
        }
    }

    private HostChange Write(HostBrowser browser)
    {
        var slot = _places.Slot(browser);

        if (_places.ManifestFile(slot) is not { } file)
        {
            return new HostChange(browser, HostOutcome.Failed, Reason: "the folder the browser reads its manifests from is unknown");
        }

        if (_named.Prepare?.Invoke() is { } unprepared)
        {
            return new HostChange(browser, HostOutcome.Failed, Reason: unprepared);
        }

        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            AtomicFile.Write(file, HostManifest.Document(slot, _program), _readable);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new HostChange(browser, HostOutcome.Failed, Reason: ex.Message);
        }

        return _registry is null || _registry.Write(_places.RegistryKey(slot), file)
            ? new HostChange(browser, HostOutcome.On)
            : new HostChange(browser, HostOutcome.Failed, Reason: $"HKCU\\{_places.RegistryKey(slot)} could not be written");
    }

    private HostChange Remove(HostBrowser browser)
    {
        var slot = _places.Slot(browser);

        if (_registry is not null && !_registry.Delete(_places.RegistryKey(slot)))
        {
            return new HostChange(browser, HostOutcome.Failed, Reason: $"HKCU\\{_places.RegistryKey(slot)} could not be removed");
        }

        try
        {
            File.Delete(_places.ManifestFile(slot)!);
            return new HostChange(browser, HostOutcome.Off);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new HostChange(browser, HostOutcome.Failed, Reason: ex.Message);
        }
    }
}
