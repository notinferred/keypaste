using Keypaste.Desktop.Session;

namespace Keypaste.Desktop.ViewModels.Generator;

/// <summary>Why a value isn't in the generator history.</summary>
/// <param name="Problem">What the window says of it.</param>
/// <param name="Unsaid">What the notice names where no window is left to say it, or null where the session says it itself after the next unlock.</param>
internal sealed record KeepFailure(string Problem, DroppedEdit? Unsaid);
