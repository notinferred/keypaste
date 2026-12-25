using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Keypaste.Desktop.Controls;
using Keypaste.Desktop.Resources;
using Keypaste.Desktop.Theme.Tokens;
using Keypaste.Desktop.ViewModels.Projects;

namespace Keypaste.Desktop.Views.Projects;

/// <summary>One value of a project's table: what it is, what is particular to it, and what can be done with it under the pointer or the keyboard.</summary>
internal sealed class TableCellView : Border
{
    // With more environments than this a column has no room for the word.
    private const int _mostWithWords = 4;

    private readonly TableGrid _grid;
    private RevealedValue? _hidden;
    private StackPanel? _actions;
    private Button? _more;

    /// <summary>What is open over the cell: its logins or its earlier values.</summary>
    internal Popover? Opened { get; private set; }

    internal ButtonMenu? Menu { get; private set; }

    internal TableCellView(TableGrid grid)
    {
        _grid = grid;
        Classes.Add("table-cell");
        Focusable = true;
        AddHandler(PointerPressedEvent, OnPressed, RoutingStrategies.Bubble);
        AddHandler(ContextRequestedEvent, OnContextRequested, RoutingStrategies.Bubble);
    }

    internal TableCell? Cell { get; private set; }

    internal void Show(TableCell? cell)
    {
        if (ReferenceEquals(Cell, cell))
        {
            MarkSpot();
            return;
        }

        Cell?.Changed -= OnCellChanged;
        Cell = cell;
        DataContext = cell;
        Opened?.Hide();

        if (cell is not null)
        {
            cell.Changed += OnCellChanged;
        }

        Draw();
    }

    private void OnCellChanged(object? sender, EventArgs e) => Draw();

    /// <summary>One cell of the table takes Tab; the arrow keys reach the rest.</summary>
    internal void MarkSpot() => IsTabStop = Cell is { } cell && _grid.Spot == (cell.Row.Name, cell.Environment);

    private void Draw()
    {
        _hidden?.EndReveal();
        _hidden = null;
        _actions = null;
        _more = null;
        Child = null;

        if (Cell is not { } cell)
        {
            return;
        }

        MarkSpot();
        Classes.Set("missing", !cell.HasValue && !cell.Row.IsRemoved);
        Classes.Set("changed", cell.IsChanged);
        Classes.Set("refused", cell.Problem is not null);
        Classes.Set("removed", cell.Row.IsRemoved);
        AutomationProperties.SetName(this, cell.Label);
        ToolTip.SetTip(this, cell.ProblemDetail);

        var line = new DockPanel { Classes = { "table-value" } };

        if (Signs(cell) is { } signs)
        {
            DockPanel.SetDock(signs, Dock.Right);
            line.Children.Add(signs);
        }

        if (cell.HasValue)
        {
            if (!cell.NeedsAChoice)
            {
                line.Children.Add(Value(cell));
            }
        }
        else if (!cell.Row.IsRemoved)
        {
            line.Children.Add(new TextBlock { Classes = { "table-missing" }, Text = Strings.ValueMissing });
            line.Children.Add(new StackPanel
            {
                Classes = { "table-fill" },
                Children = { new KpIcon { Icon = "plus", Classes = { "small" } }, new TextBlock { Text = Strings.AddTheValue } },
            });
        }

        Child = new Border { Classes = { "cell-ground" }, Child = new Panel { Children = { line } } };
        ShowActions();
    }

    private DockPanel Value(TableCell cell)
    {
        // Dots of one line keep the cell's whole width, so showing the value moves nothing beside it.
        var keepsWidth = cell is { IsHidden: true, MoreLines: 0 };
        var value = new DockPanel { Classes = { "table-words" }, HorizontalAlignment = keepsWidth ? HorizontalAlignment.Stretch : HorizontalAlignment.Left };
        value.Classes.Set("one-line", keepsWidth);

        if (cell.MoreLines > 0)
        {
            var chip = Chip(cell.MoreLines, Table?.Shown.Count > _mostWithWords);
            DockPanel.SetDock(chip, Dock.Right);
            value.Children.Add(chip);
        }

        if (cell.IsHidden)
        {
            _hidden = new RevealedValue { Source = cell, MaskedLength = cell.MaskedLength };
            value.Children.Add(_hidden);
        }
        else
        {
            value.Children.Add(new TextBlock { Classes = { "mono" }, Text = cell.Plain ?? string.Empty });
        }

        return value;
    }

