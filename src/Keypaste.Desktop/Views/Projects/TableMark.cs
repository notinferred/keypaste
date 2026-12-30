using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Input;
using Keypaste.Desktop.Controls;
using Keypaste.Desktop.Resources;
using Keypaste.Desktop.ViewModels.Projects;

namespace Keypaste.Desktop.Views.Projects;

/// <summary>What one environment has of a key while every one is in view: a tick for a value, or why there is none, never the value. A press opens the key.</summary>
internal sealed class TableMark : Border
{
    private readonly TableGrid _grid;
    private TableCell? _cell;
    private bool _showsSame;

    internal TableMark(TableGrid grid)
    {
        _grid = grid;
        Classes.Add("table-mark");
        AddHandler(PointerPressedEvent, OnPressed);
    }

    /// <summary>Shows what an environment has of a key, and which others have the same secret only while that is looked for.</summary>
    internal void Show(TableCell? cell, bool showsSame = false)
    {
        if (ReferenceEquals(_cell, cell) && _showsSame == showsSame)
        {
            return;
        }

        _cell?.Changed -= OnChanged;
        (_cell, _showsSame) = (cell, showsSame);
        _cell?.Changed += OnChanged;
        Draw();
    }

    private void OnChanged(object? sender, EventArgs e) => Draw();

    private void Draw()
    {
        if (_cell is not { } cell)
        {
            Child = null;
            return;
        }

        var same = _showsSame && cell.HasValue ? cell.SameAs : [];
        Classes.Set("missing", !cell.HasValue && !cell.Row.IsRemoved);
        Classes.Set("fillable", cell.TakesEdits);
        Classes.Set("changed", cell.IsChanged);
        Classes.Set("refused", cell.Problem is not null);
        Classes.Set("removed", cell.Row.IsRemoved);
        AutomationProperties.SetName(this, cell.Label);
        ToolTip.SetTip(this, cell.ProblemDetail ?? (same.Count > 0 ? UseText.SameAs(same) : null));

        var words = new StackPanel { Classes = { "mark-words" } };

        if (!cell.HasValue)
        {
            words.Children.Add(new TextBlock { Classes = { "table-missing" }, Text = Strings.ValueMissing });
            words.Children.Add(new StackPanel { Classes = { "table-fill" }, Children = { new KpIcon { Icon = "plus", Classes = { "small" } }, new TextBlock { Text = Strings.AddTheValue } } });
        }
        else if (cell.Problem is { } problem)
        {
            words.Children.Add(new KpIcon { Icon = "alert-triangle", Classes = { "small" } });
            words.Children.Add(new TextBlock { Text = problem });
        }
        else if (cell.IsEmpty)
        {
            words.Children.Add(new TextBlock { Classes = { "table-empty" }, Text = Strings.ValueEmpty });
        }
        else
        {
            words.Children.Add(new KpIcon { Icon = "check" });

            if (same.Count > 0)
            {
                words.Children.Add(new TextBlock { Text = UseText.EqualTo(same) });
            }
        }

        Child = new Border { Classes = { "cell-ground" }, Child = cell.Row.IsRemoved && !cell.HasValue ? null : words };
    }

    private void OnPressed(object? sender, PointerPressedEventArgs e)
    {
        if (e.Handled || _cell is not { Row.IsRemoved: false } cell || _grid.DataContext is not ProjectTableViewModel table || !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
        {
            return;
        }

        e.Handled = true;

        if (cell is { HasValue: false, TakesEdits: true })
        {
            table.BeginEdit(cell);
        }
        else
        {
            table.ToggleKey(cell.Row);
            _grid.Focus(cell.Row.Name, null, NavigationMethod.Pointer);
        }
    }

    protected override AutomationPeer OnCreateAutomationPeer() => new TablePartPeer(this, AutomationControlType.DataItem);
}
