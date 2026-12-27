using System.ComponentModel;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Keypaste.Core;
using Keypaste.Core.Projects;
using Keypaste.Desktop.Controls;
using Keypaste.Desktop.Presentation;
using Keypaste.Desktop.Resources;
using Keypaste.Desktop.Theme.Tokens;
using Keypaste.Desktop.ViewModels.Projects;

namespace Keypaste.Desktop.Views.Projects;

/// <summary>The row a new key is typed in: its name, a value for each environment in view, and what adds it.</summary>
internal sealed class TableNewKey : Panel
{
    private readonly TableRows _rows;
    private readonly ProjectTableViewModel _table;
    private readonly NewKeyRow _key;
    private readonly TextBox _name;
    private readonly Border _names;
    private List<(string Environment, SecretField Field, SecretEditor Editor, TableValueView Follows, Border Cell)> _values = [];
    private readonly Border _foot;
    private readonly Border _ring = new() { Classes = { "table-new-ring" }, IsHitTestVisible = false, ZIndex = 2 };
    private readonly CheckBox _same = new() { Name = "NewKeySame", Content = Strings.SameInAll };
    private SecretField? _typedIn;
    private readonly TextBlock _said = new() { Name = "NewKeyNote" };

    internal TableNewKey(TableRows rows, ProjectTableViewModel table, NewKeyRow key)
    {
        _rows = rows;
        _table = table;
        _key = key;
        DataContext = key;
        Classes.Add("table-new");
        AutomationProperties.SetName(this, Strings.NewKeyLabel);

        _name = new TextBox { Name = "NewKeyName", Classes = { "bare", "mono" }, Text = key.Name, PlaceholderText = Strings.NewKeyPlaceholder };
        AutomationProperties.SetName(_name, Strings.NewKeyName);
        _name.TextChanged += (_, _) => key.Name = _name.Text ?? string.Empty;
        _name.PastingFromClipboard += (_, e) =>
        {
            e.Handled = true;
            table.PasteNameCommand.Execute(null);
        };
        Grid.SetColumn(_name, 1);

        // First for Tab and for a screen reader, and drawn over the values, which scroll beneath it.
        _names = new Border { Classes = { "table-name" }, ZIndex = 1, Child = new Border { Classes = { "name-ground" }, Child = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*"), Classes = { "table-name-line" }, Children = { new KpIcon { Icon = "plus" }, _name } } } };
        Children.Add(_names);

        _foot = Foot();
        Children.Add(_foot);
        Children.Add(_ring);
        AddHandler(KeyDownEvent, OnKey, RoutingStrategies.Tunnel);
        Show(table.Shown);
    }

    /// <summary>Gives each environment in view its box, in their order. A box stays with its value, so one being typed in keeps the keyboard.</summary>
    internal void Show(IReadOnlyList<string> shown)
    {
        var before = _values;
        _values = [.. shown.Select(environment => before.Find(value => ReferenceEquals(value.Field, _key.Values[environment])) is { Cell: not null } kept ? kept with { Environment = environment } : Box(environment))];

        foreach (var gone in before.Where(value => !_values.Exists(kept => kept.Cell == value.Cell)))
        {
            gone.Field.PropertyChanged -= OnChanged;
            gone.Editor.Sink = null;
            Children.Remove(gone.Cell);
        }

        for (var at = 0; at < _values.Count; at++)
        {
            // After the name, which is the first.
            var place = at + 1;
            var held = Children.IndexOf(_values[at].Cell);

            if (held < 0)
            {
                Children.Insert(place, _values[at].Cell);
            }
            else if (held != place)
            {
                Children.Move(held, place);
            }
        }

        Say();
    }

    private (string Environment, SecretField Field, SecretEditor Editor, TableValueView Follows, Border Cell) Box(string environment)
    {
        var field = _key.Values[environment];
        var editor = new SecretEditor { Classes = { "table-input" }, AcceptsReturn = true, DrawsLines = true, ShowsWhileInFront = true };
        var follows = new TableValueView { IsVisible = false };
        editor.GotFocus += (_, _) => _typedIn = field;

        if (this.IsAttachedToVisualTree())
        {
            field.PropertyChanged += OnChanged;
        }

        return (environment, field, editor, follows, new Border { Classes = { "table-new-value" }, Child = new Border { Classes = { "new-value-ground" }, Child = new Panel { Children = { editor, follows } } } });
    }

    private Border Foot()
    {
        var line = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto,Auto,Auto,Auto,Auto"), Classes = { "table-new-foot-line" }, Children = { _said } };

        _same.IsCheckedChanged += (_, _) => _key.IsSame = _same.IsChecked == true;
        Put(_same, 1);
        Put(new Button { Name = "NewKeyGenerate", Classes = { "ghost" }, Content = new StackPanel { Classes = { "icon-words" }, Children = { new KpIcon { Icon = "wand-2", Classes = { "small" } }, new TextBlock { Text = Strings.Generate } } }, Command = new RelayCommand(Generate) }, 2);
        Put(new Button { Name = "NewKeyFromLogin", Classes = { "ghost" }, Content = new StackPanel { Classes = { "icon-words" }, Children = { new KpIcon { Icon = "key", Classes = { "small" } }, new TextBlock { Text = Strings.FromALogin } } }, Command = new RelayCommand(TakeFromLogin) }, 3);
        Put(new Button { Name = "NewKeyCancel", Classes = { "ghost" }, Content = Strings.Cancel, Command = _table.CancelNewKeyCommand }, 4);
        Put(new Button { Name = "NewKeyAdd", Content = Strings.AddKey, Command = new RelayCommand(Finish) }, 5);
        return new Border { Classes = { "table-new-foot" }, Child = line };

        void Put(Control part, int column)
        {
            Grid.SetColumn(part, column);
            line.Children.Add(part);
        }
    }

    private void Finish()
    {
        if (_table.FinishNewKey())
        {
            FocusAdded();
        }
        else
        {
            _name.Focus();
            _name.SelectAll();
        }
    }

    private void FocusAdded()
    {
        if (_table.Added is { } added && _table.Shown is [var first, ..])
        {
            _rows.Grid.Focus(added.Name, first);
        }
    }

    // For the value the keyboard was last in, or the first.
    private void Generate()
    {
        if ((_values.Find(value => value.Field == _typedIn).Environment ?? _key.First) is { } environment)
        {
            _table.GenerateForNewKey(environment);
        }
    }

    private void TakeFromLogin()
    {
        if (!_table.FinishNewKey())
        {
            _name.Focus();
        }
        else if (_table.Added is { } added && _table.Shown is [var first, ..])
        {
            _rows.Grid.OpenLogins(added[first]);
        }
    }

    private void OnKey(object? sender, KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Escape:
                _table.CancelNewKeyCommand.Execute(null);
                break;

            case Key.Enter when e.KeyModifiers == KeyModifiers.None && e.Source is not Button:
                Finish();
                break;

            case Key.Enter when e.KeyModifiers == KeyModifiers.Shift && e.Source is SecretEditor editor:
                editor.TypeLineBreak();
                break;

            default:
                return;
        }

        e.Handled = true;
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _key.PropertyChanged += OnChanged;

        foreach (var (_, field, _, _, _) in _values)
        {
            field.PropertyChanged += OnChanged;
        }

        Dispatcher.UIThread.Post(() =>
        {
            // A key named by the search is ready for its first value.
            if (_key.Name.Length > 0 && _values is [var first, ..])
            {
                first.Editor.Focus();
            }
            else
            {
                _name.Focus();
            }
        }, DispatcherPriority.Loaded);
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        _key.PropertyChanged -= OnChanged;

        foreach (var (_, field, _, _, _) in _values)
        {
            field.PropertyChanged -= OnChanged;
        }

        foreach (var (_, _, editor, _, _) in _values)
        {
            editor.Sink = null;
        }

        base.OnDetachedFromVisualTree(e);
    }

    private void OnChanged(object? sender, PropertyChangedEventArgs e) => Say();

    private void Say()
    {
        if (_name.Text != _key.Name)
        {
            _name.Text = _key.Name;
        }

        _same.IsVisible = _key.OffersSame;
        _same.IsChecked = _key.IsSame;
        _said.Text = _key.Problem ?? Strings.OrPasteAWholeEnv;
        _said.Classes.Set("danger", _key.HasProblem);
        Announcer.SetSays(_said, _key.Problem);

        for (var at = 0; at < _values.Count; at++)
        {
            var (environment, _, editor, following, _) = _values[at];
            var value = _key.ValueFor(environment);
            var shown = EntryNameSanitizer.Sanitize(environment).Text;
            AutomationProperties.SetName(editor, _key.Name.Length > 0 ? UseText.KeyIn(EntryNameSanitizer.Sanitize(_key.Name).Text, shown) : UseText.ValueIn(shown));
            var follows = _key.IsSame && environment != _key.First;
            editor.Sink = value;
            editor.MaskedLength = value.MaskedLength;
            editor.IsVisible = !follows;
            editor.PlaceholderText = Strings.Value;
            following.IsVisible = follows;
            following.DataContext = follows && value.HasValue ? Following(value) : null;
        }

        InvalidateMeasure();
    }

    private TableValue Following(SecretField first)
    {
        var text = first.Compose();
        return TableValue.Of(text, ProjectTable.Hides(isNotSecret: false, _key.Name, text), reveals: false);
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        var columns = _rows.Columns;
        var height = Token.Of<double>("KpTableNewRowHeight");

        for (var at = 0; at < _values.Count; at++)
        {
            _values[at].Cell.Measure(new Size(columns.Of(at, _values.Count).Width, double.PositiveInfinity));
            height = Math.Max(height, _values[at].Cell.DesiredSize.Height);
        }

        _names.Measure(new Size(columns.Name, height));
        _foot.Measure(new Size(Math.Min(columns.Total, _rows.ViewWidth), double.PositiveInfinity));
        _ring.Measure(new Size(Math.Min(columns.Total, _rows.ViewWidth), double.PositiveInfinity));
        return new Size(columns.Total, height + _foot.DesiredSize.Height);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        var columns = _rows.Columns;
        var height = finalSize.Height - _foot.DesiredSize.Height;
        _names.Arrange(new Rect(_rows.Offset.X, 0, columns.Name, height));

        for (var at = 0; at < _values.Count; at++)
        {
            var (left, width) = columns.Of(at, _values.Count);
            _values[at].Cell.Arrange(new Rect(left, 0, width, height));
        }

        _foot.Arrange(new Rect(_rows.Offset.X, height, Math.Min(columns.Total, _rows.ViewWidth), _foot.DesiredSize.Height));
        _ring.Arrange(new Rect(_rows.Offset.X, 0, Math.Min(columns.Total, _rows.ViewWidth), finalSize.Height));
        return finalSize;
    }

    protected override AutomationPeer OnCreateAutomationPeer() => new TablePartPeer(this, AutomationControlType.Group);
}
