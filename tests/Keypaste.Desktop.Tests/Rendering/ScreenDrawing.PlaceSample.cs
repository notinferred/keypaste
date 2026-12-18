using Avalonia.Controls;
using Avalonia.Headless;
using Keypaste.Core.Tests;
using Keypaste.Desktop.Navigation;
using Keypaste.Desktop.Session;
using Keypaste.Desktop.Tests.Clipboard;
using Keypaste.Desktop.ViewModels;
using Keypaste.Desktop.ViewModels.Shell;
using Keypaste.Desktop.Views.Shell;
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
        ["A32-settings-account-delete--ask"] = "the delete ask comes from Delete account…, which the sample doesn't record",
        ["A32-settings-account-delete--deleting"] = "the delete in progress isn't in the sample",
        ["A33-settings-browser--unpair-ask"] = "the unpair ask comes from Unpair…, which the sample doesn't record",
        ["A33-settings-browser--update-help"] = "the update help comes from Update…, which the sample doesn't record",
        ["A33-settings-browser--replace-ask"] = "the replace ask comes from a browser's switch, which the sample doesn't record",
        ["A34-settings-vault-password--typing"] = "the password form comes from Change…, which the sample doesn't record",
        ["A34-settings-vault-password--filled"] = "the password form comes from Change…, which the sample doesn't record",
        ["A34-settings-vault-password--confirm"] = "the password form comes from Change…, which the sample doesn't record",
        ["A34-settings-vault-password--changing"] = "the password form comes from Change…, which the sample doesn't record",
        ["A35-diagnostics--report"] = "the open report comes from View, which the sample doesn't record",
        ["A35-diagnostics--delete-ask"] = "the delete ask comes from Delete, which the sample doesn't record",
    };

    /// <summary>The section a sectioned place's state opens, or null when the state's list is items.</summary>
    private static PlaceSection? SectionOf(DrawnSample? sample)
    {
        if (sample?.Sidebar?.FirstOrDefault(place => place.Selected) is not { } place || !_sectionedPlaces.TryGetValue(place.Place, out var sections))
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

        return sample.Menus is { Count: > 0 } ? "it draws an open menu, which the seeder doesn't open" : null;
    }

    private static void DrawPlaceSeeded(string id, DrawnSample sample, PlaceSection section, string output, int width, double scaling, Action<Window, string>? check)
    {
        var directory = Directory.CreateTempSubdirectory("keypaste-drawn-state-").FullName;

        try
        {
            var path = Path.Combine(directory, (sample.Vault ?? "Personal") + ".kdbx");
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

            using var shell = new ShellViewModel(session, directory, authority, clipboard: new FakeClipboard(), clock: clock);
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
            Save(window, output, id);
            check?.Invoke(window, id);
            window.Close();
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }
}
