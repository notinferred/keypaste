
namespace Keypaste.Desktop.ViewModels.Cards;

/// <summary>One item a value prompt's second step lists.</summary>
/// <param name="Index">Its place in the prompt's list, which the answer names.</param>
/// <param name="Title">The item's title.</param>
/// <param name="Place">Where it is.</param>
/// <param name="Note">What choosing it does beyond the obvious, or empty.</param>
internal sealed record ValueTargetRow(int Index, string Title, string Place, string Note)
{
    internal string Spoken => string.Join(", ", new[] { Title, Place, Note }.Where(text => !string.IsNullOrEmpty(text)));
}
