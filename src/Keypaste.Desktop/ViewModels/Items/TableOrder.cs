namespace Keypaste.Desktop.ViewModels.Items;

/// <summary>A column and the direction its rows run in.</summary>
/// <param name="Column">The column a head draws its arrow on.</param>
/// <param name="Descending">Which way the arrow points.</param>
/// <param name="AsRowsArrive">Whether the rows already run this way and are not compared, which only a table's own order can be.</param>
internal readonly record struct TableOrder(string Column, bool Descending, bool AsRowsArrive = false);
