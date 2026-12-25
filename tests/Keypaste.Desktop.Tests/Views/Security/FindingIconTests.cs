using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using KeePassLib;
using Keypaste.Core;
using Keypaste.Core.Tests;
using Keypaste.Desktop.Controls;
using Keypaste.Desktop.Navigation;
using Keypaste.Desktop.Presentation;
using Keypaste.Desktop.Tests.Rendering;
using Keypaste.Desktop.Tests.Views.Items;
using Keypaste.Desktop.ViewModels.Security;
using Keypaste.Desktop.ViewModels.Suggestions;
using Keypaste.Desktop.Views.Security;
using Keypaste.Desktop.Views.Shell;
using Xunit;

namespace Keypaste.Desktop.Tests.Views.Security;

/// <summary>Findings show the icon of the item's kind, as Items does: neither an icon stored in the vault nor the item's website replaces it.</summary>
[Trait("Level", "UI")]
public sealed class FindingIconTests
{
    [Fact]
    public Task Findings_follow_the_item_even_when_two_items_have_the_same_name() => HeadlessSession.On(async () =>
    {
        using var file = new TempVault();
        EntryName stored = new("work", "Deploy");
        EntryName plain = new("home", "Deploy");
        using (var vault = ClaimedVault.Open(file.Path_, TempVault.Password))
        {
            const string shared = "example-pair-9VV5-vTHx";
            Add(vault, stored, ItemKind.Login, "https://github.com", shared);
            Add(vault, plain, ItemKind.ApiKey, "https://github.com", shared);
            vault.Save();
        }

        ForeignEdit.InFile(file.Path_, TempVault.Password, database =>
        {
            PwCustomIcon icon = new(new PwUuid(true), StoredIconTests.Png);
            database.CustomIcons.Add(icon);
            database.RootGroup.GetEntries(true).Single(entry => entry.ParentGroup.Name == stored.GroupPath).CustomIconUuid = icon.Uuid;
        });

        using var context = new UnlockedScreens(file.Path_, TempVault.Password, home: file.Home);
        using var model = new RecommendationsViewModel(context.Session, file.Home);
        await model.Checking.ConfigureAwait(true);
        var page = new RecommendationsView { DataContext = model };
        var frame = new PlaceFrame
        {
            Screen = DestinationKind.Recommendations,
            Sections = model.Sections,
            SectionIsOpen = true,
            PageScrolls = false,
            WarnTile = true,
            Page = page,
        };
        var window = new Window { Width = 1100, Height = 640, Content = frame };
        window.Show();
        try
        {
            var header = frame.FindControl<IconTile>("PlaceTile")!;
            var app = Application.Current!;
            Assert.True(app.TryGetResource("KpWarnTint", app.ActualThemeVariant, out var warning));
            foreach (var name in new[] { stored, plain, stored })
            {
                var pane = context.Open(name);
                var row = context.Entries.Selected!;
                frame.Section = model.ChosenSection = model.Sections.Single(section => section.Finding?.Page is ReminderRow item && item.Finding.Entry == name);
                Dispatcher.UIThread.RunJobs();
                var listed = Assert.Single(frame.GetVisualDescendants().OfType<IconTile>(), icon => ReferenceEquals(icon.DataContext, frame.Section));
                Assert.Equal(new Size(16, 16), listed.Bounds.Size);
                Assert.Contains("warn", header.Classes);
                Assert.Equal(warning, header.Background);
                foreach (var shown in new[] { listed, header })
                {
                    Assert.True(shown.IsEffectivelyVisible);
                    Assert.Equal(row.Icon, shown.Icon);
                    Assert.Empty(shown.GetVisualDescendants().OfType<Image>());
                }

                var tile = Assert.Single(page.GetVisualDescendants().OfType<IconTile>(), icon => icon.IsEffectivelyVisible);
                Assert.Equal(new Size(30, 30), tile.Bounds.Size);
                Assert.Equal(name == stored ? "globe" : "key", tile.Icon);
                Assert.Equal(row.Icon, tile.Icon);
                Assert.Equal(pane.KindIcon, tile.Icon);
                var glyph = tile.GetVisualDescendants().OfType<KpIcon>().Single();
                Assert.True(glyph.IsEffectivelyVisible);
                Assert.Equal(tile.Icon, glyph.Icon);
                Assert.Empty(tile.GetVisualDescendants().OfType<Image>());
            }

            frame.Section = model.ChosenSection = model.Sections.Single(section => section.Finding?.Page is ReusedPassword);
            Dispatcher.UIThread.RunJobs();
            Assert.Equal("key", header.Icon);
            var logins = page.GetVisualDescendants().OfType<IconTile>().Where(tile => tile.IsEffectivelyVisible).ToList();
            Assert.Equal(2, logins.Count);
            foreach (var tile in logins)
            {
                var login = Assert.IsType<PasswordRow>(tile.DataContext);
                var pane = context.Open(login.Finding.Entry);
                Assert.Equal(new Size(16, 16), tile.Bounds.Size);
                Assert.Equal(pane.KindIcon, tile.Icon);
                Assert.Empty(tile.GetVisualDescendants().OfType<Image>());
            }
        }
        finally
        {
            window.Close();
        }
    });

