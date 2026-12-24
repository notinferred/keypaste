using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Input;
using Avalonia.Media;
using Keypaste.Desktop.Platform;

namespace Keypaste.Desktop.Controls;

/// <summary>Writes a menu row's keys as <see cref="ShortcutText"/> does, and draws Return alone as the icon a button shows for it.</summary>
internal sealed class MenuKeys
{
    /// <summary>The keys the row's text says.</summary>
    public static readonly AttachedProperty<KeyGesture?> OfProperty =
        AvaloniaProperty.RegisterAttached<MenuKeys, TextBlock, KeyGesture?>("Of");

    static MenuKeys() => OfProperty.Changed.AddClassHandler<TextBlock>((text, change) => Write(text, change.GetNewValue<KeyGesture?>()));

    private MenuKeys()
    {
    }

    public static KeyGesture? GetOf(TextBlock text) => text.GetValue(OfProperty);

    public static void SetOf(TextBlock text, KeyGesture? value) => text.SetValue(OfProperty, value);

    private static void Write(TextBlock text, KeyGesture? keys)
    {
        // Setting the text empties the inlines, so it goes first.
        if (keys is { Key: Key.Enter, KeyModifiers: KeyModifiers.None })
        {
            text.Text = null;
            text.Inlines = [new InlineUIContainer(new KpIcon { Icon = ShortcutText.ReturnIcon, [!KpIcon.SizeProperty] = text[!TextBlock.FontSizeProperty] }) { BaselineAlignment = BaselineAlignment.Center }];
        }
        else
        {
            text.Inlines = null;
            text.Text = ShortcutText.Menu(keys);
        }
    }
}
