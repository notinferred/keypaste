using System.Globalization;
using Avalonia.Controls;
using Avalonia.Headless;
using Keypaste.Core.Home;
using Keypaste.Core.Linking;
using Keypaste.Core.Login;
using Keypaste.Core.Recent;
using Keypaste.Core.Settings;
using Keypaste.Core.Tests;
using Keypaste.Core.Updates;
using Keypaste.Desktop.GlobalShortcuts;
using Keypaste.Desktop.Navigation;
using Keypaste.Desktop.Preferences;
using Keypaste.Desktop.Session;
using Keypaste.Desktop.Tests.Clipboard;
using Keypaste.Desktop.Tests.GlobalShortcuts;
using Keypaste.Desktop.ViewModels;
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
        ["A30-settings-general--scrolled"] = "the page's scroll position isn't in the sample",
        ["A30-settings-general--shortcut-taken"] = "the shortcut another app holds isn't in the sample",
        ["143-uninstall"] = "the Remove row's focus isn't in the sample",
        ["144-uninstall-confirm"] = "the uninstall sheet isn't in the sample",
        ["141-terms"] = "the terms sheet isn't in the sample",
        ["A31-settings-updates--updating"] = "the download under way isn't in the sample",
        ["A32-settings-account-delete--ask"] = "the delete ask comes from Delete account…, which the sample doesn't record",
        ["A32-settings-account-delete--deleting"] = "the delete in progress isn't in the sample",
        ["A33-settings-browser--rest"] = "its paired browsers come from pairings the extension makes with keys of its own, which the sample doesn't give",
        ["A33-settings-browser--unpair-ask"] = "the unpair ask comes from Unpair…, which the sample doesn't record",
        ["A33-settings-browser--update-help"] = "the update help comes from Update…, which the sample doesn't record",
        ["A33-settings-browser--replace-ask"] = "the replace ask comes from a browser's switch, which the sample doesn't record",
        ["A34-settings-vault-password--typing"] = "the password form comes from Change…, which the sample doesn't record",
        ["A34-settings-vault-password--filled"] = "the password form comes from Change…, which the sample doesn't record",
        ["A34-settings-vault-password--confirm"] = "the password form comes from Change…, which the sample doesn't record",
        ["A34-settings-vault-password--changing"] = "the password form comes from Change…, which the sample doesn't record",
        ["A35-diagnostics--report"] = "the open report comes from View, which the sample doesn't record",
        ["A35-diagnostics--delete-ask"] = "the delete ask comes from Delete, which the sample doesn't record",
        ["150-settings-surface"] = "Reduce transparency is drawn on, which the sample doesn't record, over flat panes with no backdrop, which the app doesn't draw",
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

        if (sample.Strip is { } strip)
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

    // Search from any app on the keys General shows, "⇧⌘K", which this computer's system lets it hold; none where the drawing shows no row.
    private static SearchShortcut? SearchFromSample(string home, DrawnSample sample)
    {
        if (sample.Table(Keypaste.Desktop.Resources.Strings.SearchFromAnyApp)?.Split(" | ")[0] is not { } shown)
        {
            return null;
        }

        var chord = GlobalChord.Offered(mac: true).First(offered => offered.Shown(mac: true) == shown);
        var preferences = new DesktopPreferences(home);
        Assert.True(preferences.Update(preferences.Current with { SearchShortcut = chord.Text }));
#pragma warning disable CA2000 // The shortcut owns the system's chord it registers and disposes it.
        return new SearchShortcut(new FakeGlobalShortcut(), preferences, () => { }, mac: true);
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
        // The pages write the home folder as ~, read from HOME, so the drawing's ~/Documents is this folder's.
        var userProfile = Environment.GetEnvironmentVariable("HOME");
        Environment.SetEnvironmentVariable("HOME", directory);

        try
        {
            var path = Path.Combine(Directory.CreateDirectory(Path.Combine(directory, "Documents")).FullName, (sample.Vault ?? "Personal") + ".kdbx");
            FillFromSample(path, sample);

            var clock = new ManualClock(_sampleNow);
#pragma warning disable CA2000 // The authority owns the session it serves and disposes it.
            using var authority = new AppAuthority(new AppVaultSession(CheapKeyDerivation.Policy, clock, home: directory), null, () => new HoldsEveryAsk());
#pragma warning restore CA2000
            var session = authority.Session;

            using (var master = TempVault.Secret(_master))
            {
                Assert.Equal(UnlockOutcome.Opened, session.TryUnlock(path, master.Value));
            }

            string first;

            using (var read = session.Read())
            {
                first = read.Vault!.ReadEntries()[0].Title;
            }

            RecentFromSample(directory, sample);

            // The default vault General names, the open one when it is the one the drawing names.
            if (sample.Table(Keypaste.Desktop.Resources.Strings.DefaultVault)?.EndsWith(" | " + (sample.Vault ?? "Personal"), StringComparison.Ordinal) == true)
            {
                ChosenVault.Choose(directory, path, onlyIfNone: false);
            }

            using var search = SearchFromSample(directory, sample);
            using var crashes = CrashesFromSample(directory, sample);
            using var updates = UpdatesFromSample(directory, sample);
            using var shell = new ShellViewModel(session, directory, authority, clipboard: new FakeClipboard(), clock: clock)
            {
                Crashes = crashes,
                Updates = updates,
                LoginItem = new SeededLoginItem(),
                CliLink = sample.Table(Keypaste.Desktop.Resources.Strings.UseKeypasteFromTheTerminal) is { } linkPath ? FakeCliLink.At(CliLinkState.ThisCopy, location: linkPath) : null,
                GlobalSearch = search,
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

            // A page of the section's own, named by the item header, such as About's Diagnostics.
            if (sample.Item?.Title == Keypaste.Desktop.Resources.Strings.Diagnostics)
            {
                shell.Current = Destinations.Of(DestinationKind.Diagnostics);
            }

            WindowInput.Drain();
            ShowSampleCounts(window, shell, sample);
            Save(window, output, id);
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
            crashes.Agree(send: true);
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

    // About's updater: the version the header names, "Version 1.0.2", which finds itself up to date when asked.
    private static AppUpdates? UpdatesFromSample(string home, DrawnSample sample)
    {
        if (sample.Item?.Sub?.Split(' ') is not ["Version", var version] || !SemanticVersion.TryParse(version, out var running))
        {
            return null;
        }

        var preferences = new DesktopPreferences(home);

        // "Install updates automatically | Needs Check for updates automatically.": checks are off.
        if (sample.Table(Keypaste.Desktop.Resources.Strings.InstallUpdatesAutomatically) == Keypaste.Desktop.Resources.Strings.InstallUpdatesNeedsChecks)
        {
            Assert.True(preferences.Update(preferences.Current with { CheckForUpdates = false }));
        }

#pragma warning disable CA2000 // The updates own their updater and dispose it.
        var updates = new AppUpdates(new UpToDate(running), preferences, new ManualClock(_sampleNow), action => action());
#pragma warning restore CA2000
        updates.CheckNowCommand.ExecuteAsync(null).GetAwaiter().GetResult();
        return updates;
    }

    /// <summary>An updater whose feed names the version running, so a check finds nothing newer.</summary>
    private sealed class UpToDate(SemanticVersion running) : IAppUpdater
    {
        public SemanticVersion Running => running;

        public Task<UpdateCheck> CheckAsync(CancellationToken ct) => Task.FromResult(new UpdateCheck(true, null, new UpdateFeed(running, null)));

        public Task<UpdateInstall> PrepareAsync(UpdateFeed offer, IProgress<UpdateProgress>? progress, CancellationToken ct) => throw new InvalidOperationException("nothing newer is offered");

        public void ClearStaging()
        {
        }

        public void Dispose()
        {
        }
    }
}
