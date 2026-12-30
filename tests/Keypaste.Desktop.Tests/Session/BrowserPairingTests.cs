using System.Globalization;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using Keypaste.Core;
using Keypaste.Core.Browser;
using Keypaste.Core.Home;
using Keypaste.Core.Tests;
using Keypaste.Desktop.Controls;
using Keypaste.Desktop.Globalization;
using Keypaste.Desktop.Preferences;
using Keypaste.Desktop.Resources;
using Keypaste.Desktop.Session;
using Keypaste.Desktop.Tests.Rendering;
using Keypaste.Desktop.ViewModels.Cards;
using Keypaste.Desktop.ViewModels.Settings;
using Keypaste.Desktop.Views.Cards;
using Keypaste.Desktop.Views.Settings;
using Keypaste.Messages.Ipc;
using Keypaste.Messages.Requests;
using Xunit;
using static Keypaste.Desktop.Tests.Session.DesktopApprovalTests;

namespace Keypaste.Desktop.Tests.Session;

/// <summary>
/// Pairing a browser with the app: a request brings the app's own window at once, with the code the extension shows and the build
/// the browser named, Deny focused, Pair armed after a moment and only for a name a new pairing can take; a Deny holds the next
/// request back unasked; Settings lists each pairing as it is made and Remove ends it; and a pick in a page fills with no window.
/// </summary>
[Trait("Level", "UI")]
public sealed partial class BrowserPairingTests
{
    private static readonly TimeSpan _wait = TimeSpan.FromSeconds(10);

    private static readonly string _key = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [GeneratedRegex(@"\b(grants?|granted|entry|entries|exposure|exposed|expose|sessions?|kdbx|stdio|profiles?|clients?)", RegexOptions.IgnoreCase)]
    private static partial Regex Retired();

    [Fact]
    public Task A_request_to_pair_shows_the_code_at_once_pairs_under_the_name_typed_and_Settings_lists_it() => HeadlessSession.On(async () =>
    {
        await using var app = await PromptedApp.StartAsync();
        using var browserFill = new BrowserFillViewModel(app.Authority, clock: app.Clock);
        Assert.True(browserFill.HasNoRows);

        await using var link = await AttachAsync(app, BrowserIdentity.ChromeWebStore);
        var pairing = link.PairAsync(Pair(app), Token).AsTask();
        var window = Assert.IsType<PairingWindow>(await app.PromptAsync());

        Assert.False(window.FindControl<TextBlock>("TitleText")!.IsVisible, "a pairing card showed a headline beside its code");
        Assert.Equal(PairingCode.Of(_key), Text(window, "CodeText"));
        Assert.Equal("Pair only if Chrome shows the same code.", Text(window, "CheckText"));
        Assert.Equal("keypaste's extension from the Chrome Web Store (kabnajpeogcbndlfgibmhiichfkgpdla)", Text(window, "IdentityText"));
        AssertNothingFocused(window, "the prompt opened with a control focused");
        Assert.True(window.FindControl<Button>("Allow")!.IsEffectivelyEnabled);
        Assert.DoesNotContain(window.GetVisualDescendants().OfType<Button>(), button => button.IsDefault);
        Assert.False(string.IsNullOrEmpty(window.FindControl<TextBox>("NameBox")!.Text));

        window.FindControl<TextBox>("NameBox")!.Text = "work laptop";
        await PromptedApp.AdvanceAsync(app.Clock, Keypaste.Desktop.Views.Cards.PromptWindow.FrontDelay);
        Click(window, "Allow");

        var reply = await pairing.WaitAsync(_wait, Token);
        Assert.Equal(new BrowserReply(BrowserOutcome.Done, string.Empty) { Pairing = "work laptop" }, reply);
        await PromptedApp.WithdrawnAsync(window);

        var row = Assert.Single(browserFill.Rows);
        Assert.Equal(("work laptop", "keypaste's extension from the Chrome Web Store (kabnajpeogcbndlfgibmhiichfkgpdla)"), (row.Name, row.Identity));
        Assert.StartsWith("Chrome · used just now", row.Summary, StringComparison.Ordinal);
    });

