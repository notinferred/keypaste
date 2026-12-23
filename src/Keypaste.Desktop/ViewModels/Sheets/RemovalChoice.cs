namespace Keypaste.Desktop.ViewModels.Sheets;

/// <summary>Whether a part of keypaste's folder goes with the app, ticked until the person keeps it.</summary>
/// <param name="name">What a screen reader calls the tick: its row, then what the tick does.</param>
internal sealed partial class RemovalChoice(string name) : ObservableObject
{
    internal string Name { get; } = name;

    [ObservableProperty]
    internal partial bool Goes { get; set; } = true;
}
