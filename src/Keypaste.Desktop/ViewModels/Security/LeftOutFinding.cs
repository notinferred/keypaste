namespace Keypaste.Desktop.ViewModels.Security;

/// <summary>The items left out of Security's checks by their mark in the vault, as one finding whose page puts each back.</summary>
/// <param name="Rows">Each item left out.</param>
internal sealed record LeftOutFinding(IReadOnlyList<LeftOutRow> Rows);
