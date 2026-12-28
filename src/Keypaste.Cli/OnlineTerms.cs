using Keypaste.Core.Home;
using Keypaste.Core.Online;
using Keypaste.Core.Settings;
using Keypaste.Core.Terms;

namespace Keypaste.Cli;

/// <summary>
/// The terms of use for keypaste's online services, agreed to once for a keypaste home before <c>keypaste account login</c> or a
/// share link on keypaste.com: the one agreement the desktop app asks for too, kept as the terms' version in <c>app.toml</c>.
/// </summary>
internal static class OnlineTerms
{
    /// <summary>What a command says when the person answered no to the terms, a refusal that exits <see cref="ExitCode.Refused"/>.</summary>
    internal const string Declined = "the terms of use were not agreed to, so nothing was sent";

    /// <summary>What a command says when it can't tell whether Offline mode is on.</summary>
    internal const string Unread = "app.toml can't be read, and it may say Offline mode is on, so nothing was sent; `keypaste doctor` says what is wrong with it";

    /// <summary>The exit code for a refusal <see cref="Refusal"/> or <see cref="Offline"/> gave: the person's no, their Offline mode, or a usage error.</summary>
    internal static int ExitOf(string refusal) => refusal is Declined or InternetAccess.OfflineMessage ? ExitCode.Refused : ExitCode.UsageError;

    /// <summary>Why nothing may be sent at all, said before anything is asked for; null while Offline mode is off.</summary>
    internal static string? Offline(CliContext context) =>
        !AppSettings.TryLoad(KeypasteHome.SettingsPath(context.Environment.Get(KeypasteHome.EnvironmentVariable)), out var settings) ? Unread
        : settings.OfflineMode ? InternetAccess.OfflineMessage
        : null;

    /// <summary>Asks for the terms in a terminal unless <c>app.toml</c> records them agreed to, and records a yes.</summary>
    /// <returns>Why nothing may be sent, or null once they are agreed to.</returns>
    internal static string? Refusal(CliContext context)
    {
        var path = KeypasteHome.SettingsPath(context.Environment.Get(KeypasteHome.EnvironmentVariable));
        if (Offline(context) is { } offline)
        {
            return offline;
        }

        var settings = AppSettings.Load(path);
        var terms = TermsOfUse.Carried;

        if (terms.AreAgreedIn(settings))
        {
            return null;
        }

        // Agreeing is the person's act, so a piped run, which an agent or a script may be making, cannot answer for them.
        if (!context.Prompt.IsInteractive)
        {
            context.Stderr.WriteLine($"  keypaste's online services have terms of use, version {terms.Version}: {TermsOfUse.Address}");
            return "agree to the terms of use first, in a terminal or in the keypaste app";
        }

        context.Stderr.WriteLine($"  {terms.Title}");
        context.Stderr.WriteLine($"  {terms.Status}: {TermsOfUse.Address}");
        foreach (var (text, isHeading) in terms.Body())
        {
            context.Stderr.WriteLine(isHeading ? $"  {text}" : $"    {text}");
        }

        if (!EditLines.Confirmed(context.Prompt.ReadLine("Agree to them? [y/N] ")))
        {
            return Declined;
        }

        // Where the file can't be written, the agreement holds for this command only.
        if (!AppSettings.Save(path, terms.AgreedIn(settings)))
        {
            context.Stderr.WriteLine("  agreed for this command; keypaste could not keep it in app.toml, so it asks again next time");
        }

        return null;
    }
}