    [Theory]
    [InlineData("2026-12-13 14:00", "used just now")]
    [InlineData("2026-12-13 11:00", "used 3 hours ago")]
    [InlineData("2026-12-12 23:00", "used 15 hours ago")]
    [InlineData("2026-12-12 09:00", "used yesterday")]
    [InlineData("2026-12-11 18:00", "used 2 days ago")]
    [InlineData("2026-12-08 14:00", "used 5 days ago")]
    public void A_last_use_reads_as_how_long_ago_it_was(string at, string said) =>
        Assert.Equal(said, UseText.UsedAgo(Local(at), Local("2026-12-13 14:00")));

    private static DateTimeOffset Local(string at) => new(DateTime.SpecifyKind(DateTime.Parse(at, CultureInfo.InvariantCulture), DateTimeKind.Local));

    [Fact]
    public Task Pair_stays_disarmed_for_a_name_another_pairing_has_and_Deny_pairs_nothing() => HeadlessSession.On(async () =>
    {
        await using var app = await PromptedApp.StartAsync();
        await PairAsync(app, "work laptop");

        await using var link = await AttachAsync(app, BrowserIdentity.FirefoxAddOns);
        var pairing = link.PairAsync(Pair(app), Token).AsTask();
        var window = Assert.IsType<PairingWindow>(await app.PromptAsync(2));

        Assert.Equal("keypaste's extension from Firefox Add-ons (browser@keypaste.com)", Text(window, "IdentityText"));
        window.FindControl<TextBox>("NameBox")!.Text = "work laptop";
        app.Clock.Advance(PromptViewModel.ArmingDelay);
        await PromptedApp.UntilAsync(() => Text(window, "NameProblemText") == "Another pairing has this name.");
        var name = window.FindControl<TextBox>("NameBox")!;
        Assert.Contains(":error", name.Classes);
        Assert.Equal(34, name.Bounds.Height);
        await PromptedApp.UntilAsync(() => IsArmed(window));
        Assert.False(window.FindControl<Button>("Allow")!.IsEffectivelyEnabled);

        Click(window, "Deny");

        Assert.Equal(BrowserOutcome.Refused, (await pairing.WaitAsync(_wait, Token))?.Outcome);
        Assert.Single(new BrowserFillViewModel(app.Authority).Rows);
    });

    [Fact]
    public Task A_Deny_holds_the_next_request_to_pair_back_and_shows_nothing() => HeadlessSession.On(async () =>
    {
        await using var app = await PromptedApp.StartAsync();
        await using var link = await AttachAsync(app, BrowserIdentity.EdgeAddOns);

        var pairing = link.PairAsync(Pair(app), Token).AsTask();
        var window = Assert.IsType<PairingWindow>(await app.PromptAsync());
        Click(window, "Deny");
        Assert.Equal(BrowserOutcome.Refused, (await pairing.WaitAsync(_wait, Token))?.Outcome);
        await PromptedApp.WithdrawnAsync(window);

        var again = await link.PairAsync(Pair(app), Token);

        Assert.Equal(BrowserOutcome.Refused, again?.Outcome);
        Assert.Contains("connect again in", again!.Reason, StringComparison.Ordinal);
        Assert.Single(app.Windows);
        Assert.Empty(new BrowserFillViewModel(app.Authority).Rows);
    });

    [Fact]
    public Task Remove_ends_a_pairing_and_its_next_check_is_refused() => HeadlessSession.On(async () =>
    {
        await using var app = await PromptedApp.StartAsync();
        await PairAsync(app, "work laptop");
        await using var link = await AttachAsync(app, BrowserIdentity.ChromeWebStore);
        Assert.Equal(BrowserOutcome.Done, (await link.CheckAsync(Check(app, "work laptop"), Token))?.Outcome);

        var notices = new SaidNotices();
        using var browserFill = new BrowserFillViewModel(app.Authority) { Toast = notices.Tell };
        var pairing = Assert.Single(browserFill.Rows);
        browserFill.AskRemoveCommand.Press(pairing);
        Assert.True(pairing.IsConfirmingRemove);
        Assert.Single(app.Authority.Pairings());
        browserFill.CancelRemoveCommand.Press(pairing);
        Assert.False(pairing.IsConfirmingRemove);
        browserFill.AskRemoveCommand.Press(pairing);
        browserFill.RemoveCommand.Press(pairing);

        Assert.Empty(browserFill.Rows);
        Assert.StartsWith("Removed the pairing work laptop.", notices.Last, StringComparison.Ordinal);
        Assert.Equal(BrowserOutcome.NotPaired, (await link.CheckAsync(Check(app, "work laptop"), Token))?.Outcome);
    });

