using System.Globalization;
using Keypaste.Core;

namespace Keypaste.Desktop.ViewModels.Security;

/// <summary>Character boundaries in the buffer itself, including a base and its accents or an emoji sequence.</summary>
internal static class SecretText
{
    internal static (int Start, int End) GraphemeAt(this SecretBuffer buffer, int index)
    {
        ArgumentNullException.ThrowIfNull(buffer);

        if (index < 0)
        {
            return (0, 0);
        }

        var text = buffer.Value;

        if (index >= text.Length)
        {
            return (text.Length, text.Length);
        }

        // A line feed ends a text element, so a long note needs only the current line scanned.
        var start = text[..index].LastIndexOf('\n') + 1;

        while (true)
        {
            var end = start + StringInfo.GetNextTextElementLength(text[start..]);

            if (index < end)
            {
                return (start, end);
            }

            start = end;
        }
    }

    internal static void RemoveAtSelection(this SecretBuffer buffer, int index, int selected = 0)
    {
        if (selected > 0)
        {
            buffer.RemoveRange(index, selected);
            return;
        }

        var (start, end) = buffer.GraphemeAt(index);
        buffer.RemoveRange(start, end - start);
    }
}
