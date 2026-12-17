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

    // The design's sample items, newest first, as its list shows them.
    private static readonly VaultEntry[] _sampleItems =
    [
        new VaultEntry { Title = "Postgres - Default", GroupPath = "", Username = "postgres", Password = "Kp1-v9!Qe7#Lw2@Rz5$Tn8%Xc7", Url = "postgres://db.acme.dev:5432" },
        new VaultEntry { Title = "release-checklist", GroupPath = "", Notes = "Tag, wait for the run, publish." },
        new VaultEntry { Title = "GitHub recovery codes", GroupPath = "", Password = "Kp2-v9!Qe7#Lw2@Rz5$Tn8%Xc14" },
        new VaultEntry { Title = "Home router", GroupPath = "", Username = "admin", Password = "Kp3-v9!Qe7#Lw2@Rz5$Tn8%Xc21", Url = "http://192.168.1.1" },
        new VaultEntry { Title = "dashboard.contoso.com", GroupPath = "", Username = "sam@northwind.dev", Password = "Kp4-v9!Qe7#Lw2@Rz5$Tn8%Xc28", Url = "https://dashboard.contoso.com" },
        new VaultEntry { Title = "Apple Developer", GroupPath = "", Notes = "Team ID in the membership page." },
        new VaultEntry { Title = "Developer ID Application", GroupPath = "", Password = "Kp5-v9!Qe7#Lw2@Rz5$Tn8%Xc35" },
        new VaultEntry { Title = "fabrikam.com", GroupPath = "", Username = "sam", Password = "Kp6-v9!Qe7#Lw2@Rz5$Tn8%Xc42", Url = "https://fabrikam.com" },
        new VaultEntry { Title = "northwind.dev", GroupPath = "", Username = "sam@northwind.dev", Password = "Kp7-v9!Qe7#Lw2@Rz5$Tn8%Xc49", Url = "https://northwind.dev" },
        new VaultEntry { Title = "keypaste", GroupPath = "", Notes = "Release notes live in the repository." },
        new VaultEntry { Title = "Host", GroupPath = "Host", Username = "sam", Password = "Kp8-v9!Qe7#Lw2@Rz5$Tn8%Xc56", Url = "https://panel.host.example" },
        new VaultEntry { Title = "imports.csv", GroupPath = "imports", Notes = "Imported 3 Nov 2026." },
        new VaultEntry { Title = "Resume", GroupPath = "CV", Notes = "Latest copy." },
        new VaultEntry { Title = "Netlify", GroupPath = "KeePassXC-Browser", Username = "sam@northwind.dev", Password = "Kp9-v9!Qe7#Lw2@Rz5$Tn8%Xc63", Url = "https://app.netlify.com" },
    ];

    // The design's .env.newsletter: each variable, its value, and whether the value is shown in the clear.
    private static readonly (string Key, string Value, bool Plain)[] _sampleVariables =
    [
        ("DATABASE_URL", "postgresql://app:demo@db.internal/newsletter", false),
        ("RESEND_API_KEY", "demo-re-4c8b2f", false),
        ("NEWSLETTER_FROM", "news@acme.dev", true),
        ("NEWSLETTER_LIST_ID", "demo-list-77", false),
        ("SENTRY_DSN", "https://demo@sentry.acme.dev/4", false),
        ("NODE_ENV", "production", true),
    ];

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

            using var session = new AppVaultSession(CheapKeyDerivation.Policy, new ManualClock(AppClock.Start), home: directory);

            using (var master = TempVault.Secret(_master))
            {
                Assert.Equal(UnlockOutcome.Opened, session.TryUnlock(path, master.Value));
            }

            using var shell = new ShellViewModel(session, directory, null, clipboard: new FakeClipboard(), clock: new ManualClock(AppClock.Start));
            var window = new MainWindow { Width = _width, Height = _height };
            window.FindControl<ContentControl>("Root")!.Content = new ShellView { DataContext = shell };
            window.Show();

            shell.Current = Destinations.Of(DestinationKind.Entries);
            var entries = Assert.IsType<EntriesViewModel>(shell.Content);
            entries.GroupByCommand.Execute(ListGrouping.None);
            entries.Selected = entries.Rows.First(row => row.Title == ".env.newsletter");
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
        using (var vault = ClaimedVault.Create(path, _master))
        {
            // keypaste keeps a project's variables as an item each, so the design's one item of six variables is drawn as an item outside
            // the project holding them as its fields, which the item pane shows as the design's does.
            var newsletter = new EntryName(string.Empty, ".env.newsletter");
            vault.AddEntry(new VaultEntry { Title = newsletter.Title, GroupPath = newsletter.GroupPath });
            Assert.True(vault.SetFields(newsletter, [.. _sampleVariables.Select(variable => new FieldWrite(variable.Key, variable.Value, Protect: !variable.Plain))]));
            ProjectVariables.Set(vault, _sampleProject, "NEWSLETTER_FROM", "news@acme.dev");

            foreach (var entry in _sampleItems)
            {
                vault.AddEntry(entry);
            }

            vault.Save();
        }

        // Newest first in the design's order: the project's item, then each sample item a minute older than the one before it.
        ForeignEdit.InFile(path, _master, database =>
        {
            var order = new[] { ".env.newsletter" }.Concat(_sampleItems.Select(item => item.Title)).ToList();
            order.Add(ProjectVariables.Home(_sampleProject).Title);

            foreach (var entry in database.RootGroup.GetEntries(true))
            {
                var at = DemoVault.WrittenAt.AddMinutes(-order.IndexOf(entry.Strings.ReadSafe(KeePassLib.PwDefs.TitleField)));
                entry.CreationTime = at;
                entry.LastModificationTime = at;
                entry.LastAccessTime = at;
                entry.LocationChanged = at;
            }
        });
    }
}
