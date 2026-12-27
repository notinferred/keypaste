using Avalonia;
using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Keypaste.Desktop.Controls;
using Keypaste.Desktop.Resources;
using Keypaste.Desktop.ViewModels.Projects;

namespace Keypaste.Desktop.Views.Projects;

/// <summary>What each agent can read, a column for each environment, its headings over it.</summary>
internal sealed class AgentsTable : StackPanel
{
    internal static readonly StyledProperty<IReadOnlyList<string>> EnvironmentsProperty =
        AvaloniaProperty.Register<AgentsTable, IReadOnlyList<string>>(nameof(Environments), []);

    internal static readonly StyledProperty<IReadOnlyList<ProjectAgentRow>> RowsProperty =
        AvaloniaProperty.Register<AgentsTable, IReadOnlyList<ProjectAgentRow>>(nameof(Rows), []);

    // How much wider the agents' names are than an environment.
    private const double _names = 1.09;

    public AgentsTable() => AutomationProperties.SetName(this, Strings.Agents);

    internal IReadOnlyList<string> Environments
    {
        get => GetValue(EnvironmentsProperty);
        set => SetValue(EnvironmentsProperty, value);
    }

    internal IReadOnlyList<ProjectAgentRow> Rows
    {
        get => GetValue(RowsProperty);
        set => SetValue(RowsProperty, value);
    }

    protected override AutomationPeer OnCreateAutomationPeer() => new TablePartPeer(this, AutomationControlType.Table);

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);

        if (change.Property != RowsProperty)
        {
            return;
        }

        Children.Clear();
        var agents = new Border();
        AutomationProperties.SetName(agents, Strings.AnAgent);
        AutomationProperties.SetAccessibilityView(agents, AccessibilityView.Content);
        Children.Add(Line([agents, .. Environments.Select(environment => new TextBlock { Classes = { "mono" }, Text = environment })], "agents-head"));

        foreach (var row in Rows)
        {
            Children.Add(Line(
            [
                new StackPanel { Classes = { "agent-answer", "name" }, Children = { new KpIcon { Icon = row.Icon }, new TextBlock { Text = row.Name } } },
                .. row.Columns.Select(Answer),
            ], "agents-line"));
        }
    }

    private static Border Line(IReadOnlyList<Control> cells, string kind)
    {
        var line = new Grid { Classes = { kind } };

        for (var at = 0; at < cells.Count; at++)
        {
            line.ColumnDefinitions.Add(new ColumnDefinition(at == 0 ? _names : 1, GridUnitType.Star));
            var cell = new Border { Classes = { "agents-cell" }, Child = cells[at] };
            Grid.SetColumn(cell, at);
            line.Children.Add(cell);
        }

        return new Border { Classes = { "boxed-row", "flush" }, Child = line };
    }

    private static StackPanel Answer(ProjectAgentColumn column)
    {
        var answer = new StackPanel { Classes = { "agent-answer" }, Children = { new Border(), new TextBlock { Text = column.Words } } };
        answer.Classes.Set("asked", column.IsAsked);
        answer.Classes.Set("blocked", column.IsBlocked);
        answer.Classes.Set("same", column.IsSame);
        AutomationProperties.SetName(answer, column.Label);
        return answer;
    }
}