    /// <summary>How many lines follow the one that shows.</summary>
    private static Border Chip(int lines, bool isShort)
    {
        var chip = new Border { Classes = { "more-lines" }, Child = new TextBlock { Text = isShort ? UseText.Plus(lines) : UseText.PlusLines(lines) } };
        ToolTip.SetTip(chip, UseText.MoreLines(lines));
        return chip;
    }

    /// <summary>What another copy has for the cell: a button to choose while it waits, then what was chosen, which opens the same.</summary>
    private Button OtherMark(TableCell cell, OtherValueRow other, string said)
    {
        var mark = new Button
        {
            Classes = { "ghost", "other-mark" },
            Command = new RelayCommand(() => ChooseOther(other)),
            Content = new StackPanel { Classes = { "icon-words" }, Children = { new KpIcon { Icon = other.IsOpen ? "alert-triangle" : "check", Classes = { "small" } }, new TextBlock { Text = said } } },
        };
        mark.Classes.Set("open", other.IsOpen);
        AutomationProperties.SetName(mark, UseText.ChooseTheValueOf(UseText.KeyIn(cell.Row.ShownName, cell.ShownEnvironment)));
        return mark;
    }

    private void ChooseOther(OtherValueRow other)
    {
        Open(new OtherValueBox { DataContext = other });
        var opened = Opened!;
        other.Decided += Close;
        opened.Closed += (_, _) =>
        {
            other.Decided -= Close;
            other.Hide();
        };

        void Close(object? sender, EventArgs e) => opened.Hide();
    }

    private StackPanel? Signs(TableCell cell)
    {
        if (!cell.HasValue && cell.OtherSaid is null)
        {
            return null;
        }

        var signs = new StackPanel { Classes = { "table-signs" } };

        if (cell is { Other: { } other, OtherSaid: { } said })
        {
            signs.Children.Add(OtherMark(cell, other, said));
        }
        else if (cell.Problem is { } problem)
        {
            signs.Children.Add(new TextBlock { Classes = { "table-problem" }, Text = problem });
        }
        else if (cell.SameAs is { Count: > 0 } same)
        {
            var words = new TextBlock { Text = UseText.EqualTo(same) };
            ToolTip.SetTip(words, UseText.SameAs(same));
            signs.Children.Add(words);
        }

        if (cell.LoginName is { } login)
        {
            var mark = new KpIcon { Icon = "key", Classes = { "small" } };
            ToolTip.SetTip(mark, UseText.FromLogin(login));
            signs.Children.Add(mark);
        }

        return signs.Children.Count > 0 ? signs : null;
    }

