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
/// <param name="GaveUp">
/// Why it left something to the next check: another keypaste held <c>browser-hosts.toml</c>, the file could not be read or
/// written, or a manifest could not be read twice over; null when it looked at everything.
/// </param>
public sealed record HostCheck(IReadOnlyList<HostChange> SetUp, IReadOnlyList<HostStatus> TakenOver, string? GaveUp = null)
{
    /// <summary>Whether it looked at everything, so a check with nothing changed since need not run again.</summary>
    public bool Complete => GaveUp is null;

    /// <summary>A check that did nothing, and why.</summary>
    /// <param name="reason">Why it gave up.</param>
    /// <returns>The check.</returns>
    public static HostCheck Nothing(string reason) => new([], [], reason);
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

    /// <summary>The clock a change's wait for another keypaste to let go of <c>browser-hosts.toml</c> runs on.</summary>
    public TimeProvider Clock { get; init; } = TimeProvider.System;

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
    /// <param name="replacing">The program the person saw and agreed to replace; another one there now is left. Null to replace whichever is there.</param>
    /// <param name="waits">Whether to wait a moment for another keypaste changing the same settings; false fails at once, as a screen that must not freeze does.</param>
    /// <returns>What happened, naming the program a replaced manifest named; <see cref="HostOutcome.LeftOther"/> when another program's is there and was not to be replaced.</returns>
    public HostChange TurnOn(HostBrowser browser, bool replace = false, string? replacing = null, bool waits = true) => Changing(browser, waits, () =>
    {
        var seen = Inspect(browser);
        var change = seen.State switch
        {
            HostState.Keypaste when string.Equals(seen.Program, _program, StringComparison.Ordinal) => new HostChange(browser, HostOutcome.Unchanged),
            HostState.Other when !replace || (replacing is not null && !string.Equals(seen.Program, replacing, StringComparison.Ordinal)) =>
                new HostChange(browser, HostOutcome.LeftOther, Replaced: seen.Program),
            HostState.Other => Replacing(Write(browser, fresh: false), seen.Program),
            HostState.NotSetUp => Write(browser, fresh: true),
            _ => Write(browser, fresh: false),
        };

        if (change.Outcome is HostOutcome.On or HostOutcome.Unchanged)
        {
            Choose(browser, on: true);
        }

        return change;
    });

    /// <summary>Removes keypaste's manifest for <paramref name="browser"/>, and only keypaste's, and keeps the browser turned off.</summary>
    /// <param name="browser">The browser.</param>
    /// <param name="waits">Whether to wait a moment for another keypaste changing the same settings; false fails at once.</param>
    /// <returns>What happened.</returns>
    public HostChange TurnOff(HostBrowser browser, bool waits = true) => Changing(browser, waits, () =>
    {
        var seen = Inspect(browser);
        var change = seen.State switch
        {
            // On Windows a key left naming keypaste's own file, which is gone, is removed with it.
            HostState.NotSetUp when _registry?.Read(_places.RegistryKey(browser)) is not null => Remove(browser),
            HostState.NotSetUp => new HostChange(browser, HostOutcome.Unchanged),
            HostState.Other => new HostChange(browser, HostOutcome.LeftOther, Replaced: seen.Program),
            _ => Remove(browser),
        };

        if (change.Outcome != HostOutcome.Failed)
        {
            Choose(browser, on: false);
        }

        return change;
    });

    /// <summary>
    /// Removes keypaste's manifest for <paramref name="browser"/>, and only keypaste's, as removing keypaste from this computer does:
    /// unlike <see cref="TurnOff"/> it keeps no choice, so a later install of keypaste sets the browser up again.
    /// </summary>
    /// <param name="browser">The browser.</param>
    /// <returns>What happened.</returns>
    public HostChange TakeOut(HostBrowser browser) => Changing(browser, waits: true, () =>
    {
        var seen = Inspect(browser);
        var change = seen.State switch
        {
            HostState.NotSetUp when NamesOwnMissingFile(browser) => Remove(browser),
            HostState.NotSetUp => new HostChange(browser, HostOutcome.Unchanged),
            HostState.Other => new HostChange(browser, HostOutcome.LeftOther, Replaced: seen.Program),
            _ => Remove(browser),
        };

        if (change.Outcome == HostOutcome.Off)
        {
            Forget(browser);
        }

        return change;
    });

    /// <summary>
    /// Whether anything keypaste wrote is where <paramref name="browser"/> looks: keypaste's manifest, or on Windows a key naming
    /// keypaste's own manifest file even once that file is gone.
    /// </summary>
    /// <param name="browser">The browser.</param>
    /// <returns><see langword="true"/> when <see cref="TakeOut"/> has something to remove.</returns>
    public bool HoldsKeypastes(HostBrowser browser) =>
        Inspect(browser).State is HostState.Keypaste or HostState.KeypasteMissing || NamesOwnMissingFile(browser);