    /// <summary>
    /// Settings names each pairing's extension version once it is checked; one older than keypaste expects says so on pointing at
    /// the row and offers Update…, which says how to update it by hand, and one too old to report is named as such.
    /// </summary>
    [Fact]
    public Task Settings_shows_the_extension_s_version_and_Update_says_how_by_hand() => HeadlessSession.On(async () =>
    {
        await using var app = await PromptedApp.StartAsync();
        await PairAsync(app, "work laptop");
        await using var link = await AttachAsync(app, BrowserIdentity.ChromeWebStore);
        using var browserFill = new BrowserFillViewModel(app.Authority);
        var expected = ExtensionVersions.Shown(ExtensionVersions.Expected);
        var first = ExtensionVersions.Shown(ExtensionVersions.FirstReporting);
        var older = new Version(ExtensionVersions.Expected.Major, ExtensionVersions.Expected.Minor, ExtensionVersions.Expected.Build - 1).ToString(3);

        var unseen = Assert.Single(browserFill.Rows);
        await link.CheckAsync(Check(app, "work laptop"), Token);
        var throughOldRelay = Assert.Single(browserFill.Rows);
        await link.CheckAsync(Check(app, "work laptop") with { ExtensionVersion = string.Empty }, Token);
        var tooOld = Assert.Single(browserFill.Rows);
        await link.CheckAsync(Check(app, "work laptop") with { ExtensionVersion = older }, Token);
        var behind = Assert.Single(browserFill.Rows);

        // Offline mode keeps keypaste from asking the extension to reach its browser's store.
        Assert.True((await link.CheckAsync(Check(app, "work laptop") with { ExtensionVersion = older }, Token))?.CheckForUpdate);
        app.Preferences.Update(settings => settings with { OfflineMode = true });
        // What the app runs as decides, not an edit of the file it takes at its next start.
        await File.WriteAllTextAsync(KeypasteHome.SettingsPath(app.Home), "[[internet]]\noffline_mode = 0\n", Token);
        Assert.False((await link.CheckAsync(Check(app, "work laptop") with { ExtensionVersion = older }, Token))?.CheckForUpdate);
        browserFill.UpdateCommand.Press(behind);
        await link.CheckAsync(Check(app, "work laptop") with { ExtensionVersion = expected }, Token);
        var current = Assert.Single(browserFill.Rows);

        Assert.False(unseen.CanUpdate);
        Assert.DoesNotContain("extension", unseen.Summary, StringComparison.Ordinal);
        Assert.DoesNotContain("extension", throughOldRelay.Summary, StringComparison.Ordinal);
        Assert.StartsWith("Chrome · old extension · used ", tooOld.Summary, StringComparison.Ordinal);
        Assert.Contains($"\nIts extension is older than {first}, which first says its version.", tooOld.Tip, StringComparison.Ordinal);
        Assert.Equal(BrowserIdentity.ChromeWebStore.Described, tooOld.Identity);
        Assert.Equal(ExtensionVersions.FirstReporting <= ExtensionVersions.Expected, tooOld.CanUpdate);
        Assert.True(behind.CanUpdate);
        Assert.StartsWith($"Chrome · extension {older} · used ", behind.Summary, StringComparison.Ordinal);
        Assert.EndsWith($"\nkeypaste expects extension {expected} or later.", behind.Tip, StringComparison.Ordinal);
        Assert.Equal(
            "The browser updates the extension from its store within a few hours. To update now, open chrome://extensions (brave://extensions in Brave), turn on Developer mode and press Update.",
            browserFill.Message);
        Assert.False(current.CanUpdate);
        Assert.StartsWith($"Chrome · extension {expected} · used ", current.Summary, StringComparison.Ordinal);
        Assert.Equal(BrowserIdentity.ChromeWebStore.Described, current.Identity);
    });

