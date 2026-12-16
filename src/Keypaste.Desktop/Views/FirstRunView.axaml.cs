using Avalonia;
using Avalonia.Controls;
using Avalonia.Markup.Xaml;
using Avalonia.Threading;
using Keypaste.Core.Terms;

namespace Keypaste.Desktop.Views;

/// <summary>First run's own steps; the terms step's link opens the terms of use over the window, to read and never to agree to.</summary>
internal sealed partial class FirstRunView : UserControl
{
    private TermsWindow? _terms;

    public FirstRunView()
    {
        AvaloniaXamlLoader.Load(this);
        var link = this.FindControl<Button>("ReadTerms")!;
        link.Click += (_, _) => OpenTerms(link);
    }

    private void OpenTerms(Button link)
    {
        if (_terms is not null || TopLevel.GetTopLevel(this) is not Window owner)
        {
            return;
        }

        _terms = new TermsWindow { DataContext = TermsOfUse.Carried };
        _terms.Closed += (_, _) =>
        {
            _terms = null;
            Dispatcher.UIThread.Post(() => link.Focus(), DispatcherPriority.Background);
        };
        _ = _terms.ShowDialog(owner);
    }

    // A vault opening replaces this screen, and the terms' window must not stand over what comes next.
    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        _terms?.Close();
    }
}
