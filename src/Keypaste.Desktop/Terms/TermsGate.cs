using Keypaste.Core.Terms;
using Keypaste.Desktop.Preferences;

namespace Keypaste.Desktop.Terms;

/// <summary>
/// Asks for the terms of use the first time something needs keypaste's online services, and records the one agreement in
/// <c>app.toml</c>, where the CLI's <c>keypaste account login</c> and <c>keypaste share</c> read and record it too.
/// </summary>
/// <remarks>Nothing at launch asks: a local vault needs no service, so the terms wait until one is used.</remarks>
internal sealed class TermsGate
{
    /// <summary>Shows the agreement and completes once it closes.</summary>
    /// <param name="terms">The terms asked for.</param>
    /// <param name="agreement">The line under the heading: what agreeing accepts and what it goes on to do.</param>
    /// <param name="agree">Records the agreement; called only when the person agrees.</param>
    /// <returns>Whether the person agreed; false when nobody could be asked.</returns>
    internal delegate Task<bool> AskAgreement(TermsOfUse terms, string agreement, Action agree);

    private readonly DesktopPreferences _preferences;

    /// <param name="preferences">The <c>app.toml</c> the app runs from.</param>
    /// <param name="terms">The terms asked for; the carried terms unless a test gives others.</param>
    internal TermsGate(DesktopPreferences preferences, TermsOfUse? terms = null)
    {
        ArgumentNullException.ThrowIfNull(preferences);

        _preferences = preferences;
        Terms = terms ?? TermsOfUse.Carried;
    }

    internal TermsOfUse Terms { get; }

    /// <summary>Asks for the agreement; the app sets it to its window over the main one.</summary>
    internal AskAgreement? Ask { get; set; }

    /// <summary>Whether the terms are agreed to, here or by the CLI since this app read <c>app.toml</c>.</summary>
    internal bool HasAgreed => Terms.AreAgreedIn(_preferences.Current) || Terms.AreAgreedIn(_preferences.ReadAgreement());

    /// <summary>Asks for the terms unless they are agreed to.</summary>
    /// <param name="agreement">The line under the heading: what agreeing accepts and what it goes on to do.</param>
    /// <returns>Whether they are agreed to, before or now; false when nobody can be asked.</returns>
    internal async Task<bool> AgreedFirstAsync(string agreement)
    {
        // In Offline mode nothing is sent, so what asked goes on to say so rather than asking for terms first.
        if (HasAgreed || _preferences.Internet.IsOffline)
        {
            return true;
        }

        if (Ask is not { } ask)
        {
            return false;
        }

        // A file that cannot take the agreement still holds it for this run, as Record keeps it in this copy either way.
        return await ask(Terms, agreement, () => _preferences.Record(Terms.AgreedIn)).ConfigureAwait(true);
    }
}
