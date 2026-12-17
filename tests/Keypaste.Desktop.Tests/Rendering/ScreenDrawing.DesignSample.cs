using Avalonia.Controls;
using Avalonia.VisualTree;
using Keypaste.Core;
using Keypaste.Core.Tests;
using Keypaste.Desktop.Controls;
using Keypaste.Desktop.Navigation;
using Keypaste.Desktop.Session;
using Keypaste.Desktop.Tests.Clipboard;
using Keypaste.Desktop.ViewModels;
using Keypaste.Desktop.Views;
using Xunit;

namespace Keypaste.Desktop.Tests.Rendering;

/// <summary>
/// The main window's design shots drawn from the design's own sample vault, so a comparison with the design differs only where the app
/// differs: its items, folders and project under the public names the design's public copies use.
/// </summary>
internal static partial class ScreenDrawing
{
    private const string _sampleProject = "keypaste-services";

    // The design's clock, a Sunday morning after its project item was created on 3 Nov 2026.
    private static readonly DateTimeOffset _sampleNow = new(2026, 12, 13, 9, 41, 0, TimeSpan.Zero);

    private static readonly DateTime _sampleCreated = new(2026, 11, 3, 10, 0, 0, DateTimeKind.Utc);

    // The design's list, newest first: each item, or the title of a project item, which FillDesignSample writes with its variables.
    private static readonly VaultEntry[] _sampleItems =
    [
        new VaultEntry { Title = ".env.newsletter" },
        new VaultEntry { Title = "Postgres - Default", Username = "postgres", Password = "Kp1-v9!Qe7#Lw2@Rz5$Tn8%Xc7", Kind = ItemKind.Database },
        new VaultEntry { Title = "release-checklist", Notes = "Tag, wait for the run, publish." },
        new VaultEntry { Title = "GitHub recovery codes", Password = "Kp2-v9!Qe7#Lw2@Rz5$Tn8%Xc14" },
        new VaultEntry { Title = ".env.release" },
        new VaultEntry { Title = "Home router", Username = "admin", Password = "Kp3-v9!Qe7#Lw2@Rz5$Tn8%Xc21", Url = "http://192.168.1.1" },
        new VaultEntry { Title = ".env" },
        new VaultEntry { Title = "dashboard.contoso.com", Username = "sam@northwind.dev", Password = "Kp4-v9!Qe7#Lw2@Rz5$Tn8%Xc28", Url = "https://dashboard.contoso.com" },
        new VaultEntry { Title = "Apple Developer", Notes = "Team ID in the membership page." },
        new VaultEntry { Title = "Developer ID Application", Password = "Kp5-v9!Qe7#Lw2@Rz5$Tn8%Xc35" },
        new VaultEntry { Title = "fabrikam.com", Username = "sam", Password = "Kp6-v9!Qe7#Lw2@Rz5$Tn8%Xc42", Url = "https://fabrikam.com" },
        new VaultEntry { Title = "northwind.dev", Username = "sam@northwind.dev", Password = "Kp7-v9!Qe7#Lw2@Rz5$Tn8%Xc49", Url = "https://northwind.dev" },
        new VaultEntry { Title = "keypaste", Notes = "Release notes live in the repository." },
        new VaultEntry { Title = "Host", GroupPath = "Host", Username = "sam", Password = "Kp8-v9!Qe7#Lw2@Rz5$Tn8%Xc56", Url = "https://panel.host.example" },
        new VaultEntry { Title = "imports.csv", GroupPath = "imports", Notes = "Imported 3 Nov 2026." },
    ];

    // The design's .env.newsletter in its order: each variable, its value, and whether the value is shown in the clear.
    private static readonly (string Key, string Value, bool Plain)[] _sampleVariables =
    [
        ("DATABASE_URL", "postgresql://app:demo@db.internal/newsletter", false),
        ("RESEND_API_KEY", "demo-re-4c8b2f", false),
        ("NEWSLETTER_FROM", "news@acme.dev", true),
        ("NEWSLETTER_LIST_ID", "demo-list-77", false),
        ("SENTRY_DSN", "https://demo@sentry.acme.dev/4", false),
        ("NODE_ENV", "production", true),
    ];

    // The other project items' one variable each, so the project counts the design's three.
    private static readonly Dictionary<string, FieldWrite> _sampleOtherVariables = new(StringComparer.Ordinal)
    {
        [".env.release"] = new FieldWrite("RELEASE_TOKEN", "demo-rel-9a1c", Type: FieldType.Secret),
        [".env"] = new FieldWrite("PORT", "8080", Protect: false, Type: FieldType.Text),
    };

    // The design's counts: 341 items, CV 9, Host 8 and imports 7, the rest older items at the root beside an empty KeePassXC-Browser.
    private const int _sampleTotal = 341;

    // Older notes in each folder, beside the listed Host and imports.csv, which those folders also hold.
    private static readonly (string GroupPath, int Count)[] _sampleFolders = [("CV", 9), ("Host", 7), ("imports", 6)];

    // The design's three Security findings: older items each with a weak password of its own.
    private static readonly string[] _sampleWeak = ["sunshine", "letmein", "dragon"];