    /// <summary>A paired browser's row keeps room for the buttons it can show itself, not for another row's, and pointing at it moves nothing.</summary>
    [Fact]
    public Task A_paired_browser_keeps_room_for_its_own_buttons_alone() => HeadlessSession.On(async () =>
    {
        await using var app = await PromptedApp.StartAsync();
        await PairAsync(app, "behind");
        await PairAsync(app, "current");
        await using var link = await AttachAsync(app, BrowserIdentity.ChromeWebStore);
        var older = new Version(ExtensionVersions.Expected.Major, ExtensionVersions.Expected.Minor, ExtensionVersions.Expected.Build - 1).ToString(3);
        await link.CheckAsync(Check(app, "behind") with { ExtensionVersion = older }, Token);
        await link.CheckAsync(Check(app, "current") with { ExtensionVersion = ExtensionVersions.Shown(ExtensionVersions.Expected) }, Token);
        using var browserFill = new BrowserFillViewModel(app.Authority);
        using var settings = new SettingsViewModel(app.Authority.Session, app.Home, new DesktopPreferences(app.Home)) { BrowserFill = browserFill, Section = SettingsSectionChoice.Browser };
        var window = new Window { Width = 720, Height = 700, Content = new SettingsView { DataContext = settings } };
        window.Show();
        WindowInput.Drain();

        try
        {
            FieldRow Row(string name) => window.GetVisualDescendants().OfType<FieldRow>().Single(row => row.DataContext is PairingItem item && item.Name == name);
            double Room(string name) => Assert.IsType<Panel>(Row(name).Content).Bounds.Width;
            var update = Row("behind").GetVisualDescendants().OfType<Button>().Single(button => button.IsVisible && Equals(button.Content, Strings.UpdateEllipsis));
            var atRest = Room("current");

            Assert.True(atRest >= Room("behind") + update.Bounds.Width, $"{atRest} of room beside a row with Update… has {Room("behind")}");

            WindowInput.Hover(window, Row("current"));

            Assert.True(HoverActions.GetActive(Row("current")));
            Assert.Equal(atRest, Room("current"));
        }
        finally
        {
            window.Close();
        }
    });

    /// <summary>
    /// A confirmation on screen when the desktop merges another program's save is withdrawn with what else waited on the person: its
    /// window closes, the browser is refused, and no pairing is saved.
    /// </summary>
    [Fact]
    public Task A_confirmation_waiting_when_another_programs_save_is_merged_is_withdrawn_and_pairs_nothing() => HeadlessSession.On(async () =>
    {
        await using var app = await PromptedApp.StartAsync();
        await using var link = await AttachAsync(app, BrowserIdentity.ChromeWebStore);
        var pairing = link.PairAsync(Pair(app), Token).AsTask();
        var window = Assert.IsType<PairingWindow>(await app.PromptAsync());

        using (var other = ClaimedVault.Open(app.Vault, TempVault.Password))
        {
            other.AddEntry(new VaultEntry { GroupPath = "services", Title = "Fly", Password = "external" });
            other.Save();
        }

        Assert.True((await Task.Run(() => app.Authority.Session.Merge(), Token))?.Merged);
        await PromptedApp.WithdrawnAsync(window);

        var reply = await pairing.WaitAsync(_wait, Token);
        Assert.Equal(BrowserOutcome.Refused, reply?.Outcome);
        Assert.EndsWith("before the pairing was saved", reply!.Reason, StringComparison.Ordinal);
        Assert.Empty(new BrowserFillViewModel(app.Authority).Rows);
    });

