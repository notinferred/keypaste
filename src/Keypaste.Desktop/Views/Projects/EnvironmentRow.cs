using System.ComponentModel;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Keypaste.Desktop.Controls;
using Keypaste.Desktop.Resources;
using Keypaste.Desktop.Theme.Tokens;
using Keypaste.Desktop.ViewModels.Projects;

namespace Keypaste.Desktop.Views.Projects;

/// <summary>
/// The environments of a project over its table: All, then each one, the one in view filled and with its menu. Those that don't fit are in a menu at
/// the end, and a narrow window has one menu for them all. One Tab stop, whose parts the arrow keys walk.
/// </summary>
internal sealed class EnvironmentRow : Panel
{
    private readonly List<(string? Environment, Control Tab, double Width)> _tabs = [];
    private EnvProjectViewModel? _project;
    private IReadOnlyList<EnvironmentTab> _shown = [];
    private bool _offersAll;
    private bool _isNarrow;
    private Button? _rest;
    private Button? _more;
    private Button? _new;
    private Button? _fact;
    private double _factWidth;

    // The parts whose menus are open stand still until they close.
    private bool _isStale;

    /// <summary>The name being typed, open at its button, or null.</summary>
    internal Popover? Naming { get; private set; }

    public EnvironmentRow()
    {
        Classes.Add("environments");
        AutomationProperties.SetName(this, Strings.Environments);
        AddHandler(KeyDownEvent, OnKey, RoutingStrategies.Bubble);
        AddHandler(GotFocusEvent, (_, e) => MarkStop(e.Source as Button), RoutingStrategies.Bubble);
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        Follow(false);
        _project = DataContext as EnvProjectViewModel;
        Follow(true);
        Draw();
    }

    private void Follow(bool follows)
    {
        if (_project is not { } project)
        {
            return;
        }

        project.PropertyChanged -= OnProjectChanged;
        project.Table.PropertyChanged -= OnChanged;
        project.Files.PropertyChanged -= OnChanged;

        if (follows)
        {
            project.PropertyChanged += OnProjectChanged;
            project.Table.PropertyChanged += OnChanged;
            project.Files.PropertyChanged += OnChanged;
        }
    }

    private void OnChanged(object? sender, PropertyChangedEventArgs e) => Show();

