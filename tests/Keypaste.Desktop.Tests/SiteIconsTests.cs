using System.Net;
using Avalonia;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.VisualTree;
using Keypaste.Core;
using Keypaste.Desktop.Controls;
using Keypaste.Desktop.Navigation;
using Keypaste.Desktop.Preferences;
using Keypaste.Desktop.Tests.Rendering;
using Keypaste.Desktop.ViewModels.Items;
using Xunit;

namespace Keypaste.Desktop.Tests;

/// <summary>A row and the item's header show their website's icon from the library, asked for only while they are on screen and a vault is open.</summary>
[Trait("Level", "UI")]
public sealed class SiteIconsTests
{
    [Fact]
    public Task The_row_and_the_header_show_the_websites_icon_and_only_the_icon_changes() => HeadlessSession.On(() =>
    {
        using var library = new FakeIconLibrary { Answer = site => site == "github.com" ? $"github.com {FakeIconLibrary.Square}\n" : null };
        using var shell = new RenderedShell("keypaste-site-icons-", vault =>
        {
            Add(vault, "Village library", "https://library.example.org/catalogue");
            Add(vault, "Look-alike", "https://github.com.example.net/login");
            Add(vault, "Home router", "http://192.168.1.1");
        }, siteIcons: library.For);
        library.Hold();
        var row = Open(shell, "github");
        var header = shell.Named<IconTile>("ItemTile");

        var before = (Row: row.Bounds, Header: header.Bounds, Drawn: KindOf(row).Bounds, Read: Read(shell.Window));
        Assert.Null(row.SiteIcon);
        Assert.Equal("globe", KindOf(row).Icon);
        Settle(shell, library, () => library.Asked.Count == 3);
        shell.Frame();
        Assert.Null(row.SiteIcon);

        library.Release();
        Settle(shell, library, () => row.SiteIcon is not null && header.SiteIcon is not null);
        shell.Frame();

        // A site is asked for once for its row and its header, by its registered name alone.
        Assert.Equal(["example.net", "example.org", "github.com"], library.Asked.Order(StringComparer.Ordinal));
        Assert.Equal(before, (row.Bounds, header.Bounds, KindOf(row).Bounds, Read(shell.Window)));
        Assert.True(KindOf(row).IsFilled);
        Assert.Equal(Colour(shell, "KpInk"), ((ISolidColorBrush)KindOf(row).Foreground!).Color);
        Assert.Equal(Colour(shell, "KpInk"), ((ISolidColorBrush)KindOf(header).Foreground!).Color);
        Assert.Equal(Colour(shell, "KpFillControl"), ((ISolidColorBrush)header.Background!).Color);
        Assert.Null(row.Background);

        foreach (var title in new[] { "Village library", "Look-alike", "Home router" })
        {
            Assert.Null(Tile(shell, title).SiteIcon);
            Assert.False(KindOf(Tile(shell, title)).IsFilled);
        }
    });

    [Fact]
    public Task Locking_forgets_the_icons_and_a_locked_vault_asks_for_none() => HeadlessSession.On(() =>
    {
        using var library = new FakeIconLibrary();
        using var shell = new RenderedShell("keypaste-site-icons-lock-", vault => Add(vault, "Waiting", "https://example.org"), siteIcons: library.For);
        var icons = shell.Shell.SiteIcons!;
        library.Hold();
        Open(shell, "github");
        Settle(shell, library, () => library.UnderWay == 2);

        shell.PressLock();
        shell.UntilLocked();
        Until(() => library.UnderWay == 0);
        library.Release();
        library.Clock.Advance(TimeSpan.FromHours(1));
        RenderedShell.Drain();

        Assert.Equal(2, library.Asked.Count);
        Assert.Null(icons.Show("https://github.com", _ => Assert.Fail("a locked vault's icon was still known")));
        Assert.Equal(0, library.Clock.PendingTimers);
    });

