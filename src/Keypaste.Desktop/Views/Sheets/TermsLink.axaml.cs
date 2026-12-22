using Avalonia;
using Avalonia.Controls;
using Avalonia.Markup.Xaml;
using Avalonia.Threading;
using Keypaste.Core.Terms;
using Keypaste.Desktop.Platform;

namespace Keypaste.Desktop.Views.Sheets;

/// <summary>"Read the terms · Source code": opens the terms in its <see cref="TermsOfUse"/> data context in a small window over this one, having the keyboard back when it closes, or the app's source in the browser.</summary>
internal sealed partial class TermsLink : UserControl
{
    /// <summary>keypaste's source code, which this link and the app's Help menu open.</summary>
    internal const string SourceAddress = "https://github.com/notinferred/keypaste";

    private TermsWindow? _open;

    public TermsLink()
    {
        AvaloniaXamlLoader.Load(this);
        var link = this.FindControl<Button>("OpenTerms")!;
        link.Click += (_, _) => Open(link);
        this.FindControl<Button>("OpenSourceCode")!.Click += (_, _) => OpenSource();
    }

    private void OpenSource()
    {
        if (TopLevel.GetTopLevel(this) is { } top)
        {
            _ = new PlatformWebLauncher(top).OpenAsync(new Uri(SourceAddress));
        }
    }

    private void Open(Button link)
    {
        if (_open is not null || DataContext is not TermsOfUse || TopLevel.GetTopLevel(this) is not Window owner)
        {
            return;
        }

        _open = new TermsWindow { DataContext = DataContext };
        _open.Closed += (_, _) =>
        {
            _open = null;
            Dispatcher.UIThread.Post(() => link.Focus(), DispatcherPriority.Background);
        };
        _ = _open.ShowDialog(owner);
    }

    // A lock replaces the screen this link is on, and the modal window must not stand over the unlock screen.
    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        _open?.Close();
    }
}