    private void OnProjectChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(EnvProjectViewModel.Naming))
        {
            Naming?.Hide();

            if (_project?.Naming is { } naming)
            {
                // Asked from a menu, it opens once that has closed.
                Dispatcher.UIThread.Post(() => OpenName(naming), DispatcherPriority.Loaded);
            }
        }
    }

    private void OpenName(EnvironmentNameViewModel naming)
    {
        if (!ReferenceEquals(_project?.Naming, naming) || (naming.IsNew ? _new : _more) is not { } at)
        {
            return;
        }

        var popover = new Popover
        {
            Content = new EnvironmentNameView { DataContext = naming },
            VerticalOffset = Token.Of<double>("KpTablePopoverGap"),
            Placement = _isNarrow && naming.IsNew ? PlacementMode.BottomEdgeAlignedRight : PlacementMode.BottomEdgeAlignedLeft,
        };
        popover.Closed += (_, _) =>
        {
            Naming = null;

            if (ReferenceEquals(_project?.Naming, naming))
            {
                _project.StopNaming();
            }

            DrawIfStale();
        };
        Naming = popover;
        popover.ShowAt(at);
    }

    private void Show()
    {
        if (_project is not { } project)
        {
            return;
        }

        if (!_shown.SequenceEqual(project.Environments) || _offersAll != project.Table.OffersAll || _isNarrow != project.Table.IsNarrow)
        {
            Draw();
        }
        else
        {
            Mark();
        }
    }

    private bool HoldsOpen => Naming is not null || _more?.Flyout is { IsOpen: true } || _rest?.Flyout is { IsOpen: true };

    private void DrawIfStale()
    {
        if (_isStale && !HoldsOpen)
        {
            Draw();
        }
    }

    private void Draw()
    {
        if (_isStale = HoldsOpen)
        {
            return;
        }

        var held = Children.Count > 0 && IsKeyboardFocusWithin ? Stops().FirstOrDefault(stop => stop.IsFocused) : null;
        var (heldName, byKeyboard) = (held?.Name, held?.Classes.Contains(":focus-visible") == true);
        var heldTab = _tabs.Find(tab => held is not null && tab.Tab == held.Parent?.Parent);
        Children.Clear();
        _tabs.Clear();
        (_rest, _more, _new, _fact, _factWidth) = (null, null, null, null, 0);

        if (_project is not { } project)
        {
            return;
        }

        (_shown, _offersAll, _isNarrow) = (project.Environments, project.Table.OffersAll, project.Table.IsNarrow);

        if (_isNarrow)
        {
            Children.Add(_rest = Menu("ChooseEnvironment"));
            _rest.Classes.Remove("ghost");

            if (_shown.FirstOrDefault(tab => tab.IsInView) is { } inView)
            {
                Children.Add(_more = MoreOf(project, inView));

                if ((_fact = TableHead.Fact(project.Table, inView.Name)) is not null)
                {
                    Children.Add(_fact);
                }
            }
        }
        else
        {
            if (_offersAll)
            {
                Add(null, Tab(project, null));
            }

            foreach (var tab in _shown)
            {
                Add(tab.Name, Tab(project, tab));
            }

            Children.Add(_rest = Menu("MoreEnvironments"));
        }

        _new = new Button
        {
            Name = "NewEnvironment",
            Classes = { "ghost" },
            Content = new StackPanel { Classes = { "icon-words" }, Children = { new KpIcon { Icon = "plus" }, new TextBlock { Text = Strings.NewEnvironment } } },
            Command = project.BeginNewEnvironmentCommand,
        };
        AutomationProperties.SetName(_new, Strings.NewEnvironment);
        Children.Add(_new);
        Mark();

        if (held is not null)
        {
            UpdateLayout();
            var again = heldTab.Tab is not null ? TabOf(heldTab.Environment) : Stops().FirstOrDefault(stop => stop.Name == heldName);
            ((Button?)again ?? Stops().FirstOrDefault())?.Focus(byKeyboard ? NavigationMethod.Directional : NavigationMethod.Pointer);
        }

        MarkStop(Stops().FirstOrDefault(stop => stop.IsFocused) ?? TabOf(project.Table.InView) ?? _rest);

        void Add(string? environment, Control tab)
        {
            _tabs.Add((environment, tab, 0));
            Children.Add(tab);
        }
    }

    private Border Tab(EnvProjectViewModel project, EnvironmentTab? tab)
    {
        var words = new StackPanel { Classes = { "environment-words" } };
        words.Children.Add(new TextBlock { Classes = { tab is null ? "all" : "mono" }, Text = tab?.Shown ?? Strings.AllEnvironments });
        words.Children.AddRange(tab is null ? [] : Facts(tab));

        // The row says which is in view, so a press on the one that is leaves it chosen.
        var press = new ToggleButton { Name = "EnvironmentTab", Classes = { "environment" }, Content = words, Command = project.Table.OpenCommand, CommandParameter = tab?.Name };
        press.Click += (_, _) => Mark();
        AutomationProperties.SetName(press, tab?.Label ?? Strings.AllEnvironments);
        AutomationProperties.SetControlTypeOverride(press, AutomationControlType.TabItem);
        ToolTip.SetTip(press, tab?.KeptTip);

        var line = new StackPanel { Classes = { "environment-line" }, Children = { press } };

        if (tab is { IsInView: true })
        {
            line.Children.Add(_more = MoreOf(project, tab));
        }

        var place = new Border { Classes = { "environment-tab" }, Child = line };
        place.Classes.Set("on", tab?.IsInView ?? project.Table.IsAll);
        return place;
    }

    /// <summary>What is said after an environment's name: that a .env here keeps it, how many keys it lacks, and that it isn't saved.</summary>
    private static IEnumerable<Control> Facts(EnvironmentTab tab)
    {
        if (tab.KeptIn is not null)
        {
            yield return new KpIcon { Icon = "laptop", Classes = { "small" } };
        }

        if (tab.MissingLabel is { } missing)
        {
            yield return new TextBlock { Classes = { "environment-missing" }, Text = missing };
        }

        if (tab.IsUnsaved)
        {
            yield return new Border { Classes = { "changes-dot" } };
        }
    }

    private Button MoreOf(EnvProjectViewModel project, EnvironmentTab tab)
    {
        var menu = new ButtonMenu { Placement = PlacementMode.BottomEdgeAlignedLeft };
        var more = new Button { Name = "EnvironmentMore", Classes = { "icon", "ghost", "table-action" }, Content = new KpIcon { Icon = "ellipsis", Classes = { "small" } }, Flyout = menu };

        foreach (var choice in project.EnvironmentMenu(tab.Name))
        {
            if (choice.StartsGroup)
            {
                menu.Items.Add(new Separator());
            }

            var item = new MenuItem { Header = choice.Words, Icon = new KpIcon { Icon = choice.Icon }, Command = choice.Run, IsEnabled = choice.Run is not null };
            item.Classes.Set("danger", choice.IsDanger);
            menu.Items.Add(item);

            if (choice.Why is { } why)
            {
                menu.Items.Add(new MenuItem { Name = "EnvironmentStays", Classes = { "heading", "why" }, Header = why, Focusable = false });
                AutomationProperties.SetHelpText(more, why);
            }
        }

        menu.Closed += (_, _) => Dispatcher.UIThread.Post(DrawIfStale, DispatcherPriority.Loaded);
        AutomationProperties.SetName(more, UseText.MoreFor(tab.Shown));
        ToolTip.SetTip(more, UseText.MoreFor(tab.Shown));
        return more;
    }

    private Button Menu(string name)
    {
        var menu = new ButtonMenu { Placement = PlacementMode.BottomEdgeAlignedLeft };
        menu.Closed += (_, _) => Dispatcher.UIThread.Post(DrawIfStale, DispatcherPriority.Loaded);
        return new Button { Name = name, Classes = { "ghost" }, Flyout = menu };
    }

    private static void Fill(Button button, IReadOnlyList<Control> words, IReadOnlyList<MenuItem> choices)
    {
        var line = new StackPanel { Classes = { "environment-words" } };
        line.Children.AddRange(words);
        line.Children.Add(new KpIcon { Icon = "chevron-down", Classes = { "chevron" } });
        button.Content = line;
        var menu = (ButtonMenu)button.Flyout!;
        menu.Items.Clear();

        foreach (var choice in choices)
        {
            menu.Items.Add(choice);
        }
    }

    private static MenuItem Choice(EnvProjectViewModel project, EnvironmentTab? tab)
    {
        var state = new StackPanel { Classes = { "environment-words" } };
        state.Children.AddRange(tab is null ? [] : Facts(tab));
        var item = MenuChoice.Of("EnvironmentChoice", tab?.Shown ?? Strings.AllEnvironments, null, tab?.IsInView ?? project.Table.IsAll, new RelayCommand(() => project.Table.Open(tab?.Name)), state);
        AutomationProperties.SetName(item, tab?.Label ?? Strings.AllEnvironments);
        return item;
    }

    private void Mark()
    {
        foreach (var (environment, tab, _) in _tabs)
        {
            if (PressOf(tab) is { } press)
            {
                press.IsChecked = environment == _project?.Table.InView;
            }
        }
    }

    private static ToggleButton? PressOf(Control tab) => (tab as Border)?.Child is Panel { Children: [ToggleButton press, ..] } ? press : null;

    private ToggleButton? TabOf(string? environment) => _tabs.Find(tab => tab.Environment == environment && tab.Tab is { IsVisible: true }) is { Tab: { } tab } ? PressOf(tab) : null;

    /// <summary>What the arrow keys walk, in the order it is drawn.</summary>
    private List<Button> Stops() =>
    [
        .. Children.Where(child => child.IsVisible)
            .SelectMany(child => child is Border { Child: Panel line } ? line.Children.OfType<Button>() : child is Button button ? [button] : [])
            .Where(stop => stop.IsEffectivelyEnabled),
    ];

    private void MarkStop(Button? at)
    {
        var stops = Stops();

        if (at is not null && stops.Contains(at))
        {
            stops.ForEach(stop => stop.IsTabStop = stop == at);
        }
    }

    private void OnKey(object? sender, KeyEventArgs e)
    {
        if (e.KeyModifiers != KeyModifiers.None || e.Key is not (Key.Left or Key.Right or Key.Home or Key.End))
        {
            return;
        }

        var stops = Stops();
        var at = stops.FindIndex(stop => stop.IsFocused);

        if (at >= 0)
        {
            var to = e.Key switch { Key.Left => at - 1, Key.Right => at + 1, Key.Home => 0, _ => stops.Count - 1 };
            stops[Math.Clamp(to, 0, stops.Count - 1)].Focus(NavigationMethod.Directional);
            e.Handled = true;
        }
    }

    private static double Gap => Token.Of<double>("KpEnvironmentsGap");

    protected override Size MeasureOverride(Size availableSize)
    {
        var free = new Size(double.PositiveInfinity, double.PositiveInfinity);

        for (var at = 0; at < _tabs.Count; at++)
        {
            if (_tabs[at].Width == 0)
            {
                _tabs[at].Tab.Measure(free);
                _tabs[at] = _tabs[at] with { Width = _tabs[at].Tab.DesiredSize.Width };
            }
        }

        if (_project is { } project)
        {
            if (_isNarrow)
            {
                FillChooser(project);

                if (_fact is { } fact)
                {
                    _factWidth = _factWidth > 0 ? _factWidth : Wide(fact);
                    fact.IsVisible = Children.Where(child => child != fact).Sum(child => Wide(child) + Gap) + _factWidth <= availableSize.Width;
                }

                double Wide(Control child)
                {
                    child.Measure(free);
                    return child.DesiredSize.Width;
                }
            }
            else
            {
                Part(project, availableSize.Width, free);
            }
        }

        foreach (var child in Children)
        {
            child.Measure(free);
        }

        return new Size(
            double.IsInfinity(availableSize.Width) ? Children.Sum(child => child.DesiredSize.Width + Gap) : availableSize.Width,
            Math.Max(Token.Of<double>("KpButtonHeight"), Children.Select(child => child.DesiredSize.Height).DefaultIfEmpty().Max()));
    }

    // The one in view has a place, and the others in their order as far as they fit.
    private void Part(EnvProjectViewModel project, double room, Size free)
    {
        _new!.Measure(free);
        var left = room - _new.DesiredSize.Width;

        if (_tabs.Sum(tab => tab.Width + Gap) <= left)
        {
            _tabs.ForEach(tab => tab.Tab.IsVisible = true);
            _rest!.IsVisible = false;
            return;
        }

        left -= Token.Of<double>("KpEnvironmentsRest") + Gap;
        var inView = _tabs.Find(tab => tab.Environment == project.Table.InView);
        left -= inView.Width + Gap;
        var fits = true;
        List<EnvironmentTab> rest = [];

        foreach (var tab in _tabs)
        {
            if (tab.Tab != inView.Tab)
            {
                fits = fits && (left -= tab.Width + Gap) >= 0;
            }

            tab.Tab.IsVisible = fits || tab.Tab == inView.Tab;

            if (!tab.Tab.IsVisible && _shown.FirstOrDefault(shown => shown.Name == tab.Environment) is { } hidden)
            {
                rest.Add(hidden);
            }
        }

        _rest!.IsVisible = rest.Count > 0;

        if (_rest.Flyout is not { IsOpen: true } && !rest.SequenceEqual(_rest.Tag as IReadOnlyList<EnvironmentTab> ?? []))
        {
            _rest.Tag = rest;
            var missing = rest.Sum(tab => tab.Missing);
            Fill(_rest, [new TextBlock { Text = UseText.MoreEnvironments(rest.Count) }, .. missing > 0 ? [new TextBlock { Classes = { "environment-missing" }, Text = UseText.CountMissing(missing) }] : Array.Empty<Control>()], [.. rest.Select(tab => Choice(project, tab))]);
        }
    }

    private void FillChooser(EnvProjectViewModel project)
    {
        if (_rest!.Tag is not null)
        {
            return;
        }

        _rest.Tag = _shown;
        var inView = _shown.FirstOrDefault(tab => tab.IsInView);
        var unsaved = inView?.IsUnsaved ?? _shown.Any(tab => tab.IsUnsaved);
        AutomationProperties.SetName(_rest, UseText.EnvironmentInView(inView?.Label ?? Strings.AllEnvironments));
        Fill(
            _rest,
            [
                new TextBlock { Classes = { inView is null ? "all" : "mono" }, Text = inView?.Shown ?? Strings.AllEnvironments },
                .. inView is null ? unsaved ? [new Border { Classes = { "changes-dot" } }] : Array.Empty<Control>() : Facts(inView),
            ],
            [.. _offersAll ? [Choice(project, null)] : Array.Empty<MenuItem>(), .. _shown.Select(tab => Choice(project, tab))]);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        var left = 0.0;

        foreach (var child in Children.Where(child => child.IsVisible))
        {
            var width = child.DesiredSize.Width;

            // Narrow, New environment keeps the row's end whatever is in view.
            var at = _isNarrow && child == _new ? Math.Max(left, finalSize.Width - width) : left;
            child.Arrange(new Rect(at, 0, width, finalSize.Height));
            left += width + Gap;
        }

        return finalSize;
    }

    protected override AutomationPeer OnCreateAutomationPeer() => new TablePartPeer(this, AutomationControlType.Tab);
}
