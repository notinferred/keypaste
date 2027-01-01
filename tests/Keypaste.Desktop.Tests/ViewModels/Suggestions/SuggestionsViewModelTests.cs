using Keypaste.Core.Tests;
using Keypaste.Desktop.Navigation;
using Keypaste.Desktop.Platform;
using Keypaste.Desktop.Session;
using Keypaste.Desktop.Tests.Rendering;
using Keypaste.Desktop.Tests.Session;
using Keypaste.Desktop.ViewModels.Agents;
using Keypaste.Desktop.ViewModels.Security;
using Keypaste.Desktop.ViewModels.Settings;
using Keypaste.Desktop.ViewModels.Sheets;
using Keypaste.Desktop.ViewModels.Suggestions;
using Xunit;

namespace Keypaste.Desktop.Tests.ViewModels.Suggestions;

/// <summary>
/// Suggestions lists a line only while its thing isn't set up and can be on this computer, each button does it or opens the
/// place that does, and × hides a line for good, the extension's until keypaste next opens.
/// </summary>
[Trait("Level", "Integration")]
public sealed class SuggestionsViewModelTests
{
    private static readonly SetUpKind[] _all = [SetUpKind.QuickUnlock, SetUpKind.Browser, SetUpKind.AITool, SetUpKind.Import, SetUpKind.NoteKeys];

    [Fact]
    public async Task All_five_are_listed_in_order_first_at_the_foot_with_their_count()
    {
        using var fixture = new SuggestionsFixture();
        Assert.DoesNotContain(fixture.Shell.FootPlaces, place => place.Destination.Kind == DestinationKind.Suggestions);

        await fixture.LookAsync();

        Assert.Equal(_all, fixture.Kinds);
        Assert.Equal(["Suggestions", "Security", "Agents", "Settings"], fixture.Shell.FootPlaces.Select(place => place.Title));
        Assert.Equal("5", fixture.Shell.FootPlaces[0].Count);
        Assert.Equal(
            [
                ("Unlock with Touch ID", "Open this vault with your fingerprint after it locks", "Turn on"),
                ("Fill logins in your browser", "Install or connect the keypaste extension", "Connect"),
                ("Let Claude Code ask for secrets", "It asks you each time, unless you allow more", "Connect"),
                ("Bring in your passwords", "From 1Password, Bitwarden, LastPass or a file", "Import"),
                ("Keys left in 3 notes", "Move them into hidden fields", "Review"),
            ],
            fixture.Shell.Suggestions.Rows.Select(row => (row.Suggestion.Title, row.Suggestion.Detail, row.Suggestion.Verb)));
    }

    [Fact]
    public async Task Finding_the_tools_starts_none_of_them()
    {
        using var fixture = new SuggestionsFixture();

        await fixture.LookAsync();

        Assert.Contains(SetUpKind.AITool, fixture.Kinds);
        Assert.Empty(fixture.Computer.Runner.Calls);
        Assert.Equal(0, fixture.Keys.Asked);
    }

    [Fact]
    public async Task A_tool_that_holds_keypaste_is_not_suggested_while_its_command_is_not_found()
    {
        using var fixture = new SuggestionsFixture();
        fixture.Computer.ClaudeCode(connected: true);
        File.Delete(fixture.Computer.Plant("claude"));

        await fixture.LookAsync();

        Assert.DoesNotContain(SetUpKind.AITool, fixture.Kinds);
        Assert.Empty(fixture.Computer.Runner.Calls);
    }

    [Fact]
    public async Task What_the_computer_cannot_do_is_never_listed()
    {
        using var unsigned = new SuggestionsFixture(keys: new FakeQuickUnlockKeys("Touch ID") { Available = false });
        await unsigned.LookAsync();
        Assert.DoesNotContain(SetUpKind.QuickUnlock, unsigned.Kinds);

        using var noReader = new SuggestionsFixture(keys: new FakeQuickUnlockKeys("Touch ID") { AsksPassword = true });
        await noReader.LookAsync();
        Assert.DoesNotContain(SetUpKind.QuickUnlock, noReader.Kinds);

        using var noBrowser = new SuggestionsFixture(browser: false);
        await noBrowser.LookAsync();
        Assert.Equal(_all.Except([SetUpKind.Browser]), noBrowser.Kinds);
    }

