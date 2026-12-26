using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Input;
using Avalonia.Media;
using Keypaste.Desktop.Platform;

namespace Keypaste.Desktop.Controls;

/// <summary>What a menu row says at its end: its keys, or a choice's own words such as a count. Writes the keys as <see cref="ShortcutText"/> does, and draws Return alone, and a Mac's ⌫, as the library's icons.</summary>
internal sealed class MenuKeys
{
    /// <summary>The keys the row's text says.</summary>
    public static readonly AttachedProperty<KeyGesture?> OfProperty =
        AvaloniaProperty.RegisterAttached<MenuKeys, TextBlock, KeyGesture?>("Of");

    /// <summary>The words a choice ends in, in its keys' place.</summary>
    public static readonly AttachedProperty<string?> DetailProperty =
        AvaloniaProperty.RegisterAttached<MenuKeys, TextBlock, string?>("Detail");

    static MenuKeys()
    {
        OfProperty.Changed.AddClassHandler<TextBlock>((text, change) => Write(text, change.GetNewValue<KeyGesture?>()));
        DetailProperty.Changed.AddClassHandler<TextBlock>((text, change) => text.Text = change.GetNewValue<string?>());
    }

    private MenuKeys()
    {
    }

    public static KeyGesture? GetOf(TextBlock text) => text.GetValue(OfProperty);

    public static void SetOf(TextBlock text, KeyGesture? value) => text.SetValue(OfProperty, value);

    public static string? GetDetail(TextBlock text) => text.GetValue(DetailProperty);

    public static void SetDetail(TextBlock text, string? value) => text.SetValue(DetailProperty, value);

    private static void Write(TextBlock text, KeyGesture? keys)
    {
        text.Classes.Set("mac-keys", keys is not null && DrawnSystem.IsMac);

        // Setting the text empties the inlines, so it goes first.
        if (ShortcutText.MenuIcon(keys) is { } drawn)
        {
            text.Text = null;
            text.Inlines = [new Run(drawn.Marks), new InlineUIContainer(new KpIcon { Icon = drawn.Icon, [!KpIcon.SizeProperty] = text[!TextBlock.FontSizeProperty] }) { BaselineAlignment = BaselineAlignment.Center }];
        }
        else
        {
            text.Inlines = null;
            text.Text = ShortcutText.Menu(keys);
        }
    }
}
