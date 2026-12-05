using Keypaste.Core.Approval;

namespace Keypaste.Core;

/// <summary>A stage formatted as <c>.env</c> text for the clipboard, or why it was not.</summary>
/// <remarks>The caller owns <see cref="Text"/> and disposes this as soon as the text is on the clipboard.</remarks>
public sealed class EnvDotEnvCopy : IDisposable
{
    private EnvDotEnvCopy(EnvOutcome outcome, SecretBuffer? text, int count, IReadOnlyList<DotEnvWriteNote> notes, string? refusal)
    {
        Outcome = outcome;
        Text = text;
        Count = count;
        Notes = notes;
        Refusal = refusal;
    }

    /// <summary>Whether the stage is there: <see cref="EnvOutcome.Resolved"/>, or why there is nothing to copy.</summary>
    public EnvOutcome Outcome { get; }

    /// <summary>The <c>.env</c> text, LF line endings and <see cref="DotEnvWriter.Header"/> first; null when refused.</summary>
    public SecretBuffer? Text { get; }

    /// <summary>How many variables the text holds.</summary>
    public int Count { get; }

    /// <summary>Values whose written form not every reader takes the same way.</summary>
    public IReadOnlyList<DotEnvWriteNote> Notes { get; }

    /// <summary>Why nothing was copied, naming each variable and its item and never a value; null when <see cref="Text"/> holds the stage.</summary>
    public string? Refusal { get; }

    /// <summary>Each item a value in <see cref="Text"/> came from, once, for counting the copy as a use of each; empty when refused.</summary>
    public IReadOnlyList<EntryName> Items { get; private init; } = [];

    /// <summary>Whether a copy must be confirmed first: the stage is protected by name, or one of its items by a tag (<see cref="EnvProfileNames.RequiresLiveApproval"/>).</summary>
    /// <param name="vault">The open vault.</param>
    /// <param name="project">The project.</param>
    /// <param name="stage">The stage.</param>
    /// <returns><see langword="true"/> when the person is asked before the values leave.</returns>
    /// <exception cref="ObjectDisposedException">The vault has been disposed.</exception>
    public static bool AsksFirst(Vault vault, string project, string stage)
    {
        ArgumentNullException.ThrowIfNull(vault);
        ArgumentNullException.ThrowIfNull(project);
        ArgumentNullException.ThrowIfNull(stage);

        return EnvProfileNames.IsProtected(stage)
            || EnvResolution.Members(vault.ReadEnvSnapshot(), project, stage, out _).Any(member => EnvResolution.RequiresLiveApproval(member.Entry));
    }

    /// <summary>
    /// Formats every variable of a stage as a <c>.env</c>, each value filled in as it leaves keypaste, all or nothing, as
    /// <c>project export --dotenv</c> writes it.
    /// </summary>
    /// <param name="vault">The open vault.</param>
    /// <param name="project">The project.</param>
    /// <param name="stage">The stage.</param>
    /// <param name="clock">What expiry is judged against.</param>
    /// <returns>The text, or why there is none.</returns>
    /// <remarks>
    /// Refused whole when a variable's item has expired, a value holds a placeholder keypaste cannot fill in, a key is on two
    /// items, or a field is named like a standard one: a copy missing a variable reads like a decision somebody made.
    /// Asking first for a protected stage (<see cref="AsksFirst"/>) is the caller's, before this is called.
    /// </remarks>
    /// <exception cref="ObjectDisposedException">The vault has been disposed.</exception>
    public static EnvDotEnvCopy Format(Vault vault, string project, string stage, TimeProvider clock)
    {
        ArgumentNullException.ThrowIfNull(vault);
        ArgumentNullException.ThrowIfNull(project);
        ArgumentNullException.ThrowIfNull(stage);
        ArgumentNullException.ThrowIfNull(clock);

        var listing = EnvResolution.ListFilled(vault, project, stage, clock, out var unusable);

        if (listing.Outcome != EnvOutcome.Resolved)
        {
            return Refused(listing.Outcome, listing.Outcome == EnvOutcome.NoProject ? $"there is no project '{project}'" : $"'{project}' has no '{stage}' stage");
        }

        if (EnvReferenceExport.RepeatedKey(listing) is { } repeated)
        {
            return Refused(listing.Outcome, repeated);
        }

        if (listing.Sources.FirstOrDefault(EnvResolution.IsNamedLikeStandard) is { } named)
        {
            return Refused(
                listing.Outcome,
                $"{EntryNameSanitizer.Sanitize(named.Key).Text} is a custom field named like a standard one, which keypaste never releases ({ApprovalPrompt.Shown(named.Entry)})");
        }

        if (unusable.Count > 0)
        {
            return Refused(listing.Outcome, string.Join("; ", unusable.Select(problem => $"{EntryNameSanitizer.Sanitize(problem.Key).Text} {problem.Reason}")));
        }

        if (!DotEnvWriter.TryFormat(listing.Variables, out var file, out var error))
        {
            return Refused(listing.Outcome, $"'{project}/{stage}' {error}");
        }

        var text = new SecretBuffer();
        text.Append(file.Text);
        return new EnvDotEnvCopy(listing.Outcome, text, listing.Variables.Count, file.Notes, null) { Items = [.. listing.Sources.Select(source => source.Entry).Distinct()] };
    }

    /// <inheritdoc/>
    public void Dispose() => Text?.Dispose();

    private static EnvDotEnvCopy Refused(EnvOutcome outcome, string refusal) => new(outcome, null, 0, [], refusal);
}
