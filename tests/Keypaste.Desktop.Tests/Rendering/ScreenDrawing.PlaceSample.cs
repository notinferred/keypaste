using System.Globalization;
using Avalonia.Controls;
using Avalonia.Headless;
using Keypaste.Core.Browser;
using Keypaste.Core.Home;
using Keypaste.Core.Linking;
using Keypaste.Core.Login;
using Keypaste.Core.Ownership;
using Keypaste.Core.Recent;
using Keypaste.Core.Settings;
using Keypaste.Core.Tests;
using Keypaste.Core.Tests.HardwareKeys;
using Keypaste.Core.Updates;
using Keypaste.Desktop.GlobalShortcuts;
using Keypaste.Desktop.Navigation;
using Keypaste.Desktop.Platform;
using Keypaste.Desktop.Preferences;
using Keypaste.Desktop.Resources;
using Keypaste.Desktop.Session;
using Keypaste.Desktop.Tests.Clipboard;
using Keypaste.Desktop.Tests.GlobalShortcuts;
using Keypaste.Desktop.Tests.Platform;
using Keypaste.Desktop.Tests.Session;
using Keypaste.Desktop.ViewModels.Settings;
using Keypaste.Desktop.ViewModels.Shell;
using Keypaste.Desktop.Views.Shell;
using Keypaste.Infrastructure;
using Xunit;

namespace Keypaste.Desktop.Tests.Rendering;

/// <summary>
/// The drawn states of a place whose list holds its sections, such as Settings: the seeder fills the vault the sidebar counts, opens the
/// place on the section the list marks, and shows the page the item header names when it is one of the section's own.
/// </summary>
internal static partial class ScreenDrawing
{
    // The places whose list is their sections rather than items, by the sidebar's words for them.
    private static readonly Dictionary<string, IReadOnlyList<PlaceSection>> _sectionedPlaces = new(StringComparer.Ordinal)
    {
        ["Settings"] = SettingsSectionChoice.All,
    };

    // What a place's drawing shows beyond its sample, which the seeder can't give yet: an ask, a form or a state only an action brings up.
    private static readonly Dictionary<string, string> _beyondPlaceSample = new(StringComparer.Ordinal)
    {
        ["141-terms"] = "the sample omits the terms text, and the app opens its bundled terms in a separate window over its caller",
        ["A32-settings-account-delete--ask"] = "the app no longer deletes an account",
        ["A32-settings-account-delete--deleting"] = "the app no longer deletes an account",
    };

    /// <summary>The section a sectioned place's state opens, or null when the state's list is items.</summary>
    private static PlaceSection? SectionOf(DrawnSample? sample)
    {
        // A narrow window's rail marks its selected row with no place's words, so only a named place can be a sectioned one.
        if (sample?.Sidebar?.FirstOrDefault(place => place.Selected) is not { Place: { } name } || !_sectionedPlaces.TryGetValue(name, out var sections))
        {
            return null;
        }

        var chosen = sample.List?.Rows?.FirstOrDefault(row => row.Selected)?.Name;
        return sections.FirstOrDefault(section => section.Title == chosen);
    }

    /// <summary>Why the seeder can't show a sectioned place's state from its sample, or null when it can.</summary>
    private static string? PlaceUnseeded(string id, DrawnSample sample)
    {
        if (_beyondPlaceSample.TryGetValue(id, out var beyond))
        {
            return beyond;
        }

        if (sample.Strip is { } strip && ReadyVersion(strip) is null)
        {
            return $"its notice strip, \"{strip}\", isn't one the seeder raises";
        }

        if (sample.Sheet is { } sheet)
        {
            return $"its sheet, \"{sheet.Title}\", isn't one the seeder opens";
        }

        return sample.Menus is { Count: > 0 } ? "it draws an open menu, which the seeder doesn't open" : null;
    }

    // The recent vaults General counts, "2 vaults": that many vaults this computer opened, the open one first.
    private static void RecentFromSample(string home, DrawnSample sample)
    {
        if (Count(sample.Table(Keypaste.Desktop.Resources.Strings.RecentVaults)?.Split(' ')[0]) is { } count)
        {
            RecentVaults.Save(
                KeypasteHome.RecentPath(home),
                [.. Enumerable.Range(0, count).Select(i => new RecentVault(Path.Combine(home, i == 0 ? (sample.Vault ?? "Personal") + ".kdbx" : $"Vault {i + 1}.kdbx"), _sampleNow.AddDays(-i)))]);
        }
    }

    // The time Locking and privacy shows beside Clear copied values after, "30 seconds".
    private static void ClearCopiedFromSample(string home, DrawnSample sample)
    {
        if (Count(sample.Table(Keypaste.Desktop.Resources.Strings.ClearCopiedValuesAfter)?.Split(' ')[0]) is { } seconds)
        {
            var preferences = new DesktopPreferences(home);
            Assert.Null(preferences.Update(settings => settings with { ClearCopiedSeconds = seconds }));
        }
    }

