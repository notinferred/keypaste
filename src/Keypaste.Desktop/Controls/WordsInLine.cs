using Avalonia;
using Avalonia.Controls;
using Avalonia.Data.Converters;

namespace Keypaste.Desktop.Controls;

/// <summary>
/// The edges at which a button's words line up with the text above and below it. There its face, what its fill, outline and press cover,
/// reaches past the button's own box by the button's padding, so the words keep the column and the face has its whole padding around them.
/// </summary>
internal sealed class WordsInLine : AvaloniaObject
{
    public static readonly AttachedProperty<LineEdge> AtProperty =
        AvaloniaProperty.RegisterAttached<WordsInLine, Button, LineEdge>("At");

    private WordsInLine()
    {
    }

    /// <summary>The face's margin where the words line up at their start, from the button's padding.</summary>
    public static IValueConverter PastTheStart { get; } = new FuncValueConverter<Thickness, Thickness>(padding => new Thickness(-padding.Left, 0, 0, 0));

    /// <summary>The face's margin where the words line up at both ends, from the button's padding.</summary>
    public static IValueConverter PastBothEnds { get; } = new FuncValueConverter<Thickness, Thickness>(padding => new Thickness(-padding.Left, 0, -padding.Right, 0));

    public static LineEdge GetAt(Button button) => button.GetValue(AtProperty);

    public static void SetAt(Button button, LineEdge value) => button.SetValue(AtProperty, value);
}

/// <summary>Where a button's words line up with the text around it.</summary>
internal enum LineEdge
{
    /// <summary>Nowhere: the button's face starts and ends with its box.</summary>
    None,

    Start,
    Both,
}
