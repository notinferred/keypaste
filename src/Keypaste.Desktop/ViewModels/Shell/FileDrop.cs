namespace Keypaste.Desktop.ViewModels.Shell;

/// <summary>What a file dropped on the shell would do.</summary>
/// <param name="Caption">Says so, by the drop's highlight.</param>
/// <param name="Take">Opens the flow a picker's file opens, whose own confirmation still asks.</param>
/// <param name="OnItem">Whether it goes to the open item, so the item's pane is what lights up.</param>
internal sealed record FileDrop(string Caption, Action Take, bool OnItem);