    // Built for the cell in use alone: a screen of cells has hundreds of buttons that nobody presses.
    private void ShowActions()
    {
        if (Cell is not { HasValue: true, Row.IsRemoved: false } cell || Child is not Border { Child: Panel panel })
        {
            return;
        }

        var wanted = IsPointerOver || IsKeyboardFocusWithin || Opened is { IsOpen: true } || Menu is { IsOpen: true };

        if (wanted && _actions is null)
        {
            _actions = new StackPanel { Classes = { "table-actions" } };

            if (cell.Other is { } other)
            {
                var choose = new Button
                {
                    Classes = { "icon", "ghost", "table-action", "other-choose" },
                    Content = new KpIcon { Icon = "alert-triangle", Classes = { "small" } },
                    Command = new RelayCommand(() => ChooseOther(other)),
                };
                ToolTip.SetTip(choose, Strings.OtherValue);
                AutomationProperties.SetName(choose, UseText.ChooseTheValueOf(UseText.KeyIn(cell.Row.ShownName, cell.ShownEnvironment)));
                _actions.Children.Add(choose);
            }

            if (_hidden is { } hidden)
            {
                _actions.Children.Add(new RevealButton { Classes = { "icon", "ghost", "table-action" }, Target = hidden, Subject = $"{cell.Row.ShownName}, {cell.ShownEnvironment}" });
            }

            if (!cell.NeedsAChoice)
            {
                _actions.Children.Add(CopyOf(cell));
            }

            _more = new Button { Classes = { "icon", "ghost", "table-action" }, Content = new KpIcon { Icon = "ellipsis", Classes = { "small" } }, Command = new RelayCommand(OpenMenu) };
            ToolTip.SetTip(_more, Strings.MoreActions);
            AutomationProperties.SetName(_more, UseText.MoreFor(UseText.KeyIn(cell.Row.ShownName, cell.ShownEnvironment)));
            _actions.Children.Add(_more);
            panel.Children.Add(_actions);
        }
        else if (!wanted && _actions is not null)
        {
            panel.Children.Remove(_actions);
            _actions = null;
            _more = null;
        }
    }

    private Button CopyOf(TableCell cell)
    {
        var copy = new Button { Classes = { "icon", "ghost", "table-action" }, Content = new KpIcon { Icon = "copy", Classes = { "small" } }, Command = Table?.CopyCommand, CommandParameter = cell };
        ToolTip.SetTip(copy, Strings.Copy);
        AutomationProperties.SetName(copy, UseText.CopyKeyIn(cell.Row.ShownName, cell.ShownEnvironment));
        return copy;
    }

    private ProjectTableViewModel? Table => _grid.DataContext as ProjectTableViewModel;

    private ButtonMenu MenuFor(TableCell cell)
    {
        var menu = new ButtonMenu { Placement = Classes.Contains("last") ? PlacementMode.BottomEdgeAlignedRight : PlacementMode.BottomEdgeAlignedLeft };
        menu.Opening += (_, _) =>
        {
            Classes.Add("open");
            List<Control> items = [];

            if (Table is not { } table)
            {
                return;
            }

            if (cell.TakesEdits && table.ItemChoices(cell) is { Count: > 0 } held)
            {
                items.Add(Item("CellChoose", Strings.ChooseAValue, "layers", () => ShowValues(Strings.ChooseAValue, cell, held)));
            }

            if (cell is { IsHidden: true, TakesEdits: true })
            {
                items.Add(Item("CellGenerate", Strings.Generate, "wand-2", () => table.Generate(cell)));
            }

            if (cell.TakesEdits)
            {
                items.Add(Item("CellFromLogin", Strings.UseOneFromALogin, "key", () => ChooseLogin(table, cell)));
            }

            if (table.EarlierChoices(cell) is { Count: > 0 } earlier)
            {
                items.Add(Item("CellHistory", Strings.History, "history", () => ShowValues(Strings.EarlierValues, cell, earlier)));
            }

            if (items.Count > 0)
            {
                items.Add(new Separator());
            }

            if (cell.Row.TakesMark)
            {
                items.Add(Item("KeyMarkNotSecret", Strings.MarkAsNotSecret, "eye", () => _ = table.SetNotSecretAsync(cell.Row, true)));
            }

            if (cell.Row.IsNotSecret)
            {
                items.Add(Item("KeyMakeSecret", Strings.MakeSecretAgain, "eye-off", () => _ = table.SetNotSecretAsync(cell.Row, false)));
            }

            if (table.WaitsForAgentsHere(cell.Row))
            {
                items.Add(Item("KeyAgentsHere", Strings.LetAgentsHereGetIt, "shield", () => _ = table.LetAgentsHereAsync(cell.Row)));
            }

            if (cell.Row.TakesMark || cell.Row.IsNotSecret)
            {
                items.Add(new Separator());
            }

            if (cell.TakesEdits)
            {
                items.Add(Item("CellClear", UseText.RemoveFromEnvironment(cell.ShownEnvironment), "minus", () => table.Clear(cell), danger: true));
            }

            items.Add(Item("KeyRemove", Strings.RemoveKey, "trash", () => table.RemoveKey(cell.Row), danger: true));
            menu.ItemsSource = items;
        };
        menu.Closed += (_, _) =>
        {
            Classes.Remove("open");
            ShowActions();
        };
        return menu;
    }

