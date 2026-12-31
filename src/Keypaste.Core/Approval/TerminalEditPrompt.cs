using Keypaste.Core.Editing;
using Keypaste.Messages.Requests;

namespace Keypaste.Core.Approval;

/// <summary>
/// What a person is shown before a terminal's edit is saved in the vault: the command, the item and
/// what changes, by name only, already sanitized.
/// </summary>
/// <remarks>
/// It has no member for a value, a default button or a layout (THREATS.md T-2). Its changes name a
/// username or website a <c>set</c> writes, which are not secrets, and no other value (T-43). A terminal command can
/// be typed by any program the person runs, an agent with a shell included, so the prompt says where
/// the request came from as a claim and never that the person asked.
/// </remarks>
public sealed record TerminalEditPrompt
{
    /// <summary>The command, as a person types it.</summary>
    public required string Command { get; init; }

    /// <summary>The item, or the environment, sanitized.</summary>
    public required string Item { get; init; }

    /// <summary>What changes, in keypaste's own words, holding no secret value.</summary>
    public required IReadOnlyList<string> Changes { get; init; }

    /// <summary>Where the request came from, as the prompt says it: a terminal, which never proves the person asked.</summary>
    public string OriginText { get; init; } = "asked from a terminal; any program you run could have typed it";

    /// <summary>Whether allowing erases an item for good, because the vault has no recycle bin.</summary>
    public bool DeletesForGood { get; init; }

    /// <summary>Whether nothing would change, so allowing only lets the terminal be told why.</summary>
    public bool OnlyTells { get; init; }

    /// <summary>The prompt for one edit, from the preview the holder checked it into.</summary>
    /// <param name="edit">The edit.</param>
    /// <param name="preview">What it would do.</param>
    /// <returns>A prompt safe for any channel to render.</returns>
    public static TerminalEditPrompt For(TerminalEdit edit, EditPreview preview)
    {
        ArgumentNullException.ThrowIfNull(edit);
        ArgumentNullException.ThrowIfNull(preview);

        return new TerminalEditPrompt
        {
            Command = $"keypaste {edit.Verb}",
            Item = preview.Item,
            Changes = preview.Changes,
            DeletesForGood = preview.Action == EditAction.Remove && !preview.Recycles,
        };
    }

    /// <summary>The prompt for one edit as the holder checked it: what it would change, or why nothing can, which a terminal is told only if the person allows it.</summary>
    /// <param name="edit">The edit.</param>
    /// <param name="check">What the check found.</param>
    /// <returns>A prompt safe for any channel to render.</returns>
    public static TerminalEditPrompt For(TerminalEdit edit, EditCheck check)
    {
        ArgumentNullException.ThrowIfNull(edit);
        ArgumentNullException.ThrowIfNull(check);

        if (check.Preview is { } preview)
        {
            return For(edit, preview);
        }

        IReadOnlyList<string> found = check.Refusal is { } refused && WholeNames.Refusal(refused) is var refusal
            ? [$"{(refusal.Kind == EditRefusalKind.NotFound ? "Not found" : "This can't be done")}: {Sentence(refusal.Reason)}", .. refusal.Then]
            : check.AlreadySo;

        return new TerminalEditPrompt
        {
            Command = $"keypaste {edit.Verb}",
            Item = WholeNames.Path(edit.Subject),
            Changes = [.. found, "Nothing changes. Deny tells it nothing."],
            OnlyTells = true,
        };
    }

    private static string Sentence(string reason) => reason[^1] is '.' or ':' or '…' ? reason : $"{reason}.";
}
