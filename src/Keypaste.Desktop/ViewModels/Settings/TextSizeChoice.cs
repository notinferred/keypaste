namespace Keypaste.Desktop.ViewModels.Settings;

/// <summary>One of Text size's choices: a zoom step and its words.</summary>
internal sealed record TextSizeChoice(int Percent, string Label)
{
    public override string ToString() => Label;
}
