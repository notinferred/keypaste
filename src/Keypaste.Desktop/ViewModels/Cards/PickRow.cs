
namespace Keypaste.Desktop.ViewModels.Cards;

/// <summary>One item on a picker, as its row shows it: never its value, which is not read until the person allows it.</summary>
/// <param name="Title">Its folder and title, as "Stripe › Secret key", sanitized.</param>
/// <param name="Details">Its username and URL, those it has, sanitized.</param>
/// <param name="Field">The field the agent asked for.</param>
/// <param name="Protected">Whether it belongs to a protected environment, asked every time.</param>
internal sealed record PickRow(string Title, string Details, string Field, bool Protected)
{
    /// <summary>Its username, drawn at the row's end before its site, cut at its end.</summary>
    internal string Username { get; init; } = string.Empty;

    /// <summary>Its site, drawn at the row's end, cut at its start so the end, where two logins of one site differ, stays.</summary>
    internal string Site { get; init; } = string.Empty;

    /// <summary>What a screen reader says of the row: its names, never a value.</summary>
    internal string Spoken => string.Join(", ", new[] { Title, Details, Protected ? "protected" : string.Empty }.Where(part => part.Length > 0));
}