    // Search from any app on the keys General shows, "⇧⌘K", which this computer's system lets it hold; none where the drawing shows no row.
    private static SearchShortcut? SearchFromSample(string home, DrawnSample sample)
    {
        if (sample.Table(Keypaste.Desktop.Resources.Strings.SearchFromAnyApp)?.Split(" | ")[0] is not { } shown)
        {
            return null;
        }

        var chord = GlobalChord.Offered(mac: true).First(offered => ShortcutText.Global(offered, mac: true) == shown);
        var preferences = new DesktopPreferences(home);
        Assert.Null(preferences.Update(settings => settings with { SearchShortcut = chord.Text }));
#pragma warning disable CA2000 // The shortcut owns the system's chord it registers and disposes it.
        var system = new FakeGlobalShortcut();

        if (sample.Text.Contains($"{shown} is taken by another app."))
        {
            system.Taken.Add(chord);
        }

        return new SearchShortcut(system, preferences, () => { }, mac: true);
#pragma warning restore CA2000
    }

    /// <summary>Open at login, on, as the drawings show it, without touching this computer's own login items.</summary>
    private sealed class SeededLoginItem : ILoginItem
    {
        public bool IsEnabled { get; private set; } = true;

        public bool Enable() => IsEnabled = true;

        public bool Disable() => !(IsEnabled = false);
    }

    private static void DrawPlaceSeeded(string id, DrawnSample sample, PlaceSection section, string output, int width, double scaling, Action<Window, string>? check)
    {
        var directory = Directory.CreateTempSubdirectory("keypaste-drawn-state-").FullName;
        using var browsers = new TempBrowserHosts();
        var steps = _steps.GetValueOrDefault(id);
        // The pages write the home folder as ~, read from HOME, so the drawing's ~/Documents is this folder's.
        var userProfile = Environment.GetEnvironmentVariable("HOME");
        Environment.SetEnvironmentVariable("HOME", directory);

        try
        {
            var path = Path.Combine(Directory.CreateDirectory(Path.Combine(directory, "Documents")).FullName, (sample.Vault ?? "Personal") + ".kdbx");
            FillFromSample(path, directory, sample);

            var clock = new ManualClock(_sampleNow);
#pragma warning disable CA2000 // The authority owns the session it serves and disposes it.
            AppVaultSession? unlocked = null;
            // Browser fill's rows are this computer's pairings, which the other pages don't show.
            var pairings = section == SettingsSectionChoice.Browser ? new OwnerPairings(BrowserPairings.In(directory), () => unlocked?.Unlocked is { } open ? [Pairing(unlocked, open)] : []) : null;
            var touchId = sample.Tables?.Contains("Touch ID") == true ? new FakeQuickUnlockKeys("Touch ID") : null;
            var device = sample.Tables?.Any(row => row.StartsWith("Hardware key", StringComparison.Ordinal)) == true ? new SoftwareYubiKey(new byte[20]) : null;
            using var authority = new AppAuthority(new AppVaultSession(CheapKeyDerivation.Policy, clock, home: directory, hardwareKeys: device, quickUnlock: touchId), null, () => new HoldsEveryAsk(), pairings: pairings);
#pragma warning restore CA2000
            var session = unlocked = authority.Session;

            if (touchId is not null)
            {
                session.TurnedOnEarlier(path);
            }

            using (var master = TempVault.Secret(_master))
            {
                Assert.Equal(UnlockOutcome.Opened, session.TryUnlock(path, master.Value));
            }

            string first;

            using (var read = session.Read())
            {
                first = read.Vault!.ReadEntries()[0].Title;
            }

            if (pairings is not null)
            {
                PairBrowsers(pairings, session, sample);
                NeverSaveFromSample(pairings, sample);
                SwitchOnBrowsers(browsers, sample);
            }

            RecentFromSample(directory, sample);

            // The default vault General names, the open one when it is the one the drawing names.
            if (sample.Table(Keypaste.Desktop.Resources.Strings.DefaultVault)?.EndsWith(" | " + (sample.Vault ?? "Personal"), StringComparison.Ordinal) == true)
            {
                ChosenVault.Choose(directory, path, onlyIfNone: false);
            }

            ClearCopiedFromSample(directory, sample);
            using var away = new FakeSystemAway();
            using var search = SearchFromSample(directory, sample);
            using var crashes = CrashesFromSample(directory, sample);
            using var updates = UpdatesFromSample(directory, sample);
            var clipboard = new FakeClipboard();
            using var shares = new FakeShareServer { Now = _sampleNow };
            using var shell = new ShellViewModel(session, directory, authority, clipboard: clipboard, clock: clock, web: new DrawnWebLauncher())
            {
                ShareTransport = shares,
                BrowserHosts = pairings is null ? null : browsers.Setup,
                ComputerRemoval = () => WholeRemoval(directory, browsers),
                Crashes = crashes,
                Updates = updates,
                LoginItem = new LoginPreference(directory, new SeededLoginItem()),
                CliLink = sample.Table(Keypaste.Desktop.Resources.Strings.UseKeypasteFromTheTerminal) is { } linkPath ? FakeCliLink.At(CliLinkState.ThisCopy, location: linkPath) : null,
                GlobalSearch = search,
                Away = away,
            };
            // Agents' count is the requests waiting for the person; with no item list they ask for the vault's first item.
            using var waiting = RequestsWaiting(authority, path, Count(sample.Sidebar?.FirstOrDefault(place => place.Place == "Agents")?.Count) ?? 0, [], first);

            clock.Advance(TimeSpan.FromSeconds(1));
            var window = new MainWindow { Width = width, Height = _height };
            window.FindControl<ContentControl>("Root")!.Content = new ShellView { DataContext = shell };
            window.Show();

            if (scaling != 1)
            {
                window.SetRenderScaling(scaling);
            }

            shell.OpenSection(section);
            if (shell.Content is SettingsViewModel settings)
            {
                Assert.True(RenderedShell.RunUntil(settings.LoginWork, TimeSpan.FromSeconds(5)), "Settings did not read the sample login item");
            }

            // A page of the section's own, named by the item header, such as About's Diagnostics.
            if (sample.Item?.Title == Keypaste.Desktop.Resources.Strings.Diagnostics)
            {
                shell.Current = Destinations.Of(DestinationKind.Diagnostics);
            }

            WindowInput.Drain();
            var drawing = new Drawing(sample, window, shell, session, clipboard, clock, directory);
            steps?.Show?.Invoke(drawing);
            ShowSampleCounts(window, shell, sample);

            if (DrawnMenu(sample) is { } lines)
            {
                drawing.Over.Add(OpenChoiceOf(window, lines) ?? throw new UnseededException($"its menu \"{lines[0]}\" is none the page's choices open"));
            }

            Save(window, output, id, over: drawing.Over);
            drawing.Ended.ForEach(end => end());
            check?.Invoke(window, id);
            window.Close();
        }
        finally
        {
            Environment.SetEnvironmentVariable("HOME", userProfile);
            Directory.Delete(directory, recursive: true);
        }
    }