    [Fact]
    public async Task A_service_a_lookalike_a_local_host_or_no_website_does_not_replace_the_kind()
    {
        string[] urls =
        [
            "https://github.com/login", "github.com", "https://gist.github.com/me", "HTTPS://Dashboard.Stripe.COM/test/apikeys",
            "https://mail.google.com", "https://twitter.com/home", "  https://linear.app  ", "https://github.com.evil.example",
            "https://githubb.com", "https://my-github.com", "https://me.github.io", "https://github.co", "https://xn--gthub-n4a.com",
            "https://user@github.com", "ftp://github.com", "https://example.com", string.Empty, "http://localhost:3000", "localhost",
            "http://127.0.0.1:8080/admin", "http://[::1]:5432", "https://192.168.1.1", "10.0.0.5:8443", "http://[fe80::1]",
            "http://nas:5000", "https://printer.local", "http://router.lan", "https://hub.home.arpa",
        ];
        using var file = new TempVault();
        using (var vault = ClaimedVault.Open(file.Path_, TempVault.Password))
        {
            for (var i = 0; i < urls.Length; i++)
            {
                Add(vault, new EntryName(string.Empty, $"Login {i}"), ItemKind.Login, urls[i]);
            }

            vault.Save();
        }

        using var context = new UnlockedScreens(file.Path_, TempVault.Password, home: file.Home);
        using var model = new RecommendationsViewModel(context.Session, file.Home);
        await model.Checking;
        Assert.Equal(urls.Length, model.Reminders.Count);
        Assert.All(model.Reminders, row => Assert.Equal(EntryKinds.Icon(EntryKind.Login), row.Icon));
    }

    [Fact]
    public Task Every_kind_has_its_own_outline() => HeadlessSession.On(() =>
    {
        var app = Application.Current!;
        Assert.All(Enum.GetValues<EntryKind>(), kind =>
        {
            var id = EntryKinds.Icon(kind);
            Assert.True(app.TryGetResource("Icon." + id, ThemeVariant.Default, out var outline) && outline is Geometry, id);
        });
        Assert.False(app.TryGetResource("Service.github", ThemeVariant.Default, out _));
    });

    /// <summary>A key left in a note has one symbol, a page, in Security's list and in Suggestions (A41, key in notes).</summary>
    [Fact]
    public Task A_key_left_in_a_note_has_the_symbol_suggestions_gives_it() => HeadlessSession.On(async () =>
    {
        using var shell = new RenderedShell("keypaste-note-key-", vault => vault.AddEntry(new VaultEntry { Title = "Deploy notes", Notes = "LINEAR_API_KEY=lin_api_drawn4f6a9c2e7b", Kind = ItemKind.SecureNote }));
        await shell.Shell.Recommendations.Checking.ConfigureAwait(true);
        shell.Shell.LookForSuggestions();
        await shell.Shell.LookingForSuggestions.ConfigureAwait(true);
        WindowInput.Drain();

        var finding = Assert.Single(shell.Shell.Recommendations.FindingRows, row => row.Page is RecommendationRow);
        Assert.Equal("file-text", finding.Icon);
        Assert.Equal(finding.Icon, shell.Shell.Suggestions.Rows.Single(row => row.Suggestion.Kind == SetUpKind.NoteKeys).Suggestion.Icon);
    });

    private static void Add(Vault vault, EntryName name, ItemKind kind, string url, string password = "")
    {
        vault.AddEntry(new VaultEntry { GroupPath = name.GroupPath, Title = name.Title, Kind = kind, Url = url, Password = password });
        vault.SetExpiryUnchecked(name, AppClock.Start.AddDays(3));
    }
}
