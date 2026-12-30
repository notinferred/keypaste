using System.ComponentModel;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Keypaste.Core;
using Keypaste.Desktop.Controls;
using Keypaste.Desktop.Resources;
using Keypaste.Desktop.Theme.Tokens;
using Keypaste.Desktop.ViewModels.Projects;

namespace Keypaste.Desktop.Views.Projects;

/// <summary>The row a new key is typed in, the same whatever is in view: its name, one value, a tick for each environment that gets it, and what adds it.</summary>
internal sealed class TableNewKey : Panel
{
    private readonly TableRows _rows;
    private readonly ProjectTableViewModel _table;
    private readonly NewKeyRow _key;
    private readonly TextBox _name;
    private readonly Border _names;
    private readonly SecretEditor _editor = new SecretEditor { Name = "NewKeyValue", Classes = { "table-input" }, AcceptsReturn = true, DrawsLines = true, PlaceholderText = Strings.Value };
    private readonly Border _value;
    private readonly WrapPanel _ticks = new() { Classes = { "new-key-ticks" } };
    private readonly TextBlock _said = new() { Name = "NewKeyNote" };
    private readonly Button _add;
    private readonly Border _foot;
    private readonly Border _ring = new() { Classes = { "table-new-ring" }, IsHitTestVisible = false, ZIndex = 2 };
    private IReadOnlyList<string> _offered = [];

