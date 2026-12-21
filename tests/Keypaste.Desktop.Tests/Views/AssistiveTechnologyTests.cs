using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.VisualTree;
using Keypaste.Core;
using Keypaste.Core.Approval;
using Keypaste.Desktop.Controls;
using Keypaste.Desktop.Navigation;
using Keypaste.Desktop.Presentation;
using Keypaste.Desktop.Resources;
using Keypaste.Desktop.Tests.Controls;
using Keypaste.Desktop.Tests.Rendering;
using Keypaste.Desktop.ViewModels;
using Keypaste.Desktop.ViewModels.Cards;
using Keypaste.Desktop.ViewModels.Items;
using Keypaste.Desktop.ViewModels.Settings;
using Keypaste.Desktop.ViewModels.Shell;
using Keypaste.Desktop.Views.Cards;
using Xunit;

namespace Keypaste.Desktop.Tests.Views;

/// <summary>What a screen reader gets: every field and row named, headings levelled and each message said once.</summary>
[Trait("Level", "UI")]
public sealed class AssistiveTechnologyTests
{
    public static TheoryData<int> Places => new()
    {
        (int)DestinationKind.Entries,
        (int)DestinationKind.EnvSets,
        (int)DestinationKind.AgentActivity,
        (int)DestinationKind.Log,
        (int)DestinationKind.Settings,
        (int)DestinationKind.Trash,
        (int)DestinationKind.Sharing,
    };

    [Theory]
    [MemberData(nameof(Places))]
    public Task Every_field_and_row_in_a_place_is_named_and_holds_no_secret(int place) => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-named-");
        shell.Shell.Current = Destinations.All.Single(destination => destination.Kind == (DestinationKind)place);
        RenderedShell.Drain();

        AssertNamed(shell.Window);

