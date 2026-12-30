namespace Keypaste.Desktop.ViewModels.Items;

/// <summary>One part of the connections side by side, in words; a secret only as whether it is the same one.</summary>
internal sealed record DatabaseVersionRow(string Label, IReadOnlyList<string> Cells, bool Differs)
{
    internal string Spoken => $"{Label}: {string.Join(", ", Cells)}";
}
