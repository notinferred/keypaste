using Avalonia.Controls;

namespace Keypaste.Desktop.Controls;

/// <summary>
/// DESIGN's tag: a short word or name on the control fill, such as an item's tag or a stage's "protected"; <c>ok</c>, <c>warn</c>, <c>danger</c>
/// and <c>agent</c> give it a tone. <c>mono</c> sets a machine name in the monospace. <c>outline</c> uses a ring, including on a warning.
/// <c>item-tag</c> uses the item’s text size; <c>removable</c> leaves room for the × beside its words. <c>guessed</c> marks a field type the person has yet to confirm.
/// </summary>
/// <remarks>Its look is its ControlTheme in Theme/Parts/Parts.axaml.</remarks>
internal sealed class TagChip : ContentControl;
