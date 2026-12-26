using Avalonia.Controls;

namespace Keypaste.Desktop.Controls;

/// <summary>A list row's grid, a type of its own so that styles written for <see cref="Grid"/> on other screens never reach a row, which a list makes again as it scrolls or is searched.</summary>
internal sealed class RowGrid : Grid;
