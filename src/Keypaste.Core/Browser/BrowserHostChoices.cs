using Keypaste.Infrastructure;

namespace Keypaste.Core.Browser;

/// <summary>
/// <c>browser-hosts.toml</c> in keypaste's home: the browsers whose manifest is keypaste's, so a later check can say when
/// another program took its place, and the browsers the person turned off, which keypaste never sets up on its own.
/// </summary>
/// <param name="SetUp">The browsers whose manifest was keypaste's when last seen.</param>
/// <param name="TurnedOff">The browsers the person turned off.</param>
/// <remarks>Each browser that reads another's manifest is kept with it, so a name read on any platform means the same thing there.</remarks>
public sealed record BrowserHostChoices(IReadOnlySet<HostBrowser> SetUp, IReadOnlySet<HostBrowser> TurnedOff)
{
    private const string _table = "browsers";
    private const string _setUpKey = "set_up";
    private const string _turnedOffKey = "off";

    private static readonly TimeSpan _holdWait = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan _holdRetry = TimeSpan.FromMilliseconds(50);

    private static readonly string[] _header =
    [
        "The browsers keypaste set up for its extension, and those you turned off, which it never sets up on its own.",
        "Delete this file to let keypaste set up every browser where its extension is installed.",
    ];

    /// <summary>Nothing set up and nothing turned off, as before the file exists.</summary>
    public static BrowserHostChoices None { get; } = new(new HashSet<HostBrowser>(), new HashSet<HostBrowser>());

    /// <summary>Reads the file.</summary>
    /// <param name="path">The file.</param>
    /// <returns>What it holds; <see cref="None"/> when it is absent; null when it exists and cannot be read, so nothing is set up on a guess.</returns>
    public static BrowserHostChoices? Load(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        byte[] bytes;

        try
        {
            bytes = File.ReadAllBytes(path);
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return None;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }

        if (!Toml.TryDecode(bytes, TomlLimits.Policy, out var text, out _)
            || !Toml.TryParse(text, TomlLimits.Policy, out var document, out _))
        {
            return null;
        }

        // Anything this file never holds, such as another table, key, type or name, makes it unreadable, never "nothing turned off".
        if (document.Tables.Count > 1 || document.Tables.Any(table => table.Name != _table || table.Pairs.Any(pair => pair.Key is not (_setUpKey or _turnedOffKey))))
        {
            return null;
        }

        var browsers = document.Tables.SingleOrDefault();
        return Named(browsers, _setUpKey) is { } setUp && Named(browsers, _turnedOffKey) is { } turnedOff
            ? new BrowserHostChoices(setUp, turnedOff)
            : null;
    }

    /// <summary>
    /// Holds the file's lock across processes, so the app's check, Settings and a terminal never write over each other's change
    /// between reading the file and writing it, nor over each other's manifests.
    /// </summary>
    /// <param name="path">The file.</param>
    /// <param name="waits">Whether to wait a moment for another keypaste to let it go; false tries once.</param>
    /// <param name="clock">The clock the wait runs on; null for the system's.</param>
    /// <returns>The held lock; null when another keypaste holds it past the wait, or it cannot be made.</returns>
    public static IDisposable? Hold(string path, bool waits = true, TimeProvider? clock = null)
    {
        ArgumentNullException.ThrowIfNull(path);

        clock ??= TimeProvider.System;
        var asked = clock.GetTimestamp();
        var wait = waits ? _holdWait : TimeSpan.Zero;

        while (true)
        {
            try
            {
                HomeFiles.CreateFolder(Path.GetDirectoryName(Path.GetFullPath(path))!);
                return HomeFiles.Hold(path + ".lock");
            }
            catch (IOException) when (clock.GetElapsedTime(asked) < wait)
            {
                Task.Delay(_holdRetry, clock).GetAwaiter().GetResult();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return null;
            }
        }
    }

    /// <summary>Writes the file in place of what it held.</summary>
    /// <param name="path">The file.</param>
    /// <returns>Whether it was written.</returns>
    public bool Save(string path)
    {
        ArgumentNullException.ThrowIfNull(path);

        var writer = new TomlWriter(TomlLimits.Policy);

        foreach (var line in _header)
        {
            writer.Comment(line);
        }

        writer.BlankLine()
            .Table(_table)
            .Strings(_setUpKey, Keys(SetUp))
            .Strings(_turnedOffKey, Keys(TurnedOff));

        try
        {
            HomeFiles.Replace(path, Encoding.UTF8.GetBytes(writer.ToString()));
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>These choices with <paramref name="browsers"/> set up or not.</summary>
    /// <param name="browsers">The browsers.</param>
    /// <param name="setUp">Whether their manifest is keypaste's.</param>
    /// <returns>The choices.</returns>
    public BrowserHostChoices WithSetUp(IEnumerable<HostBrowser> browsers, bool setUp) => this with { SetUp = Changed(SetUp, browsers, setUp) };

    /// <summary>These choices with <paramref name="browsers"/> turned off or not.</summary>
    /// <param name="browsers">The browsers.</param>
    /// <param name="turnedOff">Whether the person turned them off.</param>
    /// <returns>The choices.</returns>
    public BrowserHostChoices WithTurnedOff(IEnumerable<HostBrowser> browsers, bool turnedOff) => this with { TurnedOff = Changed(TurnedOff, browsers, turnedOff) };

    /// <summary>Whether both hold the same browsers.</summary>
    /// <param name="other">The other choices.</param>
    /// <returns>True when nothing differs.</returns>
    public bool Holds(BrowserHostChoices other) =>
        other is not null && SetUp.SetEquals(other.SetUp) && TurnedOff.SetEquals(other.TurnedOff);

    private static HashSet<HostBrowser> Changed(IReadOnlySet<HostBrowser> current, IEnumerable<HostBrowser> browsers, bool member)
    {
        var changed = new HashSet<HostBrowser>(current);

        foreach (var browser in browsers)
        {
            _ = member ? changed.Add(browser) : changed.Remove(browser);
        }

        return changed;
    }

    // An absent key holds no browser; one that is no array, or names a browser this keypaste doesn't know as written, is unreadable.
    private static HashSet<HostBrowser>? Named(TomlTable? table, string key)
    {
        if (table is null || !table.TryGet(key, out var pair))
        {
            return [];
        }

        if (pair.Value.Kind != TomlValueKind.Array)
        {
            return null;
        }

        var named = HostPlaces.Browsers.Where(browser => pair.Value.Items.Contains(Key(browser), StringComparer.Ordinal)).ToHashSet();
        return named.Count == pair.Value.Items.Distinct(StringComparer.Ordinal).Count() ? named : null;
    }

    private static string[] Keys(IReadOnlySet<HostBrowser> browsers) => [.. HostPlaces.Browsers.Where(browsers.Contains).Select(Key)];

    private static string Key(HostBrowser browser) => browser.ToString().ToLowerInvariant();
}
