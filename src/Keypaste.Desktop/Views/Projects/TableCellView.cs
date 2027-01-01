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
using Keypaste.Desktop.Session;
using Keypaste.Desktop.Theme.Tokens;
using Keypaste.Desktop.ViewModels.Projects;

namespace Keypaste.Desktop.Views.Projects;

/// <summary>One value of a project's table: what it is, what is particular to it, and what can be done with it under the pointer or the keyboard.</summary>
internal sealed class TableCellView : Border
{
    private readonly TableGrid _grid;

    // Whether it is an open key's line, which has room to say in words what is particular to it.
    private readonly bool _isLine;
    private RevealedValue? _hidden;
    private StackPanel? _actions;
    private Button? _more;

    // Whether the keyboard's ring showed as the menu opened, so it goes on to what the menu opens.
    private bool _openedByKeyboard;

    /// <summary>What is open over the cell: its logins or its earlier values.</summary>
    internal Popover? Opened { get; private set; }

    internal ButtonMenu? Menu { get; private set; }

    internal TableCellView(TableGrid grid, bool isLine)
    {
        _grid = grid;
        _isLine = isLine;
        Classes.Add("table-cell");
        Classes.Set("line", isLine);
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
        Classes.Set("fillable", cell.TakesEdits);
        Classes.Set("changed", cell.IsChanged);
        Classes.Set("refused", cell.Problem is not null);
        Classes.Set("removed", cell.Row.IsRemoved);
        AutomationProperties.SetName(this, cell.Label);
        ToolTip.SetTip(this, cell.ProblemDetail);

        var line = new DockPanel { Classes = { "table-value" } };

        if (cell.HasValue)
        {
            if ((_isLine ? Said(cell) : Signs(cell)) is { } signs)
            {
                DockPanel.SetDock(signs, Dock.Right);
                line.Children.Add(signs);
            }

            if (cell.IsEmpty)
            {
                line.Children.Add(new TextBlock { Classes = { "table-empty" }, Text = Strings.ValueEmpty });
            }
            else if (!cell.NeedsAChoice)
            {
                line.Children.Add(Value(cell));
            }
        }
        else if (!cell.Row.IsRemoved)
        {
            if (_isLine && cell.TakesEdits)
            {
                _actions = new StackPanel { Classes = { "line-actions" }, Children = { Act("AddLineValue", Strings.AddTheValue, "plus", UseText.AddKeyIn(cell.Row.ShownName, cell.ShownEnvironment), () => Table?.BeginEdit(cell)) } };

                if (ProjectTableViewModel.SourcesOf(cell).Count > 0)
                {
                    _actions.Children.Add(Act("CopyLineValue", Strings.CopyFromLabel, "copy", UseText.CopyKeyFrom(cell.Row.ShownName, cell.ShownEnvironment), OpenSources));
                }

                DockPanel.SetDock(_actions, Dock.Right);
                line.Children.Add(_actions);
            }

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
            var chip = Chip(cell.MoreLines);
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
    private static Border Chip(int lines)
    {
        var chip = new Border { Classes = { "more-lines" }, Child = new TextBlock { Text = UseText.PlusLines(lines) } };
        ToolTip.SetTip(chip, UseText.MoreLines(lines));
        return chip;
    }

    private static StackPanel? Signs(TableCell cell)
    {
        var signs = new StackPanel { Classes = { "table-signs" } };

        if (cell.Problem is { } problem)
        {
            signs.Children.Add(new TextBlock { Classes = { "table-problem" }, Text = problem });
        }

        if (cell.LoginName is { } login)
        {
            var mark = new KpIcon { Icon = "key", Classes = { "small" } };
            ToolTip.SetTip(mark, UseText.FromLogin(login));
            signs.Children.Add(mark);
        }

        return signs.Children.Count > 0 ? signs : null;
    }

    /// <summary>On an open key's line, what is particular to the value by name: who has the same one, what stops it and the login it comes from.</summary>
    private static StackPanel? Said(TableCell cell)
    {
        var said = new StackPanel { Classes = { "table-signs" } };

        if (cell.SameAs is { Count: > 0 } same)
        {
            said.Children.Add(new TextBlock { Text = UseText.SameAsShort(same) });
        }

        if (cell.Problem is { } problem)
        {
            said.Children.Add(new TextBlock { Classes = { "table-problem" }, Text = problem });
        }

        if (cell.LoginName is { } login)
        {
            said.Children.Add(new StackPanel { Classes = { "table-signs" }, Children = { new KpIcon { Icon = "key", Classes = { "small" } }, new TextBlock { Text = login } } });
        }

        return said.Children.Count > 0 ? said : null;
    }

    private static Button Act(string name, string words, string icon, string label, Action run)
    {
        var act = new Button
        {
            Name = name,
            Classes = { "sm" },
            Content = new StackPanel { Classes = { "icon-words" }, Children = { new KpIcon { Icon = icon, Classes = { "small" } }, new TextBlock { Text = words } } },
            Command = new RelayCommand(run),
        };
        AutomationProperties.SetName(act, label);
        return act;
    }

    /// <summary>Walks the buttons at the value's end with the arrow keys, from the value itself with <paramref name="from"/> null; Escape goes back to it.</summary>
    /// <returns>Whether the key was for that.</returns>
    internal bool StepAction(Button? from, Key key)
    {
        if (key is not (Key.Left or Key.Right or Key.Escape))
        {
            return false;
        }

        ShowActions();
        List<Button> actions = [.. _actions?.Children.OfType<Button>() ?? []];
        var at = from is null ? 0 : actions.IndexOf(from) + (key == Key.Left ? -1 : 1);

        if (key == Key.Escape || at < 0)
        {
            Focus(NavigationMethod.Directional);
        }
        else if (at < actions.Count)
        {
            actions[at].Focus(NavigationMethod.Directional);
        }

        return true;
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

            if (_hidden is { } hidden && cell.Gives)
            {
                _actions.Children.Add(new RevealButton { Classes = { "icon", "ghost", "table-action" }, Target = hidden, Subject = $"{cell.Row.ShownName}, {cell.ShownEnvironment}" });
            }

            if (cell is { NeedsAChoice: false, Gives: true })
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

            var changes = table.VaultChanges;

            if (cell.TakesValues && table.ItemChoices(cell) is { Count: > 0 } held)
            {
                items.Add(Item("CellChoose", Strings.ChooseAValue, "layers", () => ShowValues(table, Strings.ChooseAValue, cell, held)));
            }

            if (cell.TakesGenerated)
            {
                items.Add(Item("CellGenerate", Strings.Generate, "dice", () => Generate(table, cell, _openedByKeyboard), changes));
            }

            if (cell.TakesValues)
            {
                items.Add(Item("CellFromLogin", Strings.UseOneFromALogin, "key", () => ChooseLogin(table, cell), changes));
            }

            if (table.EarlierChoices(cell) is { Count: > 0 } earlier)
            {
                items.Add(Item("CellHistory", Strings.History, "history", () => ShowValues(table, Strings.EarlierValues, cell, earlier)));
            }

            if (items.Count > 0)
            {
                items.Add(new Separator());
            }

            if (cell.Row.TakesMark)
            {
                items.Add(Item("KeyMarkNotSecret", Strings.MarkAsNotSecret, "eye", () => _ = table.SetNotSecretAsync(cell.Row, true), changes));
            }

            if (cell.Row.IsNotSecret)
            {
                items.Add(Item("KeyMakeSecret", Strings.MakeSecretAgain, "eye-off", () => _ = table.SetNotSecretAsync(cell.Row, false), changes));
            }

            if (table.WaitsForAgentsHere(cell.Row))
            {
                items.Add(Item("KeyAgentsHere", Strings.LetAgentsHereGetIt, "shield", () => _ = table.LetAgentsHereAsync(cell.Row)));
            }

            if (cell.Row.TakesMark || cell.Row.IsNotSecret)
            {
                items.Add(new Separator());
            }

            if (cell.TakesValues)
            {
                items.Add(Item("CellClear", UseText.RemoveFromEnvironment(cell.ShownEnvironment), "minus", () => table.Clear(cell), changes, danger: true));
            }

            items.Add(Item("KeyRemove", Strings.RemoveKey, "trash", () => table.RemoveKey(cell.Row), changes, danger: true));
            menu.ItemsSource = items;
        };
        menu.Closed += (_, _) =>
        {
            Classes.Remove("open");
            ShowActions();
        };
        return menu;
    }

    // The generator gives the keyboard back to what had it, which is the cell once what asked for it has closed.
    internal void Generate(ProjectTableViewModel table, TableCell cell, bool byKeyboard)
    {
        var how = byKeyboard ? NavigationMethod.Directional : NavigationMethod.Pointer;
        Dispatcher.UIThread.Post(
            () =>
            {
                if (ReferenceEquals(Cell, cell) && Focus(how))
                {
                    table.Generate(cell);
                }
            },
            DispatcherPriority.Loaded);
    }

    private static MenuItem Item(string name, string words, string icon, Action run, VaultChanges? changes = null, bool danger = false)
    {
        var item = new MenuItem { Name = name, Header = words, Icon = new KpIcon { Icon = icon }, Command = changes?.Command(run) ?? new RelayCommand(run) };
        item.Classes.Set("danger", danger);
        return item;
    }

    /// <summary>What can be done with the value, under the whole cell, so the menu keeps its place whatever is pressed to open it.</summary>
    internal void OpenMenu()
    {
        // What the last save left, whose rows are drawn anew, decides what is offered.
        if (Table is { } shown && Cell is { } old && shown.Written(old) is var now && !ReferenceEquals(now, old))
        {
            _grid.OpenMenu(now);
            return;
        }

        if (Cell is { HasValue: true, Row.IsRemoved: false } cell)
        {
            _openedByKeyboard = _grid.ShowsKeyboard;
            Menu = MenuFor(cell);
            Menu.ShowAt(this);
        }
        else if (Table is { } table && Cell is { TakesEdits: true, Row.IsRemoved: false } missing)
        {
            ChooseLogin(table, missing);
        }
    }

    /// <summary>Opens the environments whose value of the key this one can take a copy of, with what sharing it means under them.</summary>
    internal void OpenSources()
    {
        if (Table is not { } table || Cell is not { TakesEdits: true } cell || ProjectTableViewModel.SourcesOf(cell) is not { Count: > 0 } sources)
        {
            return;
        }

        var menu = new ButtonMenu { Placement = PlacementMode.BottomEdgeAlignedRight };

        foreach (var source in sources)
        {
            var from = source.LoginName is { } login ? new StackPanel { Classes = { "environment-words" }, Children = { new KpIcon { Icon = "key", Classes = { "small" } }, new TextBlock { Text = login } } } : null;
            var copy = TableCopy.Of(cell, source);
            menu.Items.Add(MenuChoice.Of("CopySource", source.ShownEnvironment, null, isOpen: false, new RelayCommand(() =>
            {
                _ = table.CopyOneAsync(copy);
                _grid.FocusSpot();
            }), from));
        }

        menu.Items.Add(new Separator());
        menu.Items.Add(new MenuItem { Name = "CopyNote", Classes = { "heading", "why" }, Header = table.CopyNote(cell), Focusable = false });
        menu.Closed += (_, _) => Classes.Remove("open");
        Classes.Add("open");
        Menu = menu;
        menu.ShowAt(this);
    }

    /// <summary>Opens the logins whose fields can give this cell its value.</summary>
    internal void ChooseLogin(ProjectTableViewModel table, TableCell cell, IReadOnlyList<TableCell>? all = null) =>
        Open(new LoginPickerView { DataContext = new LoginPickerViewModel(table, cell, all ?? [cell], () => Opened?.Hide()) });

    private void ShowValues(ProjectTableViewModel table, string kind, TableCell cell, IReadOnlyList<ValueChoice> values) =>
        Open(new ValueChoicesView { DataContext = new ValueChoicesViewModel(table, kind, cell, values, () => Opened?.Hide()) });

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
            _grid.Take(cell.Row.Name, cell.Environment);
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
