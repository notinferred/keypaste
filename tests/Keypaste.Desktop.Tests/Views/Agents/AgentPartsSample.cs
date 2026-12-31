using System.Collections.ObjectModel;
using Avalonia.Controls;
using Avalonia.VisualTree;
using CommunityToolkit.Mvvm.Input;
using Keypaste.Core.Agents;
using Keypaste.Desktop.Navigation;
using Keypaste.Desktop.Tests.Rendering;
using Keypaste.Desktop.ViewModels.Agents;
using Keypaste.Desktop.Views.Agents;

namespace Keypaste.Desktop.Tests.Views.Agents;

/// <summary>The parts of an agent's two pages with invented rows, standing in its page in the app's own window, so they get its width, zoom and scrolling.</summary>
internal sealed class AgentPartsSample : IDisposable
{
    internal const string LongProject = "customer-notifications-gateway-integration-europe-west";
    internal const string LongName = "Quarterly partner reconciliation service for the northern warehouses";

    private readonly AgentsSample _agents = new AgentsSample().WithClaude();
    private readonly RelayCommand _nothing = new(() => { });
    private readonly StackPanel _page;

    internal AgentPartsSample(double width = 1280, double height = 800)
    {
        App = new RenderedShell();
        App.Window.Width = width;
        App.Window.Height = height;
        App.Shell.AgentsOf = _ => (_agents, _agents);
        App.Show<AgentsViewModel>(DestinationKind.AgentActivity).ShowsDetail = true;
        RenderedShell.Drain();
        _page = App.Window.GetVisualDescendants().OfType<StackPanel>().Single(panel => panel.Classes.Contains("sections") && panel.FindAncestorOfType<AgentPageView>() is not null);
    }

    internal RenderedShell App { get; }

    internal AgentTabsViewModel Tabs { get; } = new();

    /// <summary>The answers of the projects and kinds, as the page would hold them.</summary>
    internal ObservableCollection<AgentSettingRow> Rows { get; } = [];

    /// <summary>What is open, by its key.</summary>
    internal HashSet<string> Open { get; } = [];

    /// <summary>The projects, each with its environments.</summary>
    internal IReadOnlyList<string> Projects { get; set; } = ["keypaste-services", "shopfront", "mobile-api"];

    /// <summary>The items of the folder Host.</summary>
    internal IReadOnlyList<string> Items { get; set; } = ["northwind.dev"];

    internal T View<T>(object rowOrRows) where T : Control =>
        App.Window.GetVisualDescendants().OfType<T>().Single(view => view.DataContext == rowOrRows);

    internal AgentSettingRow Row(string key) => Rows.Single(row => row.Words.Key == key);

    internal IReadOnlyList<Button> ButtonsOf(string key) => [.. View<SettingRowView>(Row(key)).GetVisualDescendants().OfType<Button>().Where(button => button.IsEffectivelyVisible)];

    internal void Draw(params Control[] parts)
    {
        _page.Children.Clear();
        _page.Children.AddRange(parts);
        RenderedShell.Drain();
    }

    internal void DrawScope(IEnumerable<ScopeRow> rows, params ScopeRow[] picked) => Draw(
        new AgentTabsView { DataContext = Tabs },
        Section("What it can see. Names, never values", new ScopeRowsView { DataContext = new[] { Switch("layers", "Everything", "All 341 items, and what you add later", null) } }),
        Section(string.Empty, new ScopeRowsView { DataContext = rows.ToList() }),
        Section("Single folders and items", new ScopeRowsView { DataContext = picked }));

    internal void DrawAccess()
    {
        Tabs.Chosen = AgentTab.Access;
        Refresh();
        Draw(
            new AgentTabsView { DataContext = Tabs },
            Section("What happens when it uses something", new SettingRowsView { DataContext = new[] { Everything() } }),
            Section(string.Empty, new SettingRowsView { DataContext = Rows }));
    }

    internal AgentSettingRow Everything(IReadOnlyList<Word>? covers = null, string strong = "prod included", int asking = 1) => new(new AgentSettingWords("everything", [new Word("Everything")], "Some ask")
    {
        Icon = "layers",
        Signs = AnswerSigns.Of([AccessRule.Allow, AccessRule.Ask]),
        Choices = Menu(
            covers ?? [new Word("Everything Claude Code can see, prod included, and what you add later")],
            strong,
            asking == 0 ? [] : AgentSettingChoice.StillAsks([.. Enumerable.Range(0, asking).Select(at => (IReadOnlyList<Word>)[new Word(at == 0 ? "keypaste-services" : $"project-{at}", IsName: true), new Word(" prod")])], _nothing)),
    });