    [Fact]
    public Task Of_ten_thousand_items_only_those_on_screen_are_asked_for_and_few_at_once() => HeadlessSession.On(() =>
    {
        using var library = new FakeIconLibrary();
        using var shell = new RenderedShell("keypaste-site-icons-many-", vault => AddSites(vault, 10_000), siteIcons: library.For);
        shell.Show<EntriesViewModel>(DestinationKind.Entries);
        shell.Frame();
        var list = shell.Named<ListBox>("Rows");
        var first = OnScreen(list);
        Assert.InRange(first.Count, 10, 60);

        Settle(shell, library, () => first.All(tile => tile.SiteIcon is not null));

        Assert.InRange(library.Asked.Count, 10, 60);
        Assert.InRange(library.MostAtOnce, 1, SiteIcons.AtOnce);

        // Scrolled past without stopping, the rows between ask for nothing.
        var asked = library.Asked.Count;
        var scroll = list.GetVisualDescendants().OfType<ScrollViewer>().First();

        for (var y = 2_000; y <= 100_000; y += 2_000)
        {
            scroll.Offset = new Vector(0, y);
            RenderedShell.Drain();
        }

        Assert.Equal(asked, library.Asked.Count);
        Settle(shell, library, () => OnScreen(list).All(tile => tile.SiteIcon is not null));
        Assert.InRange(library.Asked.Count - asked, 10, 60);

        // Back at the top the icons are known, so a row never shows its kind's first.
        scroll.Offset = default;
        shell.Window.UpdateLayout();
        Assert.All(OnScreen(list), tile => Assert.NotNull(tile.SiteIcon));
    });

    [Fact]
    public Task Offline_mode_holds_them_and_they_come_once_it_is_off() => HeadlessSession.On(() =>
    {
        using var library = new FakeIconLibrary();
        using var shell = new RenderedShell("keypaste-site-icons-offline-", siteIcons: library.For);
        var preferences = shell.Shell.Preferences;
        preferences.Update(settings => settings with { OfflineMode = true });
        var row = Open(shell, "github");
        library.Clock.Advance(TimeSpan.FromHours(1));
        RenderedShell.Drain();
        Assert.Empty(library.Asked);

        library.Hold();
        preferences.Update(settings => settings with { OfflineMode = false });
        Settle(shell, library, () => library.UnderWay == 1);
        preferences.Update(settings => settings with { OfflineMode = true });
        Until(() => library.UnderWay == 0);
        library.Release();
        library.Clock.Advance(TimeSpan.FromHours(1));
        RenderedShell.Drain();
        Assert.Single(library.Asked);
        Assert.Null(row.SiteIcon);

        preferences.Update(settings => settings with { OfflineMode = false });
        Settle(shell, library, () => row.SiteIcon is not null);
        Assert.Equal(["github.com", "github.com"], library.Asked);
    });

    /// <summary>The library refuses past about 300 requests a minute. Looking fast through a vault of 1,000 websites stays under that, and the rows waited on get their icons with nothing done.</summary>
    [Fact]
    public Task A_thousand_websites_stay_under_the_librarys_limit_and_every_icon_comes() => HeadlessSession.On(() =>
    {
        using var library = new FakeIconLibrary();
        using var shell = new RenderedShell("keypaste-site-icons-limit-", vault => AddSites(vault, 1_000), siteIcons: library.For);
        shell.Show<EntriesViewModel>(DestinationKind.Entries);
        shell.Frame();
        var list = shell.Named<ListBox>("Rows");
        var scroll = list.GetVisualDescendants().OfType<ScrollViewer>().First();
        var pages = (int)Math.Ceiling(scroll.Extent.Height / scroll.Viewport.Height);
        Assert.True(pages > 20, $"only {pages} pages");

        for (var page = 0; page < pages; page++)
        {
            scroll.Offset = new Vector(0, page * scroll.Viewport.Height);
            shell.Window.UpdateLayout();
            library.Clock.Advance(TimeSpan.FromMilliseconds(500));
            Until(() => library.MostInAMinute >= SiteIcons.PerMinute || OnScreen(list).All(tile => tile.SiteIcon is not null));
        }

        Assert.Equal(200, library.MostInAMinute);
        Assert.Contains(OnScreen(list), tile => tile.SiteIcon is null);

        for (var page = pages - 1; page >= 0; page--)
        {
            scroll.Offset = new Vector(0, page * scroll.Viewport.Height);
            shell.Window.UpdateLayout();
            // The limit is a minute's, so two minutes of the library's own clock are enough however long each look takes here.
            var ends = library.Clock.GetUtcNow() + TimeSpan.FromMinutes(2);
            RenderedShell.Drain();

            while (!OnScreen(list).All(tile => tile.SiteIcon is not null))
            {
                Assert.True(library.Clock.GetUtcNow() < ends, $"page {page} still waits for an icon");
                library.Clock.Advance(TimeSpan.FromMilliseconds(250));
                Thread.Sleep(5);
                RenderedShell.Drain();
            }
        }

        Assert.Equal(1_001, library.Asked.Count);
        Assert.Equal(1_001, library.Asked.Distinct(StringComparer.Ordinal).Count());
        Assert.InRange(library.MostInAMinute, 1, 250);
    });

