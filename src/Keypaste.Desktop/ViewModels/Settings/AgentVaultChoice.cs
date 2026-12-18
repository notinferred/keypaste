namespace Keypaste.Desktop.ViewModels.Settings;

/// <summary>One vault General offers agents and the CLI, or None.</summary>
/// <param name="Path">The vault's file, or null for None.</param>
/// <param name="Label">Its name in the pop-up.</param>
internal sealed record AgentVaultChoice(string? Path, string Label)
{
    public override string ToString() => Label;
}
