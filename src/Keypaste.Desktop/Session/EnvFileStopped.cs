namespace Keypaste.Desktop.Session;

/// <summary>What came of no longer keeping a .env.</summary>
/// <param name="Problem">Why it is still kept, or null.</param>
/// <param name="EditedCopies">The folders beside it that hold somebody's late save, which stay.</param>
internal sealed record EnvFileStopped(string? Problem, IReadOnlyList<string> EditedCopies);