    /// <summary>An answer that arrives as the list moves asks for the rows that have settled, not for one just scrolled into view.</summary>
    [Fact]
    public Task An_answer_asks_for_no_row_that_has_not_settled() => HeadlessSession.On(() =>
    {
        using var library = new FakeIconLibrary();
        using var shell = new RenderedShell("keypaste-site-icons-past-", vault => AddSites(vault, 500), siteIcons: library.For);
        shell.Show<EntriesViewModel>(DestinationKind.Entries);
        shell.Frame();
        library.Hold();
        Settle(shell, library, () => library.UnderWay == SiteIcons.AtOnce);

        var list = shell.Named<ListBox>("Rows");
        list.GetVisualDescendants().OfType<ScrollViewer>().First().Offset = new Vector(0, 6_000);
        shell.Window.UpdateLayout();
        library.Release();
        Until(() => library.UnderWay == 0);
        Assert.Equal(SiteIcons.AtOnce, library.Asked.Count);

        Settle(shell, library, () => OnScreen(list).All(tile => tile.SiteIcon is not null));
    });

    /// <summary>One site that fails holds back no other; it alone is left for a while.</summary>
    [Fact]
    public Task A_site_that_fails_holds_back_no_other() => HeadlessSession.On(() =>
    {
        using var library = new FakeIconLibrary { Answer = site => site == "site0.com" ? string.Empty : $"{site} {FakeIconLibrary.Square}\n" };
        using var shell = new RenderedShell("keypaste-site-icons-one-", vault => AddSites(vault, 30), siteIcons: library.For);
        shell.Show<EntriesViewModel>(DestinationKind.Entries);
        shell.Frame();
        var tiles = OnScreen(shell.Named<ListBox>("Rows"));

        Settle(shell, library, () => tiles.Count(tile => tile.SiteIcon is null) == 1);

        library.Clock.Advance(SiteIcons.AfterFailure - TimeSpan.FromSeconds(1));
        RenderedShell.Drain();
        Assert.Single(library.Asked, site => site == "site0.com");
    });

    /// <summary>After a refusal the site it met goes last, so one that fails every time can't keep the rest from their icons.</summary>
    [Fact]
    public Task A_site_the_library_refused_is_asked_for_after_the_rest() => HeadlessSession.On(() =>
    {
        using var library = new FakeIconLibrary { Answer = site => site == "site0.com" ? string.Empty : $"{site} {FakeIconLibrary.Square}\n", Failure = HttpStatusCode.TooManyRequests };
        using var shell = new RenderedShell("keypaste-site-icons-last-", vault => AddSites(vault, 30), siteIcons: library.For);
        shell.Show<EntriesViewModel>(DestinationKind.Entries);
        shell.Frame();
        var tiles = OnScreen(shell.Named<ListBox>("Rows"));
        // The others wait for their answers, so the refusal always comes while they still lack their icons.
        library.Hold(except: "site0.com");
        Settle(shell, library, () => Refused(library));
        Assert.True(tiles.Count(tile => tile.SiteIcon is null) > 1);

        library.Release();
        library.Clock.Advance(SiteIcons.AfterFailure);
        Until(() => tiles.Count(tile => tile.SiteIcon is null) == 1 && library.Asked.Count(site => site == "site0.com") == 2);
        // The last few are asked for at once, in no order.
        Assert.Contains("site0.com", library.Asked.TakeLast(SiteIcons.AtOnce));
    });

