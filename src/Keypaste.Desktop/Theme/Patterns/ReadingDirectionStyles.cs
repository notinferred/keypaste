using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Media;
using Avalonia.Styling;
using Keypaste.Desktop.Controls;
using Keypaste.Desktop.Globalization;
using Keypaste.Desktop.Views.Cards;

namespace Keypaste.Desktop.Theme.Patterns;

/// <summary>The styles that lay the app out right to left, applied when <see cref="ReadingDirection"/> says the app reads that way.</summary>
internal static class ReadingDirectionStyles
{
    /// <summary>
    /// What runs the app right to left once such a translation exists: every window mirrors, and each line of text, typed or not, keeps left to right inside its mirrored place, right-aligned, since the words are English and "24 hours" under a right-to-left paragraph reads "hours 24". A prompt window and what holds machine text stay as they are in English.
    /// </summary>
    /// <remarks>Goes first among the app's styles when <see cref="ReadingDirection"/> says right to left, so a class that aligns its text still does. A translation into a right-to-left language drops the text's half of this.</remarks>
    internal static Styles RightToLeftWindows() =>
    [
        new Style(selector => selector.Is<Window>())
        {
            Setters = { new Setter(Visual.FlowDirectionProperty, FlowDirection.RightToLeft) },
        },
        new Style(selector => selector.Is<TextBlock>())
        {
            Setters =
            {
                new Setter(Visual.FlowDirectionProperty, FlowDirection.LeftToRight),
                new Setter(TextBlock.TextAlignmentProperty, TextAlignment.Right),
            },
        },
        new Style(selector => selector.Is<TextBox>())
        {
            Setters = { new Setter(TextBox.TextAlignmentProperty, TextAlignment.Right) },
        },
        new Style(selector => selector.Is<TextBox>().Template().Is<TextPresenter>())
        {
            Setters = { new Setter(Visual.FlowDirectionProperty, FlowDirection.LeftToRight) },
        },
        KeepsItsStart(selector => selector.OfType<Window>().Class(PromptWindow.Class).Descendant()),
        KeepsItsStart(selector => selector.Is<MaskedInput>().Descendant()),
        KeepsItsStart(selector => selector.Is<TextBox>().Class("mono").Template()),
        KeepsItsStart(selector => selector.Is<AutoCompleteBox>().Class("mono").Descendant()),
        new Style(selector => selector.Is<TextBox>().Class("mono"))
        {
            Setters = { new Setter(TextBox.TextAlignmentProperty, TextAlignment.Start) },
        },
    ];

    private static Styles KeepsItsStart(Func<Selector?, Selector> within) =>
    [
        new Style(selector => within(selector).Is<TextBlock>())
        {
            Setters = { new Setter(TextBlock.TextAlignmentProperty, TextAlignment.Start) },
        },
        new Style(selector => within(selector).Is<TextBox>())
        {
            Setters = { new Setter(TextBox.TextAlignmentProperty, TextAlignment.Start) },
        },
    ];
}