    /// <summary>The Browser section says nothing in retired words and names every control by its words.</summary>
    [Fact]
    public Task The_Browser_fill_card_holds_no_retired_word_and_names_its_controls() => HeadlessSession.On(async () =>
    {
        await using var app = await PromptedApp.StartAsync();
        await PairAsync(app, "work laptop");
        using var browserFill = new BrowserFillViewModel(app.Authority);
        using var settings = new SettingsViewModel(app.Authority.Session, app.Home, new DesktopPreferences(app.Home)) { BrowserFill = browserFill, Section = SettingsSectionChoice.Browser };
        var window = new Window { Content = new SettingsView { DataContext = settings } };
        window.Show();
        WindowInput.Drain();

        var card = window.GetVisualDescendants().OfType<StackPanel>().Single(panel => panel.Name == "BrowserFillCard");
        Assert.True(card.IsEffectivelyVisible);

        var said = card.GetVisualDescendants().OfType<TextBlock>().Where(block => block.IsEffectivelyVisible).Select(block => block.Text ?? string.Empty).ToList();
        // A33: each row names its browser; the pairing's own name is in the row's tip and its buttons' names.
        Assert.Contains("Paired browsers", said);
        Assert.Contains("Chrome", said);
        Assert.Contains(card.GetVisualDescendants().OfType<FieldRow>(), row => ToolTip.GetTip(row) is string tip && tip.StartsWith("work laptop", StringComparison.Ordinal));
        Assert.DoesNotContain("Fills without asking", said);
        Assert.DoesNotContain(Keypaste.Desktop.Resources.Strings.PairInTheExtension, said);
        Assert.DoesNotContain(said, text => Retired().IsMatch(text));

        var names = card.GetVisualDescendants().OfType<Button>().Where(button => button.IsEffectivelyVisible)
            .Select(button => ControlAutomationPeer.CreatePeerForElement(button).GetName()).ToList();
        Assert.Equal(["Remove the pairing work laptop"], names);

        window.Close();
    });

    [Fact]
    public Task A_pick_on_the_first_visit_fills_at_once_and_opens_no_window() => HeadlessSession.On(async () =>
    {
        await using var app = await PromptedApp.StartAsync(seed: vault =>
        {
            vault.AddEntry(new VaultEntry { GroupPath = "web", Title = "GitHub", Username = "dana", Password = "fill-s3cret", Url = "https://github.com" });
            vault.AddEntry(new VaultEntry { GroupPath = "web", Title = "GitHub work", Username = "dana-work", Password = "work-s3cret", Url = "https://github.com" });
        });
        await PairAsync(app, "laptop");
        await using var link = await AttachAsync(app, BrowserIdentity.ChromeWebStore);
        Assert.Equal(BrowserOutcome.Done, (await link.CheckAsync(Check(app, "laptop"), Token))?.Outcome);

        var listed = await link.ListAsync(List(app, "https://github.com/login"), Token);
        Assert.Equal(["GitHub", "GitHub work"], listed!.Names.Select(name => name.Title));

        var reply = await link.ReleaseAsync(Release(app, "https://github.com/login", listed.Names[1].Uuid), Token);

        Assert.Equal("work-s3cret", Assert.Single(reply!.Logins).Password);
        Assert.Single(app.Windows);
    });

