
namespace Keypaste.Desktop.ViewModels.Sheets;

/// <summary>Something of the export that does not land, named with why.</summary>
/// <param name="Item">The item it belongs to, or empty for a record that is no item.</param>
/// <param name="What">The part and why, such as <c>field PIN: …</c>.</param>
internal sealed record ExportLossRow(string Item, string What)
{
    internal bool HasItem => Item.Length > 0;
}
