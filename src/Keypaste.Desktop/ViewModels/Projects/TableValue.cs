using System.Globalization;
using Keypaste.Desktop.Presentation;
using Keypaste.Desktop.Resources;

namespace Keypaste.Desktop.ViewModels.Projects;

/// <summary>A value as a list beside the table shows it: its first line, or dots for a secret not revealed, and how many lines follow.</summary>
/// <param name="Text">What shows.</param>
/// <param name="MoreLines">How many lines follow.</param>
/// <param name="IsMasked">Whether the text is dots.</param>
/// <param name="IsMissing">Whether there is no value.</param>
/// <param name="IsShownSecret">Whether the text is a secret that is revealed, which is drawn and never told to a screen reader.</param>
internal sealed record TableValue(string Text, int MoreLines, bool IsMasked, bool IsMissing, bool IsShownSecret = false) : IRevealSource
{
    internal static TableValue Missing { get; } = new(Strings.ValueMissing, 0, false, true);

    /// <summary>A key that one side of a comparison doesn't have.</summary>
    internal static TableValue NotThere { get; } = new(Strings.NotThere, 0, false, true);

    internal static TableValue Of(string? value, bool isSecret, bool reveals)
    {
        if (value is null)
        {
            return Missing;
        }

        var lines = value.AsSpan().TrimEnd("\r\n").Count('\n');
        return isSecret && !reveals
            ? new TableValue(Mask.Stored, lines, true, false)
            : new TableValue(FirstLine(value), lines, false, false, isSecret);
    }

    /// <summary>The value's first line, fit to draw: every character as it is but those that hide or reorder text.</summary>
    internal static string FirstLine(string value)
    {
        var end = value.IndexOf('\n', StringComparison.Ordinal);
        return string.Concat(value.AsSpan(0, end < 0 ? value.Length : end).ToString().Where(IsDrawn));
    }

    private static bool IsDrawn(char character) => char.GetUnicodeCategory(character) is not (UnicodeCategory.Control or UnicodeCategory.Format
        or UnicodeCategory.PrivateUse or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator);

    /// <summary>What a screen reader may read out.</summary>
    internal string Told => IsShownSecret ? string.Empty : Text;

    int IRevealSource.MaskedLength => 0;

    string? IRevealSource.Reveal() => IsShownSecret ? Text : null;

    void IRevealSource.Conceal()
    {
    }

    /// <summary>What it is, never the value.</summary>
    /// <returns>Its kind.</returns>
    public override string ToString() => nameof(TableValue);

    internal bool HasMore => MoreLines > 0;

    internal string More => UseText.PlusLines(MoreLines);

    internal bool IsPlain => !IsMasked && !IsMissing;
}
