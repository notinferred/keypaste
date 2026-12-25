using Keypaste.Core.Agents;

namespace Keypaste.Desktop.ViewModels.Agents;

/// <summary>One choice of how long a new Always allow lasts.</summary>
/// <param name="Lasts">How long it lasts.</param>
/// <param name="Words">Its words on the segment.</param>
/// <param name="IsChosen">Whether it holds now.</param>
internal sealed record LastsChoice(AlwaysAllowLasts Lasts, string Words, bool IsChosen);
