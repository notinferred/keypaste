namespace Keypaste.Desktop.ViewModels.Sheets;

/// <summary>One row of an uninstall's table: what it is, and at the row's end what becomes of it.</summary>
/// <param name="Text">What it is, in the person's words.</param>
/// <param name="Value">What becomes of it, or what the person does.</param>
/// <param name="Typed">The part of the row a person types, set in the machine font, or null.</param>
/// <param name="Reason">Why it is still there, or null.</param>
/// <param name="Choice">The tick that decides whether it goes, or null when that isn't the person's to choose.</param>
internal sealed record RemovalRow(string Text, string Value, string? Typed = null, string? Reason = null, RemovalChoice? Choice = null)
{
    internal bool HasReason => Reason is not null;

    internal bool HasChoice => Choice is not null;

    internal bool IsFixed => Choice is null;
}

/// <summary>Whether a part of keypaste's folder goes with the app, ticked until the person keeps it.</summary>
/// <param name="name">What a screen reader calls the tick: its row, then what the tick does.</param>
internal sealed partial class RemovalChoice(string name) : ObservableObject
{
    internal string Name { get; } = name;

    [ObservableProperty]
    internal partial bool Goes { get; set; } = true;
}

/// <summary>A line under an uninstall's table.</summary>
/// <param name="Text">The line.</param>
/// <param name="Rest">What it counts without naming, or null.</param>
internal sealed record RemovalLine(string Text, string? Rest = null);
