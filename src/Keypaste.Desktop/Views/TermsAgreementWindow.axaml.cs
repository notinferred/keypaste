using Avalonia.Controls;
using Avalonia.Markup.Xaml;
using Keypaste.Desktop.ViewModels;
using Keypaste.Desktop.Views.Cards;

namespace Keypaste.Desktop.Views;

/// <summary>Asks for the terms of use the first time something needs keypaste's online services; Cancel, Escape or Agree closes it, and only Agree agrees.</summary>
internal sealed partial class TermsAgreementWindow : PromptWindow
{
    public TermsAgreementWindow()
    {
        AvaloniaXamlLoader.Load(this);
        FrameCard();
        this.FindControl<Button>("Deny")!.Click += (_, _) => Close();
        // Agreed before the window closes, since whoever awaits the window reads the answer as it closes.
        this.FindControl<Button>("Agree")!.Click += (_, _) =>
        {
            (DataContext as TermsAgreementViewModel)?.AgreeCommand.Execute(null);
            Close();
        };
    }
}
