namespace Keypaste.Desktop.ViewModels.Projects;

/// <summary>One line of a review as it stays on the screen while a choice changes what it says, so the keyboard stays where the choice was made.</summary>
internal sealed partial class EnvReviewLine(EnvPastePreviewRow row) : ObservableObject
{
    [ObservableProperty]
    internal partial EnvPastePreviewRow Row { get; private set; } = row;

    /// <summary>The lines showing <paramref name="rows"/>: <paramref name="held"/> brought up to date when they show the same names, new ones otherwise.</summary>
    internal static IReadOnlyList<EnvReviewLine> Showing(IReadOnlyList<EnvPastePreviewRow> rows, IReadOnlyList<EnvReviewLine> held)
    {
        if (!rows.Select(row => row.Key).SequenceEqual(held.Select(line => line.Row.Key), StringComparer.Ordinal))
        {
            return [.. rows.Select(row => new EnvReviewLine(row))];
        }

        for (var at = 0; at < rows.Count; at++)
        {
            held[at].Row = rows[at];
        }

        return held;
    }
}
