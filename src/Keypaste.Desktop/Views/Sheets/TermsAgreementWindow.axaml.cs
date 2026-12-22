using Avalonia.Controls;
using Avalonia.Markup.Xaml;
using Keypaste.Desktop.ViewModels.Sheets;

namespace Keypaste.Desktop.Views.Sheets;

/// <summary>Asks for the terms of use the first time something needs keypaste's online services; Cancel, Escape or Agree closes it, and only Agree agrees.</summary>
internal sealed partial class TermsAgreementWindow : SheetWindow
{
    public TermsAgreementWindow()
    {
        AvaloniaXamlLoader.Load(this);
        FrameSheet();
        this.FindControl<Button>("Deny")!.Click += (_, _) => Close();
        // Agreed before the window closes, since whoever awaits the window reads the answer as it closes.
        this.FindControl<Button>("Agree")!.Click += (_, _) =>
        {
            (DataContext as TermsAgreementViewModel)?.AgreeCommand.Execute(null);
            Close();
        };
    }
}