    // A crash report for each "Crash on 15 Dec 2026 | InvalidOperationException" row Diagnostics lists, kept to be sent.
    private static CrashReporting CrashesFromSample(string home, DrawnSample sample)
    {
        var preferences = new DesktopPreferences(home);
        // No endpoint, so nothing is ever sent from a render.
        var crashes = new CrashReporting(home, preferences, endpoint: null, new ManualClock(_sampleNow));
        var reports = sample.Tables?.Where(row => row.StartsWith("Crash on ", StringComparison.Ordinal)).ToList() ?? [];

        if (sample.Table(Keypaste.Desktop.Resources.Strings.SendCrashReports) is not null)
        {
            crashes.SetSending(true);
        }

        foreach (var row in reports)
        {
            var parts = row.Split(" | ");
            var day = DateTimeOffset.Parse(parts[0]["Crash on ".Length..], CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal);
            using var clocked = new CrashReporting(home, preferences, endpoint: null, new ManualClock(day.AddHours(10)));
            Assert.True(clocked.Crash(Thrown(parts[1])));
        }

        return crashes;
    }

    private static Exception Thrown(string type)
    {
        try
        {
            throw type switch
            {
                nameof(InvalidOperationException) => new InvalidOperationException("drawn"),
                _ => new NotSupportedException(type),
            };
        }
        catch (Exception exception) when (exception is InvalidOperationException or NotSupportedException)
        {
            return exception;
        }
    }

    private static SemanticVersion? ReadyVersion(string? strip) =>
        strip?.TrimEnd('.').Split(' ') is ["keypaste", var ready, "is", "ready"] && SemanticVersion.TryParse(ready, out var version) ? version : null;