    /// <summary>The wait runs from when the refusal came, however late that was, and then every icon comes by itself.</summary>
    [Fact]
    public Task A_refusal_that_comes_late_still_ends_in_every_icon() => HeadlessSession.On(() =>
    {
        using var library = new FakeIconLibrary { Answer = site => site == "site0.com" ? string.Empty : $"{site} {FakeIconLibrary.Square}\n", Failure = HttpStatusCode.TooManyRequests };
        using var shell = new RenderedShell("keypaste-site-icons-late-", vault => AddSites(vault, 30), siteIcons: library.For);
        shell.Show<EntriesViewModel>(DestinationKind.Entries);
        shell.Frame();
        var tiles = OnScreen(shell.Named<ListBox>("Rows"));
        library.Hold();
        Settle(shell, library, () => library.UnderWay == SiteIcons.AtOnce);
        Assert.Contains("site0.com", library.Asked);

        library.Clock.Advance(SiteIcons.AfterFailure);
        library.Release();
        Until(() => Refused(library));
        library.Answer = site => $"{site} {FakeIconLibrary.Square}\n";

        library.Clock.Advance(SiteIcons.AfterFailure - TimeSpan.FromSeconds(1));
        RenderedShell.Drain();
        Assert.Single(library.Asked, site => site == "site0.com");

        library.Clock.Advance(TimeSpan.FromSeconds(1));
        Until(() => tiles.All(tile => tile.SiteIcon is not null));
        Assert.Equal(2, library.Asked.Count(site => site == "site0.com"));
    });

    /// <summary>A lock of any vault forgets every site, so none is remembered for a vault that is locked; a row still on screen keeps its icon.</summary>
    [Fact]
    public Task A_lock_forgets_every_site_and_leaves_what_is_drawn() => HeadlessSession.On(() =>
    {
        using var library = new FakeIconLibrary();
        using var shell = new RenderedShell("keypaste-site-icons-forgets-", siteIcons: library.For);
        var row = Open(shell, "github");
        Settle(shell, library, () => row.SiteIcon is not null);

        shell.Shell.SiteIcons!.Forget();
        Assert.NotNull(row.SiteIcon);

        using var again = shell.Shell.SiteIcons.Show("https://github.com", _ => { });
        Settle(shell, library, () => library.Asked.Count == 2);
        Assert.Equal(["github.com", "github.com"], library.Asked);
    });

    /// <summary>A lock ends the icons of its unlock, and the library still counts what the app asked before it.</summary>
    [Fact]
    public Task The_limit_of_a_minute_holds_across_a_lock() => HeadlessSession.On(() =>
    {
        using var home = new TempHome();
        using var library = new FakeIconLibrary();
        var preferences = new DesktopPreferences(home.Path);

        using (var before = library.For(preferences))
        {
            AskFor(before, "before", SiteIcons.PerMinute);
            library.Clock.Advance(SiteIcons.Settled);
            Until(() => library.Asked.Count == SiteIcons.PerMinute && library.UnderWay == 0);
        }

        using var after = library.For(preferences);
        AskFor(after, "after", 1);
        library.Clock.Advance(TimeSpan.FromSeconds(30));
        RenderedShell.Drain();
        Assert.Equal(0, library.Limits.Free(library.Clock.GetUtcNow()));
        Assert.DoesNotContain("after0.com", library.Asked);

        library.Clock.Advance(TimeSpan.FromSeconds(30));
        Until(() => library.Asked.Contains("after0.com"));
        Assert.Equal(SiteIcons.PerMinute, library.MostInAMinute);
    });

    [Fact]
    public Task The_wait_after_a_refusal_holds_across_a_lock() => HeadlessSession.On(() =>
    {
        using var home = new TempHome();
        using var library = new FakeIconLibrary { Answer = _ => string.Empty, Failure = HttpStatusCode.TooManyRequests };
        var preferences = new DesktopPreferences(home.Path);

        using (var before = library.For(preferences))
        {
            AskFor(before, "before", 1);
            library.Clock.Advance(SiteIcons.Settled);
            Until(() => library.Limits.Free(library.Clock.GetUtcNow()) == 0);
        }

        using var after = library.For(preferences);
        AskFor(after, "after", 1);
        library.Clock.Advance(SiteIcons.AfterFailure - TimeSpan.FromSeconds(1));
        RenderedShell.Drain();
        Assert.Equal(["before0.com"], library.Asked);

        library.Clock.Advance(TimeSpan.FromSeconds(1));
        Until(() => library.Asked.Count == 2);
        Assert.Equal(["before0.com", "after0.com"], library.Asked);
    });

