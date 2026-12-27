namespace Keypaste.Core;

/// <summary>Where an entry will be.</summary>
/// <param name="Name">Its path then.</param>
/// <param name="IsMove">Whether it leaves its folder for the one at that path; otherwise only its own name or its folder's changes, and what is set for the folder stays with it.</param>
public sealed record NewPlace(EntryName Name, bool IsMove);
