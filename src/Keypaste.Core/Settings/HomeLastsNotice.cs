using Keypaste.Core.Approval;
using Keypaste.Core.Audit;
using Keypaste.Infrastructure;

namespace Keypaste.Core.Settings;

/// <summary>
/// The notice record in a home's <c>app.toml</c>, as a <c>[[agents]]</c> section holding <c>lasts_notice = 1</c>: this computer's, not a
/// rule, so it lives beside the app's preferences, which keep a section they do not know when they save, as keypaste 1.0.0's do.
/// </summary>
/// <param name="home"><c>KEYPASTE_HOME</c>, or null for the default home.</param>
public sealed class HomeLastsNotice(string? home) : ILastsNotice
{
    internal const string SectionName = "agents";
    internal const string ShownKey = "lasts_notice";

    private readonly string _path = KeypasteHome.SettingsPath(home);

    /// <inheritdoc/>
    /// <remarks>A file that cannot be read counts as told, so an unreadable file never repeats the notice on every prompt.</remarks>
    public bool Shown => !TryRead(out var text, out var document) || (text is not null && IsShown(document));

    /// <inheritdoc/>
    /// <remarks>Appends the section to what the file holds, and writes nothing to a file that cannot be read, so a hand edit is not lost.</remarks>
    public void MarkShown()
    {
        if (!TryRead(out var text, out var document) || (text is not null && IsShown(document)))
        {
            return;
        }

        var written = $"{text?.TrimEnd() ?? string.Empty}{(text is { Length: > 0 } ? "\n\n" : string.Empty)}[[{SectionName}]]\n{ShownKey} = 1\n";

        try
        {
            HomeFiles.Replace(_path, System.Text.Encoding.UTF8.GetBytes(written));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Told again next time is the cost of a file that cannot be written.
        }
    }

    private static bool IsShown(TomlDocument document) =>
        document.Tables.Any(table => string.Equals(table.Name, SectionName, StringComparison.Ordinal)
            && table.TryGet(ShownKey, out var pair) && pair.Value is { Kind: TomlValueKind.Number, Number: 1 });

    /// <summary>The file's text and sections; a null text for no file, which is not told.</summary>
    private bool TryRead(out string? text, out TomlDocument document)
    {
        text = null;
        document = TomlDocument.Empty;

        try
        {
            var bytes = File.ReadAllBytes(_path);
            return Toml.TryDecode(bytes, TomlLimits.Paths, out text, out _) && Toml.TryParse(text, TomlLimits.Paths, out document, out _);
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            text = null;
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }
}