    private static MenuItem Item(string name, string words, string icon, Action run, bool danger = false)
    {
        var item = new MenuItem { Name = name, Header = words, Icon = new KpIcon { Icon = icon }, Command = new RelayCommand(run) };
        item.Classes.Set("danger", danger);
        return item;
    }

    /// <summary>What can be done with the value, under the whole cell, so the menu keeps its place whatever is pressed to open it.</summary>
    internal void OpenMenu()
    {
        if (Cell is { HasValue: true, Row.IsRemoved: false } cell)
        {
            Menu = MenuFor(cell);
            Menu.ShowAt(this);
        }
        else if (Table is { } table && Cell is { TakesEdits: true, Row.IsRemoved: false } missing)
        {
            ChooseLogin(table, missing);
        }
    }

    /// <summary>Opens the logins whose fields can give this cell its value.</summary>
    internal void ChooseLogin(ProjectTableViewModel table, TableCell cell) =>
        Open(new LoginPickerView { DataContext = new LoginPickerViewModel(table, cell, () => Opened?.Hide()) });

    private void ShowValues(string kind, TableCell cell, IReadOnlyList<ValueChoice> values) =>
        Open(new ValueChoicesView { DataContext = new ValueChoicesViewModel(kind, cell, values, () => Opened?.Hide()) });

    private void Open(Control content)
    {
        var popover = new Popover { Content = content, VerticalOffset = Token.Of<double>("KpTablePopoverGap"), Placement = Classes.Contains("last") ? PlacementMode.BottomEdgeAlignedRight : PlacementMode.BottomEdgeAlignedLeft };
        popover.Closed += (_, _) =>
        {
            Classes.Remove("open");
            (content.DataContext as IDisposable)?.Dispose();
            Opened = null;
            ShowActions();

            // It also closes as its rows are built again under it, which can't be laid out until that ends.
            Dispatcher.UIThread.Post(() =>
            {
                if (_grid.IsAttachedToVisualTree() && Table?.Editing is null)
                {
                    _grid.FocusSpot();
                }
            });
        };
        Opened = popover;
        Classes.Add("open");
        popover.ShowAt(this);
    }

    protected override void OnPointerEntered(PointerEventArgs e)
    {
        base.OnPointerEntered(e);
        ShowActions();
    }

    protected override void OnPointerExited(PointerEventArgs e)
    {
        base.OnPointerExited(e);
        ShowActions();
    }

    protected override void OnGotFocus(FocusChangedEventArgs e)
    {
        base.OnGotFocus(e);

        if (Cell is { } cell)
        {
            _grid.Take(cell);
        }

        ShowActions();
    }

    protected override void OnLostFocus(FocusChangedEventArgs e)
    {
        base.OnLostFocus(e);
        ShowActions();
    }

    private void OnContextRequested(object? sender, ContextRequestedEventArgs e)
    {
        if (Cell is { Row.IsRemoved: false })
        {
            Focus(NavigationMethod.Pointer);
            OpenMenu();
            e.Handled = true;
        }
    }

    private void OnPressed(object? sender, PointerPressedEventArgs e)
    {
        if (e.Handled || Cell is not { } cell || !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed || e.KeyModifiers.HasFlag(KeyModifiers.Control)
            || (e.Source as Avalonia.Visual)?.FindAncestorOfType<Button>(includeSelf: true) is not null)
        {
            return;
        }

        e.Handled = true;

        if (cell.TakesEdits)
        {
            Table?.BeginEdit(cell);
        }
        else
        {
            Focus(NavigationMethod.Pointer);
        }
    }

    protected override AutomationPeer OnCreateAutomationPeer() => new TablePartPeer(this, AutomationControlType.DataItem);
}
