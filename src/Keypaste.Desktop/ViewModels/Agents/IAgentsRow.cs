namespace Keypaste.Desktop.ViewModels.Agents;

/// <summary>A row of the Agents list that opens a page.</summary>
internal interface IAgentsRow
{
    /// <summary>What a screen reader says for it.</summary>
    string Spoken { get; }
}