    /// <summary>A lock closes the transport while a request may not have reached it yet, which is no fault to report.</summary>
    [Fact]
    public Task A_request_that_meets_a_closed_transport_at_a_lock_ends_quietly() => HeadlessSession.On(() =>
    {
        using var home = new TempHome();
        List<Exception> unobserved = [];
        void Seen(object? sender, UnobservedTaskExceptionEventArgs e) => unobserved.Add(e.Exception);
        TaskScheduler.UnobservedTaskException += Seen;

        try
        {
            for (var i = 0; i < 10; i++)
            {
                using var library = new FakeIconLibrary { ClosesFirst = true };
                library.Hold();
                var icons = library.For(new DesktopPreferences(home.Path));
                icons.Show("https://github.com", _ => { });
                library.Clock.Advance(SiteIcons.Settled);
                Until(() => library.UnderWay == 1);
                icons.Dispose();
                Until(() => library.UnderWay == 0);
            }

            Thread.Sleep(100);
            GC.Collect();
            GC.WaitForPendingFinalizers();
            Assert.Empty(unobserved);
        }
        finally
        {
            TaskScheduler.UnobservedTaskException -= Seen;
        }
    });

    [Theory]
    [InlineData(HttpStatusCode.ServiceUnavailable)]
    [InlineData(HttpStatusCode.TooManyRequests)]
    public Task A_library_that_fails_is_left_alone_for_a_while(HttpStatusCode failure) => HeadlessSession.On(() =>
    {
        using var library = new FakeIconLibrary { Answer = _ => string.Empty, Failure = failure };
        using var shell = new RenderedShell("keypaste-site-icons-fails-", siteIcons: library.For);
        var row = Open(shell, "github");
        Settle(shell, library, () => library.Asked.Count == 1);
        var failed = library.LastAsked;
        library.Answer = site => $"{site} {FakeIconLibrary.Square}\n";

        Until(() =>
        {
            library.Clock.Advance(TimeSpan.FromSeconds(1));
            return row.SiteIcon is not null;
        });

        Assert.Equal(2, library.Asked.Count);
        Assert.True(library.LastAsked - failed >= SiteIcons.AfterFailure, $"asked again after {library.LastAsked - failed}");
    });

    [Theory]
    [InlineData("github.com M1 1L2 2<script>\n")]
    [InlineData("github.com url(https://evil.example)\n")]
    [InlineData("example.net M2 2H22V22H2Z\n")]
    [InlineData("github.com\n")]
    public Task An_answer_that_is_no_icon_leaves_the_kinds(string answer) => HeadlessSession.On(() =>
    {
        using var library = new FakeIconLibrary { Answer = _ => answer };
        using var shell = new RenderedShell("keypaste-site-icons-hostile-", siteIcons: library.For);
        var row = Open(shell, "github");
        Settle(shell, library, () => library.Asked.Count == 1 && library.UnderWay == 0);
        RenderedShell.Drain();
        shell.Frame();

        Assert.Null(row.SiteIcon);
        Assert.Equal("globe", KindOf(row).Icon);
        Assert.False(KindOf(row).IsFilled);
    });

    /// <summary>An outline that reaches past the grid is cut at the icon's edge, so it can't fill the header's tile or draw over the words beside it.</summary>
    [Fact]
    public Task An_icon_draws_nothing_outside_its_own_square() => HeadlessSession.On(() =>
    {
        using var library = new FakeIconLibrary { Answer = site => $"{site} M-20 -20H40V40H-20Z\n" };
        using var shell = new RenderedShell("keypaste-site-icons-large-", siteIcons: library.For);
        var row = Open(shell, "github");
        var header = shell.Named<IconTile>("ItemTile");
        Settle(shell, library, () => row.SiteIcon is not null && header.SiteIcon is not null);
        var after = shell.Frame();
        CutAtItsSquare(shell, KindOf(row), after);
        CutAtItsSquare(shell, KindOf(header), after);
    });