    /// <summary>
    /// Sets up each browser keypaste's extension is installed in: writes keypaste's manifest where none is and the person did not
    /// turn the browser off, re-points one of keypaste's naming a keypaste since gone, and finds each browser another program took from keypaste.
    /// </summary>
    /// <param name="forgetsTaken">
    /// Whether a browser found taken is forgotten as keypaste's, so it is said once; false keeps it for the app to say, as a
    /// terminal's check does.
    /// </param>
    /// <returns>
    /// What it wrote and what it found taken, and what it gave up on: nothing while <c>browser-hosts.toml</c> cannot be read or
    /// another keypaste holds it, so nothing is set up on a guess.
    /// </returns>
    /// <remarks>
    /// Another program's manifest is never replaced here, nor one found there when this writes; one written in the instant
    /// between that look and the rename can still be replaced, since a rename that refuses to replace looks first on Linux and macOS.
    /// </remarks>
    public HostCheck SetUpFound(bool forgetsTaken = true)
    {
        lock (_gate)
        {
            using var lease = Lease(waits: true, out var leased);

            if (!leased)
            {
                return HostCheck.Nothing($"{_choices} is held by another keypaste");
            }

            if (Choices() is not { } choices)
            {
                return HostCheck.Nothing($"{_choices} could not be read");
            }

            var kept = choices;
            var setUp = new List<HostChange>();
            var takenOver = new List<HostStatus>();
            string? gaveUp = null;

            foreach (var slot in HostPlaces.Browsers.Where(browser => _places.Slot(browser) == browser))
            {
                var together = _places.SharingSlot(slot);
                var seen = Inspect(slot);

                if (seen.Unsure)
                {
                    gaveUp = $"{slot}'s manifest, {seen.Program}, could not be read";
                    continue;
                }

                if (seen.State == HostState.Keypaste)
                {
                    kept = kept.WithSetUp(together, setUp: true);
                }
                else if (seen.State == HostState.Other)
                {
                    if (kept.SetUp.Contains(slot))
                    {
                        takenOver.Add(Read(slot, kept.TurnedOff));
                    }

                    if (forgetsTaken)
                    {
                        kept = kept.WithSetUp(together, setUp: false);
                    }
                }
                else if (!kept.TurnedOff.Contains(slot)
                    && (seen.State == HostState.KeypasteMissing || together.Any(browser => ExtensionPresence.Of(_places, browser) == ExtensionState.Installed)))
                {
                    var written = Write(slot, fresh: seen.State == HostState.NotSetUp);

                    if (written.Outcome != HostOutcome.LeftOther)
                    {
                        setUp.Add(written);
                    }

                    kept = kept.WithSetUp(together, setUp: written.Outcome == HostOutcome.On);
                }
                else if (seen.State == HostState.NotSetUp)
                {
                    kept = kept.WithSetUp(together, setUp: false);
                }
            }

            // A takeover kept nowhere would be said again at every check, so it waits until the file can be written.
            return _choices is not null && !kept.Holds(choices) && !kept.Save(_choices)
                ? new HostCheck(setUp, [], $"{_choices} could not be written")
                : new HostCheck(setUp, takenOver, gaveUp);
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
            using var lease = Lease(waits: true, out var leased);
            return leased ? Repointed() : [];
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

    // A file that could not be read is read once more, since a program writing it may hold it for a moment.
    private static (ReadManifest? Read, bool Failed) ReadFile(HostBrowser slot, string file)
    {
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                var info = new FileInfo(file);
                return (info.Exists && info.Length <= HostManifest.MaximumLength ? HostManifest.Read(slot, File.ReadAllBytes(file)) : null, false);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException && attempt == 0)
            {
                continue;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
            {
                return (null, true);
            }
        }
    }

    private HostChange Changing(HostBrowser browser, bool waits, Func<HostChange> change)
    {
        lock (_gate)
        {
            using var lease = Lease(waits, out var leased);
            return leased ? change() : new HostChange(browser, HostOutcome.Failed, Reason: "another keypaste is changing the browsers' settings");
        }
    }

    // Nothing to hold where no file is kept; otherwise the file's lock, which another keypaste may hold past the wait.
    private IDisposable? Lease(bool waits, out bool leased)
    {
        if (_choices is null)
        {
            leased = true;
            return null;
        }

        var held = BrowserHostChoices.Hold(_choices, waits, Clock);
        leased = held is not null;
        return held;
    }

    private HostStatus Read(HostBrowser browser, IReadOnlySet<HostBrowser>? turnedOff)
    {
        var seen = Inspect(browser);
        return new HostStatus(browser, seen.State, seen.Program, ExtensionPresence.Of(_places, browser), [.. _places.SharingSlot(browser).Where(other => other != browser)], turnedOff?.Contains(browser) == true);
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

    // On Windows a key can name keypaste's own manifest file after that file is gone, which reads as not set up.
    private bool NamesOwnMissingFile(HostBrowser browser)
    {
        var slot = _places.Slot(browser);

        return _registry?.Read(_places.RegistryKey(slot)) is { } named
            && _places.ManifestFile(slot) is { } ours
            && IsAt(named, ours)
            && !File.Exists(ours);
    }

    // Kept as keypaste's, a browser another program later takes would be said as taken from keypaste.
    private void Forget(HostBrowser browser)
    {
        if (_choices is null || BrowserHostChoices.Load(_choices) is not { } choices)
        {
            return;
        }

        var forgotten = choices.WithSetUp(_places.SharingSlot(browser), setUp: false);

        if (!forgotten.Holds(choices))
        {
            _ = forgotten.Save(_choices);
        }
    }

    private List<HostBrowser> Repointed()
    {
        var rewritten = new List<HostBrowser>();

        foreach (var browser in HostPlaces.Browsers.Where(browser => _places.Slot(browser) == browser))
        {
            var seen = Inspect(browser);
            var stale = seen.State == HostState.KeypasteMissing
                || (seen.State == HostState.Keypaste && seen.Program != _program && seen.Program!.EndsWith(_bundled, StringComparison.Ordinal));

            if (stale && Write(browser, fresh: false).Outcome == HostOutcome.On)
            {
                rewritten.Add(browser);
            }
        }

        return rewritten;
    }

    private Seen Inspect(HostBrowser browser)
    {
        var slot = _places.Slot(browser);
        var ours = _places.ManifestFile(slot);
        var file = ours;

        if (_registry is not null)
        {
            file = _registry.Read(_places.RegistryKey(slot));

            if (file is null)
            {
                return new Seen(HostState.NotSetUp, null);
            }

            if (ours is null || !IsAt(file, ours))
            {
                var (named, failed) = ReadFile(slot, file);
                return new Seen(HostState.Other, named?.Program ?? file, failed);
            }
        }

        // On Windows a key naming keypaste's own file, which is gone, is keypaste's to repair.
        if (file is null || !File.Exists(file))
        {
            return new Seen(HostState.NotSetUp, null);
        }

        return ReadFile(slot, file) switch
        {
            ({ IsKeypaste: true, Program: var program }, _) => new Seen(File.Exists(program) ? HostState.Keypaste : HostState.KeypasteMissing, program),
            var (other, failed) => new Seen(HostState.Other, other?.Program ?? file, failed),
        };
    }

    /// <summary>Writes keypaste's manifest; <paramref name="fresh"/> where none was seen, so one another program wrote since is left.</summary>
    private HostChange Write(HostBrowser browser, bool fresh)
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

        var document = HostManifest.Document(slot, _program);
        var key = _places.RegistryKey(slot);

        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);

            // Off Windows the file is where the browser reads, so one that appeared since the check is another program's to keep.
            if (fresh && _registry is null)
            {
                using var staged = AtomicFile.Stage(file, document, _readable);

                try
                {
                    staged.CommitWithoutReplacing();
                }
                catch (IOException) when (File.Exists(file))
                {
                    return Left(browser, slot, file);
                }
            }
            else
            {
                AtomicFile.Write(file, document, _readable);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new HostChange(browser, HostOutcome.Failed, Reason: ex.Message);
        }

        if (_registry is null)
        {
            return new HostChange(browser, HostOutcome.On);
        }

        // On Windows the key is what the browser reads, so one another program set since the check is left.
        if (fresh && _registry.Read(key) is { } named && !IsAt(named, file))
        {
            return Left(browser, slot, named);
        }

        return _registry.Write(key, file)
            ? new HostChange(browser, HostOutcome.On)
            : new HostChange(browser, HostOutcome.Failed, Reason: $"HKCU\\{key} could not be written");
    }

    private static HostChange Left(HostBrowser browser, HostBrowser slot, string file) =>
        new(browser, HostOutcome.LeftOther, Replaced: ReadFile(slot, file).Read?.Program ?? file);

    private HostChange Remove(HostBrowser browser)
    {
        var slot = _places.Slot(browser);

        if (_registry is not null && !_registry.Delete(_places.RegistryKey(slot)))
        {
            return new HostChange(browser, HostOutcome.Failed, Reason: $"HKCU\\{_places.RegistryKey(slot)} could not be removed");
        }

        try
        {
            if (File.Exists(_places.ManifestFile(slot)))
            {
                File.Delete(_places.ManifestFile(slot)!);
            }

            return new HostChange(browser, HostOutcome.Off);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new HostChange(browser, HostOutcome.Failed, Reason: ex.Message);
        }
    }

    /// <summary>What one look at a browser's manifest found.</summary>
    /// <param name="State">Who answers it.</param>
    /// <param name="Program">The program its manifest names.</param>
    /// <param name="Unsure">Whether another program's file could not be read twice over, so a check acts on nothing it says.</param>
    private readonly record struct Seen(HostState State, string? Program, bool Unsure = false);
}
