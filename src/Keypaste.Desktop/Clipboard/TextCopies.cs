using Avalonia.Controls;
using Avalonia.Interactivity;

namespace Keypaste.Desktop.Clipboard;

/// <summary>
/// Copies and cuts of selected text go through <see cref="AvaloniaClipboard"/>, which knows a copy Windows refused. Avalonia names its own refused
/// copy as the newest, and a secret still on the clipboard would then look like somebody else's.
/// </summary>
/// <remarks>
/// Listened for at the window, so a control that copies its selection some other way has already answered. Avalonia raises both events only
/// where it was about to copy, so a masked box still copies nothing.
/// </remarks>
internal static class TextCopies
{
    private static bool _installed;

    /// <summary>Starts answering for every text box and selectable text, once for the app's life.</summary>
    internal static void Install()
    {
        if (!_installed)
        {
            _installed = true;
            TextBox.CopyingToClipboardEvent.AddClassHandler<TopLevel>(OnCopying);
            TextBox.CuttingToClipboardEvent.AddClassHandler<TopLevel>(OnCutting);
            SelectableTextBlock.CopyingToClipboardEvent.AddClassHandler<TopLevel>(OnCopying);
        }
    }

    private static void OnCopying(TopLevel window, RoutedEventArgs e)
    {
        if ((e.Source as TextBox)?.SelectedText is { Length: > 0 } typed)
        {
            e.Handled = true;
            _ = new AvaloniaClipboard(window).TrySetPlainAsync(typed);
        }
        else if ((e.Source as SelectableTextBlock)?.SelectedText is { Length: > 0 } shown)
        {
            e.Handled = true;
            _ = new AvaloniaClipboard(window).TrySetPlainAsync(shown);
        }
    }

    private static void OnCutting(TopLevel window, RoutedEventArgs e)
    {
        if (e.Source is TextBox { SelectedText.Length: > 0 } box)
        {
            e.Handled = true;
            _ = CutAsync(box, new AvaloniaClipboard(window));
        }
    }

    /// <summary>Copies a box's selection and removes it. It stays where the clipboard refused it, or where the text or the selection changed while the copy waited.</summary>
    internal static async Task CutAsync(TextBox box, IAppClipboard clipboard)
    {
        var copied = (box.Text, box.SelectionStart, box.SelectionEnd);

        if (await clipboard.TrySetPlainAsync(box.SelectedText).ConfigureAwait(true) && copied == (box.Text, box.SelectionStart, box.SelectionEnd))
        {
            box.SelectedText = string.Empty;
        }
    }
}
