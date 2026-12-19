namespace Keypaste.Desktop.ViewModels.Agents;

/// <summary>One choice a setting offers on an agent's settings; the one that holds is raised.</summary>
/// <param name="setting">What it sets: <c>run</c>.</param>
/// <param name="word">Its word as <c>keypaste agents set</c> spells it.</param>
/// <remarks>Kept for the settings' life and changed in place, so a choice rebuilds no segment and the keyboard stays on the one chosen.</remarks>
internal sealed partial class SettingChoice(string setting, string word) : ObservableObject
{
    internal string Setting => setting;

    internal string Word => word;

    /// <summary>What the segment says.</summary>
    [ObservableProperty]
    internal partial string Words { get; set; } = string.Empty;

    /// <summary>Whether it holds now.</summary>
    [ObservableProperty]
    internal partial bool IsChosen { get; set; }
}