    internal TableNewKey(TableRows rows, ProjectTableViewModel table, NewKeyRow key)
    {
        _rows = rows;
        _table = table;
        _key = key;
        IsNarrow = table.IsNarrow;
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
        _names = new Border { Classes = { "table-name" }, Child = new Border { Classes = { "name-ground" }, Child = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*"), Classes = { "table-name-line" }, Children = { new KpIcon { Icon = "plus" }, _name } } } };
        _value = new Border { Classes = { "table-new-value" }, Child = new Border { Classes = { "new-value-ground" }, Child = _editor } };
        _add = new Button { Name = "NewKeyAdd", Content = Strings.AddKey, Command = new RelayCommand(Finish) };
        _foot = Foot();
        Children.AddRange([_names, _value, _foot, _ring]);
        AddHandler(KeyDownEvent, OnKey, RoutingStrategies.Tunnel);
        Say();
    }

    /// <summary>Whether it was made for a narrow window.</summary>
    internal bool IsNarrow { get; }

    private Border Foot()
    {
        var line = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto,Auto,Auto,Auto"), Classes = { "table-new-foot-line" }, Children = { new StackPanel { Children = { _said, _ticks } } } };
        Put(Offer("NewKeyGenerate", Strings.Generate, "wand-2", () => _table.GenerateForNewKey()), 1);
        Put(Offer("NewKeyFromLogin", Strings.FromALogin, "key", TakeFromLogin), 2);
        Put(new Button { Name = "NewKeyCancel", Classes = { "ghost" }, Content = Strings.Cancel, Command = _table.CancelNewKeyCommand }, 3);
        Put(_add, 4);
        return new Border { Classes = { "table-new-foot" }, Child = line };

        void Put(Control part, int column)
        {
            Grid.SetColumn(part, column);
            line.Children.Add(part);
        }

        // Narrow, its icon alone leaves the ticks their room.
        Button Offer(string name, string words, string icon, Action run)
        {
            var content = new StackPanel { Classes = { "icon-words" }, Children = { new KpIcon { Icon = icon, Classes = { "small" } } } };

            if (!IsNarrow)
            {
                content.Children.Add(new TextBlock { Text = words });
            }

            var offer = new Button { Name = name, Classes = { "ghost" }, Content = content, Command = new RelayCommand(run) };
            AutomationProperties.SetName(offer, words);
            ToolTip.SetTip(offer, IsNarrow ? words : null);
            return offer;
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

    // On its value in the environment in view, or on its name, open where every one is.
    private void FocusAdded()
    {
        if (_table.Added is { } added)
        {
            _rows.Grid.Focus(added.Name, _table.InView);
        }
    }

    private void TakeFromLogin()
    {
        List<string> to = [.. _key.Environments.Where(_key.GoesTo)];

        if (!_table.FinishNewKey())
        {
            _name.Focus();
        }
        else if (_table.Added is { } added && to.Count > 0)
        {
            var first = _table.InView is { } inView && to.Contains(inView, StringComparer.Ordinal) ? inView : to[0];

            if (!_table.IsAll && first != _table.InView)
            {
                _table.OpenInAll(added.Name);
            }

            _rows.Grid.OpenLogins(added[first], [.. to.Select(environment => added[environment])]);
        }
    }

    private void OnKey(object? sender, KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Escape:
                _table.CancelNewKeyCommand.Execute(null);
                break;

            case Key.Enter when e.KeyModifiers == KeyModifiers.None && (e.Source is not Button || e.Source is CheckBox):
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
        _editor.Sink = _key.Value;
        _key.PropertyChanged += OnChanged;
        _key.Value.PropertyChanged += OnChanged;

        Dispatcher.UIThread.Post(() =>
        {
            // A key named by the search is ready for its value.
            if (_key.Name.Length > 0)
            {
                _editor.Focus();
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
        _key.Value.PropertyChanged -= OnChanged;
        _editor.Sink = null;
        base.OnDetachedFromVisualTree(e);
    }

    private void OnChanged(object? sender, PropertyChangedEventArgs e) => Say();

    private void Say()
    {
        if (_name.Text != _key.Name)
        {
            _name.Text = _key.Name;
        }

        AutomationProperties.SetName(_editor, _key.Name.Length > 0 ? UseText.ValueOf(EntryNameSanitizer.Sanitize(_key.Name).Text) : Strings.Value);
        _editor.MaskedLength = _key.Value.MaskedLength;
        _add.IsEnabled = _key.CanAdd;

        _ticks.IsVisible = _key.Environments.Count > 1 || !_key.GoesSomewhere;
        _said.IsVisible = _key.HasProblem || !_ticks.IsVisible;
        _said.Text = _key.Problem ?? Strings.OrPasteAWholeEnv;
        _said.Classes.Set("danger", _key.HasProblem);
        Announcer.SetSays(_said, _key.Problem);

        if (!_offered.SequenceEqual(_key.Environments, StringComparer.Ordinal))
        {
            _offered = _key.Environments;
            _ticks.Children.Clear();
            _ticks.Children.Add(new TextBlock { Text = Strings.PutItIn });
            _ticks.Children.AddRange(_offered.Select(Tick));
        }

        foreach (var tick in _ticks.Children.OfType<CheckBox>())
        {
            tick.IsChecked = _key.GoesTo((string)tick.Tag!);
        }

        InvalidateMeasure();
    }

    private CheckBox Tick(string environment)
    {
        var shown = EntryNameSanitizer.Sanitize(environment).Text;
        var tick = new CheckBox { Name = "NewKeyGoesTo", Tag = environment, Content = new TextBlock { Classes = { "mono" }, Text = shown }, IsChecked = _key.GoesTo(environment) };
        AutomationProperties.SetName(tick, UseText.PutItIn(shown));
        tick.IsCheckedChanged += (_, _) => _key.Tick(environment, tick.IsChecked == true);
        return tick;
    }

    private double Wide => Math.Min(_rows.Columns.Total, _rows.ViewWidth);

    // The name keeps its column where one environment is in view, and leaves the value half the row where every one is.
    private double NameWide => Math.Min(_rows.Columns.Name, _table.IsAll ? Wide / 2 : Wide);

    protected override Size MeasureOverride(Size availableSize)
    {
        _value.Measure(new Size(Wide - NameWide, double.PositiveInfinity));
        var height = Math.Max(Token.Of<double>("KpTableNewRowHeight"), _value.DesiredSize.Height);
        _names.Measure(new Size(NameWide, height));
        _foot.Measure(new Size(Wide, double.PositiveInfinity));
        _ring.Measure(new Size(Wide, double.PositiveInfinity));
        return new Size(_rows.Columns.Total, height + _foot.DesiredSize.Height);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        var (left, height) = (_rows.Offset.X, finalSize.Height - _foot.DesiredSize.Height);
        _names.Arrange(new Rect(left, 0, NameWide, height));
        _value.Arrange(new Rect(left + NameWide, 0, Wide - NameWide, height));
        _foot.Arrange(new Rect(left, height, Wide, _foot.DesiredSize.Height));
        _ring.Arrange(new Rect(left, 0, Wide, finalSize.Height));
        return finalSize;
    }

    protected override AutomationPeer OnCreateAutomationPeer() => new TablePartPeer(this, AutomationControlType.Group);
}
