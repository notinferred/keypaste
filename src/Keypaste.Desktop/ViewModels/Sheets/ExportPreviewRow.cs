
namespace Keypaste.Desktop.ViewModels.Sheets;

/// <summary>One item of the export in the preview, by name only.</summary>
/// <param name="Item">The item as the export names it, its folders and title joined with <c>/</c>.</param>
/// <param name="Lands">Where it lands in the vault, or <c>skipped</c>.</param>
/// <param name="Skipped">Whether it is skipped.</param>
/// <param name="Note">Why it lands under another name or not at all, or empty.</param>
internal sealed record ExportPreviewRow(string Item, string Lands, bool Skipped, string Note)
{
    internal bool HasNote => Note.Length > 0;
}
