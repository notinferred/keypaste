
namespace Keypaste.Desktop.ViewModels.Cards;

/// <summary>One variable a run can read, as its chip names it.</summary>
/// <param name="Name">The variable's name.</param>
/// <param name="Source">The item and field its value comes from.</param>
/// <param name="ChangesHowProgramsStart">Whether setting it changes how programs start, such as <c>NODE_OPTIONS</c>.</param>
internal sealed record RunVariableRow(string Name, string Source, bool ChangesHowProgramsStart)
{
    /// <summary>What pointing at its chip says: the whole name and where its value comes from.</summary>
    internal string Tip => $"{Name} from {Source}";
}
