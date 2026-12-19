
namespace Keypaste.Desktop.ViewModels.Cards;

/// <summary>One saved login keypaste's window offers to update: its names, its last change and its folder, never a password.</summary>
/// <param name="Uuid">The item's UUID, which the answer names.</param>
/// <param name="Title">Its title, sanitized.</param>
/// <param name="Username">Its username, sanitized.</param>
/// <param name="LastChanged">When it last changed, as a date, or empty.</param>
/// <param name="Folder">Its folder, or <c>top level</c>.</param>
internal sealed record LoginChoiceRow(string Uuid, string Title, string Username, string LastChanged, string Folder)
{
    /// <summary>What a screen reader says of the row.</summary>
    internal string Spoken => $"{Title}, {Username}, changed {LastChanged}, in {Folder}";
}
