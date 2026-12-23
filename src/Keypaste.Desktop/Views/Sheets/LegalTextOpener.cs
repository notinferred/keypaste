using Avalonia.Controls;
using Avalonia.Threading;
using Keypaste.Desktop.Terms;

namespace Keypaste.Desktop.Views.Sheets;

/// <summary>Opens a screen's legal texts over its window, one at a time, giving the keyboard back to what opened one.</summary>
internal sealed class LegalTextOpener
{
    private LegalTextWindow? _open;

    internal void Open(Control from, LegalText text)
    {
        if (_open is not null || TopLevel.GetTopLevel(from) is not Window owner)
        {
            return;
        }

        _open = new LegalTextWindow { DataContext = text };
        _open.Closed += (_, _) =>
        {
            _open = null;
            Dispatcher.UIThread.Post(() => from.Focus(), DispatcherPriority.Background);
        };
        _ = _open.ShowDialog(owner);
    }

    /// <summary>For a screen that leaves the window, as a lock makes it: a modal text must not stand over what comes next.</summary>
    internal void Close() => _open?.Close();
}
