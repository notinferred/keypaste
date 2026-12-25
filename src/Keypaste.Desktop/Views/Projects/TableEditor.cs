using System.ComponentModel;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Keypaste.Desktop.Controls;
using Keypaste.Desktop.Presentation;
using Keypaste.Desktop.Resources;
using Keypaste.Desktop.ViewModels.Projects;

namespace Keypaste.Desktop.Views.Projects;

/// <summary>The value being typed, over its cell and as tall as its lines, with what else it changes, or a login to take it from, under it.</summary>
internal sealed class TableEditor : StackPanel
{
    private readonly TableGrid _grid;
    private readonly ProjectTableViewModel _table;
    private readonly SecretField _text;
    private readonly SecretEditor _editor;
    private Border? _under;

    internal TableEditor(TableGrid grid, ProjectTableViewModel table, TableCell cell, SecretField text)
    {
        _grid = grid;
        _table = table;
        _text = text;
        Cell = cell;
        Classes.Add("table-editor");
        _editor = new SecretEditor
        {
            Name = "CellEditor",
            Classes = { "table-input" },
            Sink = text,
            MaskedLength = text.MaskedLength,
            AcceptsReturn = true,
            DrawsLines = true,
            ShowsWhileInFront = true,
            PlaceholderText = Strings.TypeAValue,
        };
        AutomationProperties.SetName(_editor, UseText.KeyIn(cell.Row.ShownName, cell.ShownEnvironment));
        Children.Add(new Border { Classes = { "table-input-box" }, Child = _editor });
        _editor.AddHandler(KeyDownEvent, OnKey, RoutingStrategies.Tunnel);
        ShowUnder();
    }

    internal TableCell Cell { get; }

    /// <summary>How much of its height is what it says under the value.</summary>
    internal double UnderHeight => _under?.DesiredSize.Height ?? 0;

    /// <summary>Whether what it says is over the value, for want of room under it.</summary>
    internal bool SaysAbove
    {
        get;
        set
        {
            if (field != value)
            {
                field = value;
                PlaceUnder();
            }
        }
    }

    internal void TakeKeyboard()
    {
        _editor.Focus();

        if (_table.StartedByTyping)
        {
            _editor.Select(_text.Length, _text.Length);
        }
        else
        {
            _editor.SelectAll();
        }

        this.BringIntoView();
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _text.PropertyChanged += OnTyped;
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        _text.PropertyChanged -= OnTyped;
        _editor.Sink = null;
        base.OnDetachedFromVisualTree(e);
    }

    private void OnTyped(object? sender, PropertyChangedEventArgs e)
    {
        _editor.MaskedLength = _text.MaskedLength;
        ShowUnder();
    }

    private void ShowUnder()
    {
        if (_under is not null)
        {
            Children.Remove(_under);
            _under = null;
        }

        if (_table.AlsoChanges is { } places)
        {
            var words = new TextBlock { Text = places, Name = "AlsoChanges" };
            Grid.SetColumn(words, 1);
            _under = new Border { Classes = { "table-under" }, Child = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*"), Classes = { "table-under-line" }, Children = { new KpIcon { Icon = "key", Classes = { "small" } }, words } } };
            Announcer.SetSays(_under, places);
        }
        else if (_table.OffersLogin)
        {
            var offer = new Button
            {
                Name = "UseLogin",
                Classes = { "ghost", "sm" },
                Content = new StackPanel { Classes = { "icon-words" }, Children = { new KpIcon { Icon = "key", Classes = { "small" } }, new TextBlock { Text = Strings.UseOneFromALogin } } },
                Command = new RelayCommand(ChooseLogin),
            };
            _under = new Border { Classes = { "table-under", "offers" }, Child = offer };
        }

        PlaceUnder();
    }

    private void PlaceUnder()
    {
        if (_under is { } under)
        {
            Children.Remove(under);
            under.Classes.Set("above", SaysAbove);
            Children.Insert(SaysAbove ? 0 : 1, under);
        }
    }

    private void ChooseLogin()
    {
        _table.EndEdit();
        _grid.OpenLogins(Cell);
    }

    private void OnKey(object? sender, KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Escape:
                _table.CancelEdit();
                break;

            case Key.Enter when e.KeyModifiers == KeyModifiers.None:
                _table.EndEdit();
                break;

            case Key.Enter when e.KeyModifiers == KeyModifiers.Shift:
                _editor.TypeLineBreak();
                break;

            case Key.Tab when e.KeyModifiers is KeyModifiers.None or KeyModifiers.Shift:
                _grid.Step(e.KeyModifiers == KeyModifiers.Shift ? -1 : 1);
                break;

            default:
                return;
        }

        e.Handled = true;
    }
}