        foreach (var secret in RenderedShell.Secrets)
        {
            AutomationSurface.AssertNothingExposes(shell.Window, secret);
        }
    });

    [Fact]
    public Task The_new_items_fields_are_named() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-form-named-");
        var entries = shell.Show<EntriesViewModel>(DestinationKind.Entries);
        entries.BeginAddCommand.Execute(null);
        RenderedShell.Drain();

        Assert.NotNull(entries.NewItem);
        AssertNamed(shell.Window);
    });

    [Fact]
    public Task An_open_items_pane_and_an_open_project_are_named() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-open-named-");

        shell.OpenPane();
        RenderedShell.Drain();
        AssertNamed(shell.Window);

        shell.OpenProject();
        RenderedShell.Drain();
        AssertNamed(shell.Window);
    });

    [Fact]
    public Task The_unlock_screen_is_named() => HeadlessSession.On(() =>
    {
        using var unlock = new RenderedUnlock();

        AssertNamed(unlock.Window);
    });

    [Fact]
    public Task The_sidebars_places_its_foot_and_the_settings_sections_carry_ids_no_language_changes() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-row-ids-");
        shell.OpenProject();
        RenderedShell.Drain();

        string[] Ids(string list) =>
            [.. shell.Named<ListBox>(list).GetVisualDescendants().OfType<ListBoxItem>().Select(row => ControlAutomationPeer.CreatePeerForElement(row).GetAutomationId() ?? string.Empty)];

        Assert.Equal(["RailRecommendations", "RailAgentActivity", "RailSettings"], Ids("FootNav"));
        Assert.Subset(Ids("Nav").ToHashSet(), new HashSet<string> { "AllFavorites", "PlaceAll", "PlaceEnvironments", "Project:billing", "PlaceTrash" });

        shell.Show<SettingsViewModel>(DestinationKind.Settings);
        RenderedShell.Drain();
        Assert.Equal(SettingsSectionChoice.All.Select(section => section.AutomationId), Ids("PlaceSections"));
    });

    [Fact]
    public Task An_items_row_says_its_columns_and_never_its_notes() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-row-");
        shell.Show<EntriesViewModel>(DestinationKind.Entries);
        var row = shell.Named<ListBox>("Rows").GetVisualDescendants().OfType<ListBoxItem>().Single(item => item.DataContext is EntryRow { Title: "github" });

        var name = ControlAutomationPeer.CreatePeerForElement(row).GetName();

        Assert.StartsWith("github, me, https://github.com/", name);
        Assert.Contains(((EntryRow)row.DataContext!).KindLabel, name);
        Assert.DoesNotContain("API_TOKEN", name);
    });

    [Fact]
    public Task The_vault_heading_says_it_opens_the_vault_menu_and_names_the_vault_in_view() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-sidebar-heading-", secondVault: "acme");
        var heading = shell.Named<Button>("VaultHeading");
        var peer = ControlAutomationPeer.CreatePeerForElement(heading);

        Assert.Equal(Strings.VaultMenu, peer.GetName());
        Assert.Equal(shell.Shell.VaultInView.Title, peer.GetHelpText());
        Assert.Equal([shell.Shell.VaultInView.Title, "acme"], shell.Shell.VaultMenuRows.Select(row => row.Title));
        Assert.All(shell.Shell.VaultMenuRows, row => Assert.EndsWith("· unlocked", row.State, StringComparison.Ordinal));
        return Task.CompletedTask;
    });

    [Fact]
    public Task The_Agents_dot_and_a_tag_say_their_state_in_words() => HeadlessSession.On(() =>
    {
        var agents = new NavItem(Destinations.All.Single(destination => destination.Kind == DestinationKind.AgentActivity)) { HasDot = true };

        Assert.Equal("Not answering agents", agents.DotWords);
        agents.DotLive = true;
        Assert.Equal("Answering agents", agents.DotWords);
        agents.DotDanger = true;
        Assert.Equal("Refusing agents", agents.DotWords);

        Assert.Equal("billing · prod, protected", new EntryTagChip("env:billing:prod", _ => { }).Spoken);
        Assert.EndsWith(", malformed", new EntryTagChip("env:", _ => { }).Spoken);
        return Task.CompletedTask;
    });

    [Fact]
    public Task A_heading_carries_its_level_from_its_type_class() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-heading-");
        shell.Show<SettingsViewModel>(DestinationKind.Settings);

        var heading = shell.Window.GetVisualDescendants().OfType<TextBlock>().First(text => text.Classes.Contains("list-title") && text.Text == "Settings");
        var section = shell.Window.GetVisualDescendants().OfType<TextBlock>().First(text => text.Classes.Contains("place-title") && text.IsEffectivelyVisible);

        Assert.Equal(1, ControlAutomationPeer.CreatePeerForElement(heading).GetHeadingLevel());
        Assert.Equal(2, ControlAutomationPeer.CreatePeerForElement(section).GetHeadingLevel());
    });

    [Fact]
    public Task Each_toast_is_said_once() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-toast-said-");
        var said = Listen(shell.Window);

        shell.Shell.ShowDone("Moved github.");
        RenderedShell.Drain();

        Assert.Equal(["Moved github."], said);

        shell.Shell.ShowDone("Deleted github.");
        RenderedShell.Drain();

        Assert.Equal(["Moved github.", "Deleted github."], said);
    });

    [Fact]
    public Task A_refused_unlock_is_said_and_said_again_on_the_next_refusal() => HeadlessSession.On(async () =>
    {
        using var unlock = new RenderedUnlock();
        var said = Listen(unlock.Window);

        foreach (var attempt in Enumerable.Range(1, 2))
        {
            await Refuse(unlock);
            WindowInput.Drain();
            Assert.Equal(attempt, said.Count);
        }

        Assert.All(said, line => Assert.Equal(unlock.Model.Message, line));
    });

    [Fact]
    public Task A_prompt_says_what_it_asks_and_its_time_limit_once_while_its_countdown_ticks() => HeadlessSession.On(() =>
    {
        var model = new ApprovalViewModel(ApprovalPrompt.For("claude-code", new EntryName("env/ci", "DEPLOY_KEY"), "password", "deploy", "label"));
        model.Tick(TimeSpan.FromMinutes(2));
        var window = new ApprovalWindow(model);
        window.Show();
        var said = Listen(window);
        WindowInput.Drain();

        model.Tick(TimeSpan.FromSeconds(119));
        WindowInput.Drain();

        var line = Assert.Single(said);
        Assert.StartsWith("Give claude-code the password for DEPLOY_KEY? ", line, StringComparison.Ordinal);
        Assert.EndsWith("2 minutes to answer.", line);
        window.Close();
    });

    private static List<string> Listen(Window window)
    {
        var live = window.GetVisualDescendants().OfType<TextBlock>().Single(text => text.Classes.Contains("live"));
        Assert.Equal(AutomationLiveSetting.Polite, AutomationProperties.GetLiveSetting(live));
        var said = new List<string>();
        ControlAutomationPeer.CreatePeerForElement(live).PropertyChanged += (_, change) =>
        {
            if (change.Property == AutomationElementIdentifiers.NameProperty && change.NewValue is string { Length: > 0 } line)
            {
                said.Add(line);
            }
        };

        return said;
    }

    private static void AssertNamed(Window window)
    {
        var unnamed = new List<string>();

        foreach (var control in window.GetVisualDescendants().OfType<Control>())
        {
            var isField = control is TextBox or MaskedInput or ComboBox or ListBox or NumericUpDown or CalendarDatePicker && control.TemplatedParent is null;
            var isRow = control is ListBoxItem;

            if (!isField && !isRow)
            {
                continue;
            }

            var name = ControlAutomationPeer.CreatePeerForElement(control).GetName();

            if (string.IsNullOrWhiteSpace(name) || name.Contains('{', StringComparison.Ordinal) || name.StartsWith("Keypaste.", StringComparison.Ordinal))
            {
                unnamed.Add($"{control.GetType().Name} {control.Name} ({control.DataContext?.GetType().Name}): '{name}'");
            }
        }

        Assert.True(unnamed.Count == 0, string.Join("\n", unnamed));
    }

    private static async Task Refuse(RenderedUnlock unlock)
    {
        unlock.Model.Type('x');
        await unlock.Model.UnlockAsync();
    }
}
