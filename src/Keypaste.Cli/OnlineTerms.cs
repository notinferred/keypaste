using Keypaste.Core.Audit;
using Keypaste.Core.Settings;
using Keypaste.Core.Terms;

namespace Keypaste.Cli;

/// <summary>
/// The terms of use for keypaste's online services, agreed to once for a keypaste home before <c>keypaste account login</c> or a
/// share link on keypaste.com: the one agreement the desktop app asks for too, kept as the terms' version in <c>app.toml</c>.
/// </summary>
internal static class OnlineTerms
{
    /// <summary>What a command says when the person answered no to the terms, a refusal that exits <see cref="CliApp.ExitRefused"/>.</summary>
    internal const string Declined = "the terms of use were not agreed to, so nothing was sent";

    /// <summary>The exit code for a refusal <see cref="Refusal"/> gave: the person's no, or a usage error.</summary>
    internal static int ExitOf(string refusal) => refusal == Declined ? CliApp.ExitRefused : CliApp.ExitUsageError;

    /// <summary>Where the terms are published.</summary>
    internal const string Address = "https://keypaste.com/terms";

    /// <summary>Asks for the terms in a terminal unless <c>app.toml</c> records them agreed to, and records a yes.</summary>
    /// <returns>Why nothing may be sent, or null once they are agreed to.</returns>
    internal static string? Refusal(CliContext context)
    {
        var path = KeypasteHome.SettingsPath(context.Environment.Get(KeypasteHome.EnvironmentVariable));
        var readable = AppSettings.TryLoad(path, out var settings);
        var terms = TermsOfUse.Carried;

        if (terms.AreAgreedIn(settings))
        {
            return null;
        }

        context.Stderr.WriteLine($"  keypaste's online services have terms of use, version {terms.Version}: {Address}");

        // Agreeing is the person's act, so a piped run, which an agent or a script may be making, cannot answer for them.
        if (!context.Prompt.IsInteractive)
        {
            return "agree to the terms of use first, in a terminal or in the keypaste app";
        }

        if (!EditLines.Confirmed(context.Prompt.ReadLine("Agree to them? [y/N] ")))
        {
            return Declined;
        }

        // A file that does not read is left for whoever is editing it, so the agreement then holds for this command only.
        if (!readable || !AppSettings.Save(path, terms.AgreedIn(settings)))
        {
            context.Stderr.WriteLine("  agreed for this command; keypaste could not keep it in app.toml, so it asks again next time");
        }

        return null;
    }
}