    private static void CutAtItsSquare(RenderedShell shell, KpIcon icon, DrawnFrame frame)
    {
        var origin = icon.TranslatePoint(new Point((icon.Bounds.Width - icon.Size) / 2, (icon.Bounds.Height - icon.Size) / 2), shell.Window)!.Value;
        var half = icon.Size / 2;
        Assert.True(frame.LightAt(origin + new Point(half, half)) > 0.6, "the icon's middle is not in the text's colour");
        Assert.True(frame.LightAt(origin + new Point(2, 2)) > 0.6, "the icon does not fill its square");

        foreach (var beside in new Point[] { new(-2, half), new(icon.Size + 1, half), new(half, -2), new(half, icon.Size + 1) })
        {
            Assert.True(frame.LightAt(origin + beside) < 0.3, $"the icon is drawn at {beside}, outside its square");
        }
    }

    private static void AskFor(SiteIcons icons, string name, int count)
    {
        for (var i = 0; i < count; i++)
        {
            icons.Show($"https://{name}{i}.com", _ => { });
        }
    }

    private static void Add(Vault vault, string title, string url) =>
        vault.AddEntry(new VaultEntry { Title = title, Username = "sam", Password = "example-password", Url = url });

    private static void AddSites(Vault vault, int count)
    {
        for (var i = 0; i < count; i++)
        {
            vault.AddEntry(new VaultEntry { Title = $"site {i:D5}", Password = $"example-password-{i}", Url = $"https://site{i}.com" });
        }
    }

    private static IconTile Open(RenderedShell shell, string title)
    {
        var entries = shell.Show<EntriesViewModel>(DestinationKind.Entries);
        entries.Selected = entries.Rows.Single(row => row.Title == title);
        shell.Frame();
        return Tile(shell, title);
    }

    private static IconTile Tile(RenderedShell shell, string title) =>
        shell.Named<ListBox>("Rows").GetVisualDescendants().OfType<IconTile>().Single(tile => tile.IsEffectivelyVisible && tile.DataContext is EntryRow row && row.Title == title);

    private static List<IconTile> OnScreen(ListBox list) =>
        [.. list.GetVisualDescendants().OfType<IconTile>().Where(tile => tile.IsEffectivelyVisible && tile.DataContext is EntryRow { Url.Length: > 0 })];

    private static KpIcon KindOf(IconTile tile) => Assert.Single(tile.GetVisualDescendants().OfType<KpIcon>());

    private static Color Colour(RenderedShell shell, string token)
    {
        Assert.True(shell.Window.TryFindResource(token, shell.Window.ActualThemeVariant, out var brush));
        return ((ISolidColorBrush)brush!).Color;
    }

    /// <summary>Every name and role a screen reader finds in the window.</summary>
    private static string Read(Window window) => string.Join('\n', Peers(ControlAutomationPeer.CreatePeerForElement(window)).Select(peer => $"{peer.GetAutomationControlType()} {peer.GetName()} {peer.GetHelpText()}"));

    private static IEnumerable<AutomationPeer> Peers(AutomationPeer peer) => peer.GetChildren().SelectMany(Peers).Prepend(peer);

    private static void Settle(RenderedShell shell, FakeIconLibrary library, Func<bool> done)
    {
        library.Clock.Advance(SiteIcons.Settled);
        Until(done);
        shell.Window.UpdateLayout();
    }

    // The library has answered before the app has taken the answer, and the wait runs from when the app takes it.
    private static bool Refused(FakeIconLibrary library) => library.Limits.Free(library.Clock.GetUtcNow()) == 0;

    internal static void Until(Func<bool> done)
    {
        var until = DateTime.UtcNow.AddSeconds(20);
        RenderedShell.Drain();

        while (!done())
        {
            Assert.True(DateTime.UtcNow < until, "what was waited for did not happen");
            Thread.Sleep(5);
            RenderedShell.Drain();
        }
    }
}