    [Fact]
    public async Task Windows_Hello_is_named_as_itself()
    {
        using var fixture = new SuggestionsFixture(keys: new FakeQuickUnlockKeys());

        await fixture.LookAsync();

        var line = fixture.Row(SetUpKind.QuickUnlock).Suggestion;
        Assert.Equal(("Unlock with Windows Hello", "Open this vault with Windows Hello after it locks"), (line.Title, line.Detail));
    }

    [Fact]
    public async Task Turn_on_keeps_the_vaults_quick_unlock_and_its_line_goes()
    {
        using var fixture = new SuggestionsFixture();
        await fixture.LookAsync();

        await fixture.Row(SetUpKind.QuickUnlock).ActCommand.ExecuteAsync(null);

        Assert.True(fixture.Session.CanResume(fixture.Session.VaultPath));
        Assert.DoesNotContain(SetUpKind.QuickUnlock, fixture.Kinds);
        Assert.Equal("4", fixture.Shell.FootPlaces[0].Count);

        // Off in Settings is the person's choice, which nothing suggests against.
        fixture.Session.StopQuickUnlock();
        Assert.DoesNotContain(SetUpKind.QuickUnlock, fixture.Kinds);
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task A_refused_Turn_on_keeps_its_line_and_says_so_unless_the_person_cancelled(bool cancelled, bool says)
    {
        using var fixture = new SuggestionsFixture(keys: new FakeQuickUnlockKeys("Touch ID") { Response = cancelled ? KeyOutcome.Cancelled : KeyOutcome.Failed });
        await fixture.LookAsync();

        await fixture.Row(SetUpKind.QuickUnlock).ActCommand.ExecuteAsync(null);

        Assert.Contains(SetUpKind.QuickUnlock, fixture.Kinds);
        Assert.Equal(says ? ["Touch ID wasn't turned on"] : [], fixture.Shell.Toasts.Shown.Select(toast => toast.Message));
    }

    [Fact]
    public async Task The_extensions_line_opens_Settings_Browser_and_goes_once_one_is_paired()
    {
        using var fixture = new SuggestionsFixture();
        await fixture.LookAsync();

        await fixture.Row(SetUpKind.Browser).ActCommand.ExecuteAsync(null);

        Assert.Equal(SettingsSectionChoice.Browser, Assert.IsType<SettingsViewModel>(fixture.Shell.Content).Section);

        fixture.Pair();

        Assert.DoesNotContain(SetUpKind.Browser, fixture.Kinds);
    }

    [Fact]
    public Task The_tools_line_opens_that_tools_part_of_Connect_and_goes_once_it_is_connected() => HeadlessSession.On(async () =>
    {
        using var fixture = new SuggestionsFixture(post: UiThread.Post);
        await fixture.LookAsync();

        await fixture.Row(SetUpKind.AITool).ActCommand.ExecuteAsync(null);

        var agents = Assert.IsType<AgentsViewModel>(fixture.Shell.Content);
        await fixture.Shell.LookingForTools;
        WindowInput.Drain();
        Assert.Equal("Connect Claude Code", agents.Connect?.Title);

        fixture.Computer.ClaudeCode(connected: true);
        fixture.Shell.Current = Destinations.Of(DestinationKind.Entries);
        fixture.Shell.Current = Destinations.Of(DestinationKind.AgentActivity);
        await fixture.Shell.LookingForTools;
        WindowInput.Drain();

        Assert.DoesNotContain(SetUpKind.AITool, fixture.Kinds);
    });

    /// <summary>A vault can have a tool connected whose own settings, as this app reads them, don't start keypaste. Agents was never opened here.</summary>
    [Fact]
    public async Task A_tool_the_vault_has_connected_is_not_suggested_whatever_its_settings_say()
    {
        using var fixture = new SuggestionsFixture();
        fixture.ConnectInVault("claude-code");

        await fixture.LookAsync();

        Assert.Equal(_all.Except([SetUpKind.AITool]), fixture.Kinds);
    }

    [Fact]
    public async Task The_tools_line_goes_as_the_vault_gets_the_tool_and_returns_after_Disconnect()
    {
        using var fixture = new SuggestionsFixture();
        await fixture.LookAsync();
        fixture.Shell.Current = Destinations.Of(DestinationKind.Suggestions);
        await fixture.Shell.LookingForSuggestions;
        Assert.Contains(SetUpKind.AITool, fixture.Kinds);

        fixture.ConnectInVault("claude-code");
        Assert.DoesNotContain(SetUpKind.AITool, fixture.Kinds);

        fixture.ConnectInVault("claude-code", connected: false);
        Assert.Equal("Let Claude Code ask for secrets", fixture.Row(SetUpKind.AITool).Suggestion.Title);
    }

    [Fact]
    public async Task The_next_tool_that_is_connected_nowhere_is_suggested()
    {
        using var fixture = new SuggestionsFixture();
        fixture.Computer.Cursor(connected: false);
        fixture.ConnectInVault("claude-code");

        await fixture.LookAsync();

        Assert.Equal("Let Cursor ask for secrets", fixture.Row(SetUpKind.AITool).Suggestion.Title);
    }

    /// <summary>Each vault has its own agents, so the line is for the one in view.</summary>
    [Fact]
    public async Task The_tools_line_follows_the_vault_in_view()
    {
        using var fixture = new SuggestionsFixture();
        using var another = new TempVault();
        using var vaults = new OpenVaults(fixture.Session, () => new AppVaultSession(CheapKeyDerivation.Policy, new ManualClock(AppClock.Start), home: fixture.Home), (_, session) => ReferenceEquals(session, fixture.Session) ? fixture.Authority : new AppAuthority(session, null, () => new NobodyToAsk()));
        var second = vaults.Add();
        using var master = TempVault.Secret(TempVault.Password);
        Assert.Equal(UnlockOutcome.Opened, second.Session.TryUnlock(another.Path_, master.Value));
        fixture.Compose(vaults: vaults);
        fixture.ConnectInVault("claude-code");
        await fixture.LookAsync();
        Assert.DoesNotContain(SetUpKind.AITool, fixture.Kinds);

        fixture.Shell.ShowVaultOf(second.Session);
        Assert.Contains(SetUpKind.AITool, fixture.Kinds);

        Assert.True(second.Authority.ChangeRules("claude-code", rules => rules.Connecting("claude-code")).Changed);
        Assert.DoesNotContain(SetUpKind.AITool, fixture.Kinds);
    }

    /// <summary>The line is about the vault the sidebar names, so while that one is locked none is given for another.</summary>
    [Fact]
    public async Task The_tools_line_waits_while_the_vault_in_view_is_locked()
    {
        using var fixture = new SuggestionsFixture();
        using var another = new TempVault();
        using var vaults = new OpenVaults(fixture.Session, () => new AppVaultSession(CheapKeyDerivation.Policy, new ManualClock(AppClock.Start), home: fixture.Home), (_, session) => ReferenceEquals(session, fixture.Session) ? fixture.Authority : new AppAuthority(session, null, () => new NobodyToAsk()));
        var second = vaults.Add();
        using var master = TempVault.Secret(TempVault.Password);
        Assert.Equal(UnlockOutcome.Opened, second.Session.TryUnlock(another.Path_, master.Value));
        fixture.Compose(vaults: vaults);
        await fixture.LookAsync();
        fixture.Shell.ShowVaultOf(second.Session);
        Assert.Contains(SetUpKind.AITool, fixture.Kinds);

        vaults.LockAlone(second);
        Assert.True(fixture.Session.IsUnlocked);
        fixture.Shell.CountWhenAVaultChanged();
        Assert.DoesNotContain(SetUpKind.AITool, fixture.Kinds);

        fixture.Shell.ShowVaultOf(fixture.Session);
        Assert.Contains(SetUpKind.AITool, fixture.Kinds);
    }

    /// <summary>A lock can come before the list is made again, and a line shown until then is still about its own vault.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task The_tools_line_of_a_vault_that_locked_opens_no_other_vaults_agents(bool onTheWay)
    {
        using var fixture = new SuggestionsFixture();
        using var another = new TempVault();
        using var vaults = new OpenVaults(fixture.Session, () => new AppVaultSession(CheapKeyDerivation.Policy, new ManualClock(AppClock.Start), home: fixture.Home), (_, session) => ReferenceEquals(session, fixture.Session) ? fixture.Authority : new AppAuthority(session, null, () => new NobodyToAsk()));
        var second = vaults.Add();
        using var master = TempVault.Secret(TempVault.Password);
        Assert.Equal(UnlockOutcome.Opened, second.Session.TryUnlock(another.Path_, master.Value));
        fixture.Compose(vaults: vaults);
        await fixture.LookAsync();
        fixture.Shell.ShowVaultOf(second.Session);
        var line = fixture.Row(SetUpKind.AITool);

        if (onTheWay)
        {
            fixture.Shell.PropertyChanged += (_, change) =>
            {
                if (change.PropertyName == nameof(fixture.Shell.Current) && second.Session.IsUnlocked)
                {
                    second.Session.Lock(VaultLockReason.Manual);
                }
            };
        }
        else
        {
            vaults.LockAlone(second);
        }

        await line.ActCommand.ExecuteAsync(null);

        Assert.False(second.Session.IsUnlocked);
        Assert.IsNotType<AgentsViewModel>(fixture.Shell.Content);
        fixture.Shell.CountWhenAVaultChanged();
        Assert.DoesNotContain(SetUpKind.AITool, fixture.Kinds);
    }

    /// <summary>Agents opened after a look began reads the tools later than it, though that look may be told last.</summary>
    [Fact]
    public Task What_Agents_found_is_not_undone_by_a_look_that_began_before_it() => HeadlessSession.On(async () =>
    {
        List<Action> posted = [];
        var holds = false;
        using var fixture = new SuggestionsFixture(post: run =>
        {
            if (holds)
            {
                posted.Add(run);
            }
            else
            {
                UiThread.Post(run);
            }
        });
        await fixture.Shell.Recommendations.Checking;

        // The shell reads the log by itself as it opens, and what that posts is none of the look's.
        await PromptedApp.UntilAsync(() => fixture.Shell.EntryActivity!.Current is not null);
        fixture.Shell.LookForSuggestions();
        await fixture.Shell.LookingForSuggestions;
        WindowInput.Drain();
        Assert.Contains(SetUpKind.AITool, fixture.Kinds);

        holds = true;
        fixture.Shell.LookForSuggestions();
        await fixture.Shell.LookingForSuggestions;
        var earlier = Assert.Single(posted);
        posted.Clear();
        fixture.Computer.ClaudeCode(connected: true);
        holds = false;
        fixture.Shell.Current = Destinations.Of(DestinationKind.AgentActivity);
        await fixture.Shell.LookingForTools;
        WindowInput.Drain();
        Assert.DoesNotContain(SetUpKind.AITool, fixture.Kinds);

        earlier();

        Assert.DoesNotContain(SetUpKind.AITool, fixture.Kinds);
    });

    [Fact]
    public async Task Import_opens_its_sheet_and_is_offered_only_to_a_vault_of_a_few_items()
    {
        using var few = new SuggestionsFixture(notes: 0, others: 3);
        await few.LookAsync();
        await few.Row(SetUpKind.Import).ActCommand.ExecuteAsync(null);
        Assert.Equal(ImportKind.Export, few.Shell.ImportSheet?.Kind);

        using var more = new SuggestionsFixture(notes: 0, others: 4);
        await more.LookAsync();
        Assert.DoesNotContain(SetUpKind.Import, more.Kinds);
    }

    [Fact]
    public async Task Review_opens_Security_on_a_note_and_the_count_follows_its_dismissals()
    {
        using var fixture = new SuggestionsFixture(notes: 2);
        await fixture.LookAsync();

        await fixture.Row(SetUpKind.NoteKeys).ActCommand.ExecuteAsync(null);

        var security = Assert.IsType<RecommendationsViewModel>(fixture.Shell.Content);
        Assert.IsType<RecommendationRow>(security.Chosen?.Page);

        await security.Rows[0].DismissCommand.ExecuteAsync(null);
        Assert.Equal("Keys left in 1 note", fixture.Row(SetUpKind.NoteKeys).Suggestion.Title);
    }

    [Fact]
    public async Task Hiding_is_kept_in_the_apps_settings_and_the_extensions_is_back_when_keypaste_next_opens()
    {
        using var fixture = new SuggestionsFixture();
        await fixture.LookAsync();
        var saved = File.ReadAllBytes(fixture.Session.VaultPath!);
        var needsReview = fixture.Shell.Recommendations.NeedsReview;

        foreach (var kind in _all)
        {
            fixture.Row(kind).HideCommand.Execute(null);
        }

        Assert.Empty(fixture.Kinds);
        Assert.Equal(["ai-tool", "import", "note-keys", "quick-unlock"], fixture.Hidden.Order(StringComparer.Ordinal));
        Assert.Equal(needsReview, fixture.Shell.Recommendations.NeedsReview);
        Assert.Equal(3, fixture.Shell.Recommendations.Rows.Count(row => !row.IsDismissed));
        Assert.Equal(saved, File.ReadAllBytes(fixture.Session.VaultPath!));

        fixture.Compose(fixture.Shell.HiddenSuggestions);
        await fixture.LookAsync();
        Assert.Empty(fixture.Kinds);

        fixture.Compose();
        await fixture.LookAsync();
        Assert.Equal([SetUpKind.Browser], fixture.Kinds);
    }

    [Fact]
    public async Task A_kind_this_version_does_not_know_stays_in_the_settings_and_hides_nothing()
    {
        using var fixture = new SuggestionsFixture();
        File.AppendAllText(fixture.Settings, "\n[[hidden_suggestion]]\nkind = \"from-a-later-version\"\n");
        fixture.Compose();
        await fixture.LookAsync();
        Assert.Equal(_all, fixture.Kinds);

        fixture.Row(SetUpKind.Import).HideCommand.Execute(null);

        Assert.Equal(["import", "from-a-later-version"], fixture.Hidden.Order(StringComparer.Ordinal).Reverse());
    }

    [Fact]
    public async Task The_last_line_gone_takes_the_person_to_All_items_and_drops_the_place()
    {
        using var fixture = new SuggestionsFixture(notes: 0);
        await fixture.LookAsync();
        fixture.Shell.Current = Destinations.Of(DestinationKind.Suggestions);
        await fixture.Shell.LookingForSuggestions;
        Assert.Same(fixture.Shell.FootPlaces[0], fixture.Shell.SelectedFootPlace);

        foreach (var kind in fixture.Kinds)
        {
            Assert.Equal(DestinationKind.Suggestions, fixture.Shell.Current.Kind);
            fixture.Row(kind).HideCommand.Execute(null);
        }

        Assert.Equal(DestinationKind.Entries, fixture.Shell.Current.Kind);
        Assert.Equal(["Security", "Agents", "Settings"], fixture.Shell.FootPlaces.Select(place => place.Title));
        Assert.Null(fixture.Shell.SelectedFootPlace);
    }

    [Fact]
    public async Task A_line_that_empties_the_list_elsewhere_moves_nobody()
    {
        using var fixture = new SuggestionsFixture(notes: 0, others: 4, keys: new FakeQuickUnlockKeys("Touch ID") { Available = false });
        fixture.Computer.ClaudeCode(connected: true);
        await fixture.LookAsync();
        Assert.Equal([SetUpKind.Browser], fixture.Kinds);
        fixture.Shell.OpenSettings(SettingsSectionChoice.Browser);

        fixture.Pair();

        Assert.Equal(DestinationKind.Settings, fixture.Shell.Current.Kind);
        Assert.Same(fixture.Shell.FootPlaces.Single(place => place.Destination.Kind == DestinationKind.Settings), fixture.Shell.SelectedFootPlace);
        Assert.Equal(3, fixture.Shell.FootPlaces.Count);
    }

    [Fact]
    public async Task No_line_names_an_item_or_shows_a_key()
    {
        using var fixture = new SuggestionsFixture();

        await fixture.LookAsync();

        var said = string.Join('\n', fixture.Shell.Suggestions.Rows.SelectMany(row => new[] { row.Suggestion.Title, row.Suggestion.Detail, row.VerbName, row.HideName }));
        Assert.DoesNotContain("noted", said, StringComparison.Ordinal);
        Assert.DoesNotContain(SuggestionsFixture.Key, said, StringComparison.Ordinal);
    }
}