    [Fact]
    public Task A_sign_in_frame_of_another_site_is_asked_about_in_the_app_and_Settings_lists_it_until_Stop_allowing() => HeadlessSession.On(async () =>
    {
        await using var app = await PromptedApp.StartAsync(seed: vault =>
            vault.AddEntry(new VaultEntry { GroupPath = "web", Title = "Shop sign-in", Username = "dana", Password = "sso-s3cret", Url = "https://login.sso.example" }));
        await PairAsync(app, "laptop");
        await using var link = await AttachAsync(app, BrowserIdentity.ChromeWebStore);
        Assert.Equal(BrowserOutcome.Done, (await link.CheckAsync(Check(app, "laptop"), Token))?.Outcome);
        var notices = new SaidNotices();
        using var browserFill = new BrowserFillViewModel(app.Authority) { Toast = notices.Tell };
        Assert.False(browserFill.HasFrames);

        var listing = link.ListAsync(List(app, "https://login.sso.example/frame") with { TopUrl = "https://www.shop.example/" }, Token).AsTask();
        var window = Assert.IsType<FrameTrustWindow>(await app.PromptAsync(app.Windows.Count + 1));

        Assert.Equal("Allow sign-in from login.sso.example on www.shop.example?", Text(window, "QuestionText"));
        Assert.Equal(("login.sso.example", "www.shop.example", "laptop"), (Text(window, "FrameText"), Text(window, "TopText"), Text(window, "PairingText")));
        Assert.DoesNotMatch(Retired(), Text(window, "ExplanationText")!);
        AssertNothingFocused(window, "the prompt opened with a control focused");
        Assert.DoesNotContain(window.GetVisualDescendants().OfType<Button>(), button => button.IsDefault);

        await app.ArmAsync();
        Click(window, "Allow");

        Assert.Equal(["Shop sign-in"], (await listing.WaitAsync(_wait, Token))!.Names.Select(name => name.Title));
        await PromptedApp.WithdrawnAsync(window);

        var row = Assert.Single(browserFill.Frames);
        Assert.Equal("login.sso.example on www.shop.example", row.Name);
        Assert.StartsWith("laptop · allowed ", row.Summary, StringComparison.Ordinal);

        browserFill.AskRemoveFrameCommand.Press(row);
        Assert.True(row.IsConfirmingRemove);
        browserFill.RemoveFrameCommand.Press(row);

        Assert.Empty(browserFill.Frames);
        Assert.StartsWith("keypaste no longer allows sign-in from login.sso.example on www.shop.example.", notices.Last, StringComparison.Ordinal);
        Assert.Empty(app.Authority.FrameTrusts());
    });

    [Fact]
    public Task Settings_lists_the_sites_never_saved_on_as_browsers_add_them_and_Remove_takes_one_off_by_keyboard() => HeadlessSession.On(async () =>
    {
        await using var app = await PromptedApp.StartAsync();
        await PairAsync(app, "laptop");
        await using var link = await AttachAsync(app, BrowserIdentity.ChromeWebStore);
        Assert.Equal(BrowserOutcome.Done, (await link.CheckAsync(Check(app, "laptop"), Token))?.Outcome);
        var notices = new SaidNotices();
        using var browserFill = new BrowserFillViewModel(app.Authority, clock: app.Clock) { Toast = notices.Tell };
        using var settings = new SettingsViewModel(app.Authority.Session, app.Home, new DesktopPreferences(app.Home)) { BrowserFill = browserFill, Section = SettingsSectionChoice.Browser };
        var window = new Window { Content = new SettingsView { DataContext = settings }, Width = 900, Height = 900 };
        window.Show();
        WindowInput.Drain();
        var section = window.GetVisualDescendants().OfType<StackPanel>().Single(panel => panel.Name == "NeverSaveSites");
        Assert.False(section.IsVisible, "an empty list has a section");

        var now = app.Clock.GetUtcNow();
        await AddNeverAsync(app, link, "https://app.example.com", now.AddYears(-1));
        await AddNeverAsync(app, link, "https://example.org", now);
        WindowInput.Drain();

        Assert.True(section.IsVisible);
        Assert.Equal(["example.org", "example.com"], browserFill.NeverSave!.Select(row => row.Site));
        Assert.Equal(
            ["Added " + PersonTime.DayMonth(now.ToLocalTime().DateTime), "Added " + PersonTime.DayMonthYear(now.AddYears(-1).ToLocalTime())],
            browserFill.NeverSave!.Select(row => row.Added));

        Button[] Removes() => [.. section.GetVisualDescendants().OfType<Button>()];
        Assert.Equal(["Remove example.org", "Remove example.com"], Removes().Select(button => ControlAutomationPeer.CreatePeerForElement(button).GetName()));

        Assert.True(Removes()[0].Focus(NavigationMethod.Tab));
        window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
        window.KeyReleaseQwerty(PhysicalKey.Enter, RawInputModifiers.None);
        WindowInput.Drain();

        Assert.Equal("example.com", Assert.Single(browserFill.NeverSave!).Site);
        Assert.Equal("Removed example.org. keypaste may offer to save logins there again.", notices.Last);
        Assert.True(Assert.Single(Removes()).IsFocused, "the keyboard lost its place in the list");
        window.Close();
    });

