namespace Keypaste.Desktop.ViewModels.Settings;

/// <summary>One chord General offers for searching keypaste from any app, or Off.</summary>
/// <param name="Text">What <c>app.toml</c> says for it.</param>
/// <param name="Label">How it reads in the pop-up.</param>
internal sealed record SearchShortcutChoice(string Text, string Label)
{
    public override string ToString() => Label;
}
