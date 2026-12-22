using Avalonia.Data.Converters;
using Avalonia.Input;
using Keypaste.Desktop.Platform;

namespace Keypaste.Desktop.Controls;

/// <summary>Writes a menu row's keys as <see cref="ShortcutText"/> does.</summary>
internal static class MenuKeys
{
    public static readonly FuncValueConverter<KeyGesture?, string> Converter = new(ShortcutText.Menu);
}
