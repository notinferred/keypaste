using Keypaste.Core.Terms;
using Keypaste.Desktop.Resources;

namespace Keypaste.Desktop.ViewModels.Sheets;

/// <summary>
/// The terms of use, asked the first time something needs keypaste's online services: signing in, making a share link or
/// turning crash reports on. Agree accepts them and goes on with what asked; Cancel leaves everything as it was.
/// </summary>
internal sealed class TermsAgreementViewModel
{
    /// <param name="terms">The terms the link opens.</param>
    /// <param name="agreement">The one line under the heading: what agreeing accepts and what it goes on to do.</param>
    /// <param name="agree">Records the agreement.</param>
    internal TermsAgreementViewModel(TermsOfUse terms, string agreement, Action agree)
    {
        ArgumentNullException.ThrowIfNull(terms);
        ArgumentNullException.ThrowIfNull(agreement);
        ArgumentNullException.ThrowIfNull(agree);

        Terms = terms;
        Agreement = agreement;
        Opening = $"{Strings.TermsOfUse}. {agreement}";
        AgreeCommand = new RelayCommand(() =>
        {
            Agreed = true;
            agree();
        });
    }

    /// <summary>The terms of use.</summary>
    internal TermsOfUse Terms { get; }

    /// <summary>The one line under the heading: what agreeing accepts and what it goes on to do.</summary>
    internal string Agreement { get; }

    /// <summary>What a screen reader hears as the window opens.</summary>
    internal string Opening { get; }

    /// <summary>Whether Agree was pressed.</summary>
    internal bool Agreed { get; private set; }

    /// <summary>Accepts the terms.</summary>
    internal RelayCommand AgreeCommand { get; }
}