    // About names the running version. A ready strip over Items names only the release on offer.
    private static AppUpdates? UpdatesFromSample(string home, DrawnSample sample)
    {
        var ready = ReadyVersion(sample.Strip);
        var about = sample.Item?.Sub?.Split(' ') is ["Version", _];
        SemanticVersion running = default;
        if (about && !SemanticVersion.TryParse(sample.Item!.Sub!["Version ".Length..], out running))
        {
            throw new UnseededException("the running version in About isn't a release");
        }

        if (!about && ready is null)
        {
            if (sample.Toast is not null || sample.ProgressPercent is not null)
            {
                throw new UnseededException("this page's report has no update row to seed");
            }

            return null;
        }

        var row = sample.Table($"keypaste {running}")?.Split(" | ", 2)[0];
        if (about && row is null && (ready is not null || sample.Toast is not null || sample.ProgressPercent is not null))
        {
            throw new UnseededException("the update row doesn't name the running version");
        }

        var updated = sample.Toast is { Icon: "check" } installed &&
            installed.Words == UseText.Version(Strings.UpdatedToValue, running.ToString()) && installed.Action?.Replace('’', '\'') == Strings.WhatsNew;
        var refused = sample.Toast is { Icon: "other" } refusal && refusal.Action == Strings.OpenKeypasteCom
            && refusal.Words.Replace('’', '\'') == Strings.UpdateRefusedChecksum;
        if (sample.Toast is not null && ((!updated && !refused) || ready is not null || (updated && row != Strings.KeypasteIsUpToDate)))
        {
            throw new UnseededException("the drawn report doesn't match an update result");
        }

        var checking = sample.Table(Strings.InstallUpdatesAutomatically) != Strings.InstallUpdatesNeedsChecks;
        var automatic = row?.Contains("Installs when you quit", StringComparison.Ordinal) == true;
        var now = new ManualClock(_sampleNow);
        var preferences = new DesktopPreferences(home);
        Assert.Null(preferences.Update(settings => settings with { CheckForUpdates = checking, InstallUpdatesAutomatically = automatic }));
        UpdateFeed? offer = null;
        if (ready is { } version)
        {
            var sentence = UseText.Version(Strings.KeypasteValueIsReady, version.ToString()) + ".";
            if (about && !row!.StartsWith(sentence, StringComparison.Ordinal))
            {
                throw new UnseededException("the strip and update row don't agree on what is ready");
            }

            var notes = row?[sentence.Length..].Trim();
            if (notes?.StartsWith("Installs when you quit", StringComparison.Ordinal) == true)
            {
                var when = notes.Split(". ", 2);
                notes = when.Length == 2 ? when[1] : null;
                if (when[0].Split(' ') is [.., var time, "tomorrow"] && TimeSpan.TryParseExact(time, @"hh\:mm", CultureInfo.InvariantCulture, out var at))
                {
                    var local = _sampleNow.ToLocalTime();
                    var from = new DateTimeOffset(local.Date.AddDays(1).Add(at), local.Offset);
                    preferences.KeepUpdateRecords(new FoundRelease(version.ToString(), from - AppUpdates.InstallAtQuitAfter), null);
                }
            }

            offer = new UpdateFeed(version, notes);
        }
        else if (refused)
        {
            if (row?.Split(" is available.", 2) is not [var named, var notes] || named.Split(' ') is not ["keypaste", var release]
                || !SemanticVersion.TryParse(release, out var available))
            {
                throw new UnseededException("the refused download has no offered version");
            }

            offer = new UpdateFeed(available, notes.Trim());
        }
        else if (row?.StartsWith("Downloading ", StringComparison.Ordinal) == true)
        {
            if (row.Split('…', 2) is not [var named, var notes] || named.Split(' ') is not ["Downloading", "keypaste", var release]
                || !SemanticVersion.TryParse(release, out var downloading) || sample.ProgressPercent is not (>= 0 and <= 100))
            {
                throw new UnseededException("the download needs a valid version and progress percentage");
            }

            offer = new UpdateFeed(downloading, notes.Trim());
        }
        else if (updated)
        {
            preferences.KeepUpdateRecords(null, running.ToString());
        }

        if (offer is not null && (!checking || offer.Version <= running || updated))
        {
            throw new UnseededException("this update needs a newer release and automatic checks");
        }

        if (sample.ProgressPercent is not null && (offer is null || ready is not null || refused))
        {
            throw new UnseededException("the progress percentage has no download in progress");
        }

#pragma warning disable CA2000 // The updates own their updater and dispose it.
        var updates = new AppUpdates(new RenderedUpdater
        {
            Running = running,
            Offer = offer,
            Refusal = refused ? UpdateRefusal.ChecksumMismatch : null,
            Downloading = sample.ProgressPercent / 100,
        }, preferences, now, action => action())
        {
            Web = new DrawnWebLauncher(),
        };
#pragma warning restore CA2000
        if (updated)
        {
            updates.Start();
        }

        var check = updates.CheckNowCommand.ExecuteAsync(null);
        if (sample.ProgressPercent is null)
        {
            check.GetAwaiter().GetResult();
        }

        return updates;
    }
}