    /// <summary>The main window's drawn states, by the IDs <see cref="DrawMainWindowStates"/> writes.</summary>
    internal static readonly string[] MainWindowStates = ["app-01-main", "app-02-no-access", "app-03-hover", "app-04-editing", "app-07-search"];

    /// <summary>The main window's drawn states from the design's sample vault, each under its state ID.</summary>
    internal static void DrawMainWindowStates(string output)
    {
        var directory = Directory.CreateTempSubdirectory("keypaste-design-sample-").FullName;

        try
        {
            var path = Path.Combine(directory, "Personal vault.kdbx");
            FillDesignSample(path);

            using var session = new AppVaultSession(CheapKeyDerivation.Policy, new ManualClock(_sampleNow), home: directory);

            using (var master = TempVault.Secret(_master))
            {
                Assert.Equal(UnlockOutcome.Opened, session.TryUnlock(path, master.Value));
            }

            using var shell = new ShellViewModel(session, directory, null, clipboard: new FakeClipboard(), clock: new ManualClock(_sampleNow));
            var window = new MainWindow { Width = _width, Height = _height };
            window.FindControl<ContentControl>("Root")!.Content = new ShellView { DataContext = shell };
            window.Show();

            shell.Current = Destinations.Of(DestinationKind.Entries);
            var entries = Assert.IsType<EntriesViewModel>(shell.Content);
            entries.GroupByCommand.Execute(ListGrouping.None);
            entries.Selected = entries.Rows.First(row => row.Title == ".env.newsletter");
            // The design draws the item's Details open.
            entries.Detail!.IsDetailsOpen = true;
            Save(window, output, "app-02-no-access");

            // An agent holding an Always allow until the vault locks names itself in the access strip.
            SetDrawnState(shell.AccessStrip, nameof(AccessStripViewModel.Sentence), "Claude Code has access until lock");
            SetDrawnState(shell.AccessStrip, nameof(AccessStripViewModel.OffersEnd), true);
            SetDrawnState(shell.AccessStrip, nameof(AccessStripViewModel.IsShown), true);
            Save(window, output, "app-01-main");

            var pointed = window.GetVisualDescendants().OfType<FieldRow>().First(row => row.IsEffectivelyVisible && row.Label == "DATABASE_URL");
            WindowInput.Hover(window, pointed);
            Save(window, output, "app-03-hover");
            WindowInput.Leave(window);

            entries.Detail!.EditPartCommand.Press(ItemParts.Field("NEWSLETTER_FROM"));
            WindowInput.Drain();
            Save(window, output, "app-04-editing");
            entries.Detail.RestoreCommand.Press();

            shell.SearchBar.Run("env");
            WindowInput.Drain();
            Save(window, output, "app-07-search");
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    private static void FillDesignSample(string path)
    {
        if (!ProjectTag.TryFor(_sampleProject, EnvProfileNames.Default, out var tag, out var invalid))
        {
            throw new InvalidOperationException(invalid);
        }

        List<string> order = [.. _sampleItems.Select(item => item.Title)];

        using (var vault = ClaimedVault.Create(path, _master))
        {
            foreach (var entry in _sampleItems)
            {
                // A project item is a root item tagged into the project holding its variables, typed so their order is kept.
                if (entry.Title == ".env.newsletter")
                {
                    vault.CreateEntry(entry, [.. _sampleVariables.Select(variable => new FieldWrite(variable.Key, variable.Value, Protect: !variable.Plain, Type: variable.Plain ? FieldType.Text : FieldType.Secret))], [tag]);
                }
                else if (_sampleOtherVariables.TryGetValue(entry.Title, out var variable))
                {
                    vault.CreateEntry(entry, [variable], [tag]);
                }
                else
                {
                    vault.AddEntry(entry);
                }
            }

            foreach (var (groupPath, count) in _sampleFolders)
            {
                for (var i = 1; i <= count; i++)
                {
                    vault.AddEntry(new VaultEntry { Title = $"{groupPath} note {i}", GroupPath = groupPath, Notes = "Kept for reference." });
                    order.Add($"{groupPath} note {i}");
                }
            }

            for (var i = 1; order.Count < _sampleTotal; i++)
            {
                var weak = i <= _sampleWeak.Length ? _sampleWeak[i - 1] : null;
                vault.AddEntry(new VaultEntry { Title = $"site{i}.example", Username = "sam", Password = weak ?? $"Kq{i}-v9!Qe7#Lw2@Rz5$Tn8%Xc{i}", Url = $"https://site{i}.example" });
                order.Add($"site{i}.example");
            }

            Assert.Equal(GroupOutcome.Created, vault.CreateGroup(string.Empty, "KeePassXC-Browser", out _));
            vault.Save();
        }

        // Newest first in the design's order: the project item changed an hour ago, each item after it a minute older, all created on 3 Nov 2026.
        ForeignEdit.InFile(path, _master, database =>
        {
            foreach (var entry in database.RootGroup.GetEntries(true))
            {
                var at = _sampleNow.UtcDateTime.AddHours(-1).AddMinutes(-order.IndexOf(entry.Strings.ReadSafe(KeePassLib.PwDefs.TitleField)));
                entry.CreationTime = _sampleCreated;
                entry.LastModificationTime = at;
                entry.LastAccessTime = at;
                entry.LocationChanged = at;
            }
        });
    }
}
