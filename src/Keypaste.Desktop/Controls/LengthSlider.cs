using Avalonia;
using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Automation.Provider;
using Avalonia.Controls.Primitives;
using Avalonia.Data;
using Avalonia.Input;

namespace Keypaste.Desktop.Controls;

/// <summary>
/// A slider of whole lengths whose travel gives most of its room to the usual ones: the first few up to 20 take 36% of it, those up to 64 reach 82%,
/// and the rest reach <see cref="Most"/> in what is left. The arrow keys move by one, so every length can be reached.
/// </summary>
/// <remarks>Its own <see cref="RangeBase.Value"/> is the thumb's place from 0 to 1; assistive technology is told the length.</remarks>
internal sealed class LengthSlider : RowSlider
{
    // Between the least and the most, where the steps grow narrower.
    private static readonly (int Length, double Place)[] _bends = [(20, 0.36), (64, 0.82)];

    private const int _page = 10;

    internal static readonly StyledProperty<int> LengthProperty =
        AvaloniaProperty.Register<LengthSlider, int>(nameof(Length), defaultBindingMode: BindingMode.TwoWay, coerce: (slider, length) => ((LengthSlider)slider).Held(length));

    internal static readonly StyledProperty<int> LeastProperty =
        AvaloniaProperty.Register<LengthSlider, int>(nameof(Least));

    internal static readonly StyledProperty<int> MostProperty =
        AvaloniaProperty.Register<LengthSlider, int>(nameof(Most), defaultValue: _bends[^1].Length + 1);

    private bool _placing;

    public LengthSlider() => (Minimum, Maximum) = (0, 1);

    internal int Length
    {
        get => GetValue(LengthProperty);
        set => SetValue(LengthProperty, value);
    }

    internal int Least
    {
        get => GetValue(LeastProperty);
        set => SetValue(LeastProperty, value);
    }

    internal int Most
    {
        get => GetValue(MostProperty);
        set => SetValue(MostProperty, value);
    }

    /// <summary>Where the thumb stands for <paramref name="length"/>, from 0 to 1.</summary>
    internal double PlaceOf(int length)
    {
        var (from, to) = Piece(end => length <= end.Length);
        return from.Place + ((to.Place - from.Place) * (length - from.Length) / (to.Length - from.Length));
    }

    /// <summary>The whole length nearest to <paramref name="place"/>.</summary>
    internal int LengthAt(double place)
    {
        var (from, to) = Piece(end => place <= end.Place);
        return Held((int)Math.Round(from.Length + ((to.Length - from.Length) * (place - from.Place) / (to.Place - from.Place))));
    }

    // The straight piece that holds what is asked, by its end.
    private ((int Length, double Place) From, (int Length, double Place) To) Piece(Func<(int Length, double Place), bool> holds)
    {
        (int Length, double Place) from = (Least, 0);

        foreach (var end in _bends)
        {
            if (holds(end))
            {
                return (from, end);
            }

            from = end;
        }

        return (from, (Most, 1));
    }

    protected override void MoveTo(double place) => SetCurrentValue(LengthProperty, LengthAt(place));

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        ArgumentNullException.ThrowIfNull(change);
        base.OnPropertyChanged(change);

        if (change.Property == LeastProperty || change.Property == MostProperty)
        {
            CoerceValue(LengthProperty);
            PlaceThumb();
        }
        else if (change.Property == LengthProperty)
        {
            PlaceThumb();
        }
        else if (change.Property == ValueProperty && !_placing)
        {
            SetCurrentValue(LengthProperty, LengthAt(Value));
            PlaceThumb();
        }
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        ArgumentNullException.ThrowIfNull(e);

        if (e.KeyModifiers == KeyModifiers.None && (e.Key switch
        {
            Key.Left or Key.Down => Length - 1,
            Key.Right or Key.Up => Length + 1,
            Key.PageDown => Length - _page,
            Key.PageUp => Length + _page,
            Key.Home => Least,
            Key.End => Most,
            _ => (int?)null,
        }) is { } length)
        {
            SetCurrentValue(LengthProperty, length);
            e.Handled = true;
            return;
        }

        base.OnKeyDown(e);
    }

    protected override AutomationPeer OnCreateAutomationPeer() => new Peer(this);

    private int Held(int length) => Math.Clamp(length, Least, Math.Max(Least, Most));

    private void PlaceThumb()
    {
        _placing = true;
        SetCurrentValue(ValueProperty, PlaceOf(Length));
        _placing = false;
    }

    private sealed class Peer : ControlAutomationPeer, IRangeValueProvider
    {
        private readonly LengthSlider _slider;

        internal Peer(LengthSlider slider)
            : base(slider)
        {
            _slider = slider;
            slider.PropertyChanged += (_, change) =>
            {
                if (change.Property == LengthProperty)
                {
                    RaisePropertyChangedEvent(RangeValuePatternIdentifiers.ValueProperty, (double)(int)change.OldValue!, (double)(int)change.NewValue!);
                }
            };
        }

        public bool IsReadOnly => false;

        public double Minimum => _slider.Least;

        public double Maximum => _slider.Most;

        public double Value => _slider.Length;

        public double LargeChange => _page;

        public double SmallChange => 1;

        public void SetValue(double value) => _slider.SetCurrentValue(LengthProperty, (int)Math.Round(value));

        protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.Slider;
    }
}