    internal static ScopeRow Switch(string icon, string name, string about, bool? isOn) => new(icon, name) { About = about, IsOn = isOn, Turn = () => { } };

    internal static ScopeRow Picked(string icon, string name, string about) => new(icon, name) { About = about, Remove = () => { } };

    internal static ScopeRow ProjectSwitch(int count = 3, string? name = null)
    {
        ScopeRow row = new("box", "Projects")
        {
            About = "2 projects’ names, environments and keys",
            Count = $"2 of {count}",
            IsOn = true,
            Turn = () => { },
            List =
            [
                new SeenRow("All projects", () => { }) { Icon = "box", Count = "New ones included" },
                .. Enumerable.Range(1, count).Select(at => new SeenRow(name ?? $"project-{at}", () => { }) { Icon = "box", IsName = true, IsInside = true, IsOn = at <= 2 }),
            ],
        };
        return row;
    }

    internal void Refresh() => AgentSettingRow.Show(Rows,
    [
        new AgentSettingWords("projects", [new Word("All projects")], "Some ask") { Icon = "box", Signs = AnswerSigns.Of([AccessRule.Allow, AccessRule.Ask]), Choices = Short() },
        new AgentSettingWords("production", [new Word("Production, in every project")], "Asks") { Level = 1, Signs = AnswerSigns.Of([AccessRule.Ask]), Choices = Short() },
        .. Projects.SelectMany(project => Holds(project, [new Word(project, IsName: true)], "box", 0, "Some ask", AccessRule.Ask,
        [
            Answered(project + "/dev", [new Word("dev", IsName: true)], 2, AccessRule.Allow, [new Word(project)]),
            Answered(project + "/prod", [new Word("prod", IsName: true)], 2, AccessRule.Ask, [new Word(project)]),
        ])),
        .. Holds("logins", [new Word("Logins")], "globe", 0, "Some never", AccessRule.Block,
        [
            Answered("cv", [new Word("CV")], 1, AccessRule.Ask, [new Word("Logins")]) with { Icon = "folder", Turn = () => { }, ShowsParts = false },
            .. Holds("host", [new Word("Host")], "folder", 1, "Some never", AccessRule.Block, Items.Select(item => Answered("item " + item, [new Word(item)], 3, AccessRule.Allow, [new Word("Host")]) with { Icon = "globe" })),
        ]),
    ]);

    private IEnumerable<AgentSettingWords> Holds(string key, IReadOnlyList<Word> name, string icon, int level, string value, AccessRule other, IEnumerable<AgentSettingWords> inside) =>
    [
        new AgentSettingWords(key, name, value)
        {
            Icon = icon,
            Level = level,
            Signs = AnswerSigns.Of([AccessRule.Allow, other]),
            Choices = Short(),
            ShowsParts = Open.Contains(key),
            Turn = () =>
            {
                if (!Open.Remove(key))
                {
                    Open.Add(key);
                }

                Refresh();
            },
        },
        .. Open.Contains(key) ? inside : [],
    ];

    private AgentSettingWords Answered(string key, IReadOnlyList<Word> name, int level, AccessRule answer, IReadOnlyList<Word> inside) => new(key, name, answer == AccessRule.Allow ? "Without asking" : "Asks")
    {
        Level = level,
        Inside = inside,
        Signs = AnswerSigns.Of([answer]),
        Until = answer == AccessRule.Allow ? "until keypaste locks" : string.Empty,
        Choices = Short(),
    };

    private IReadOnlyList<AgentSettingChoice> Short() => Menu([new Word("keypaste-services", IsName: true), new Word(" dev in commands, and keys you add to it later")], string.Empty, []);

    private IReadOnlyList<AgentSettingChoice> Menu(IReadOnlyList<Word> covers, string strong, IReadOnlyList<AgentSettingChoice> end) =>
    [
        AgentSettingChoice.Says(covers, strong),
        new("Asks", false, _nothing) { Signs = AnswerSigns.Of([AccessRule.Ask]) },
        new("Without asking", true, _nothing) { Signs = AnswerSigns.Of([AccessRule.Allow]), Under = "Until you change it", Help = end.Count > 1 ? end[1].Label : null },
        new("Never", false, _nothing) { Signs = AnswerSigns.Of([AccessRule.Block]) },
        .. end,
    ];

    internal static StackPanel Section(string heading, Control table)
    {
        StackPanel section = new() { Classes = { "section" } };

        if (heading.Length > 0)
        {
            section.Children.Add(new TextBlock { Classes = { "section-heading" }, Text = heading });
        }

        section.Children.Add(table);
        return section;
    }

    public void Dispose()
    {
        App.Dispose();
        _agents.Dispose();
    }
}