    [Fact]
    public Task Settings_says_when_the_sites_never_saved_on_can_not_be_read_and_leaves_the_file() => HeadlessSession.On(async () =>
    {
        await using var app = await PromptedApp.StartAsync();
        var file = NeverSaveSites.In(app.Home).Path;
        await File.WriteAllTextAsync(file, "not a list", Token);
        using var browserFill = new BrowserFillViewModel(app.Authority);

        Assert.True(browserFill.ShowsNeverSave);
        Assert.True(browserFill.IsNeverSaveUnreadable);
        Assert.False(browserFill.HasNeverSave);
        Assert.False(app.Authority.AllowSaving("example.com").Removed);
        Assert.Equal("not a list", await File.ReadAllTextAsync(file, Token));
    });

    private static async Task AddNeverAsync(PromptedApp app, BrowserLink link, string address, DateTimeOffset added)
    {
        var reply = await link.NeverSitesAsync(new BrowserNeverSitesRequest("laptop", _key) { Add = new NeverSiteChoice(address, added), Vault = app.Vault, Session = app.SessionId }, Token);
        Assert.Equal(BrowserOutcome.Done, reply?.Outcome);
    }

    private static BrowserListRequest List(PromptedApp app, string url) =>
        new("laptop", _key, url) { Vault = app.Vault, Session = app.SessionId };

    private static BrowserReleaseRequest Release(PromptedApp app, string url, string item) =>
        new("laptop", _key, url, item) { Vault = app.Vault, Session = app.SessionId };

    private static BrowserPairRequest Pair(PromptedApp app) => new(_key) { Vault = app.Vault, Session = app.SessionId };

    private static BrowserCheckRequest Check(PromptedApp app, string pairing) => new(pairing, _key) { Vault = app.Vault, Session = app.SessionId };

    private static async Task<BrowserLink> AttachAsync(PromptedApp app, BrowserIdentity browser)
    {
        var endpoint = Assert.IsType<AuthorityStatus.Serving>(app.Authority.Status).Endpoint;
        var link = await BrowserLink.TryConnectAsync(endpoint, _wait, Token);
        Assert.NotNull(link);
        var attached = await link.AttachAsync(new AttachRequest(app.Vault) { Browser = browser.Caller }, Token);
        Assert.True(attached?.Attached, attached?.Reason);
        Assert.Matches("^[0-9a-f]{64}$", attached!.DatabaseHash!);
        return link;
    }

    /// <summary>A removal the vault's lock overtook is named to the person, since the pairing still stands.</summary>
    [Fact]
    public Task Removing_a_pairing_the_lock_overtakes_is_named_and_the_pairing_stands() => HeadlessSession.On(async () =>
    {
        await using var app = await PromptedApp.StartAsync();
        await PairAsync(app, "work laptop");
        var session = app.Authority.Session;
        List<DroppedEdit> lost = [];
        session.NotSavedAtLock += (_, edit) => lost.Add(edit);
        using var held = LockDuringASaveTests.Held.At(session.Unlocked!, "writing");
        var removing = Task.Run(() => app.Authority.RemovePairing("work laptop"), Token);
        held.WaitUntilReached();

        var locking = session.LockAsync(VaultLockReason.Manual);
        await Eventually.HoldsAsync(() => !session.IsUnlocked, _wait, "the vault stayed open");
        app.Clock.Advance(TimeSpan.FromSeconds(10));
        await session.KeyDropped.WaitAsync(_wait, Token);
        held.Release();
        await locking.WaitAsync(_wait, Token);

        Assert.False((await removing.WaitAsync(_wait, Token)).Removed);
        Assert.Equal("paired browsers", Assert.Single(lost).Item);
    });

    private static async Task PairAsync(PromptedApp app, string name)
    {
        await using var link = await AttachAsync(app, BrowserIdentity.ChromeWebStore);
        var pairing = link.PairAsync(Pair(app), Token).AsTask();
        var window = await app.PromptAsync(app.Windows.Count + 1);
        window.FindControl<TextBox>("NameBox")!.Text = name;
        await app.ArmAsync();
        Click(window, "Allow");
        Assert.Equal(name, (await pairing.WaitAsync(_wait, Token))?.Pairing);
        await PromptedApp.WithdrawnAsync(window);
    }
}
