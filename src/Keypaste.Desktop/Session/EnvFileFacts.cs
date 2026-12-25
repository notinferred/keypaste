namespace Keypaste.Desktop.Session;

/// <summary>What Git does with a folder's .env.</summary>
/// <param name="WouldBeSaved">Whether Git would save the file, since nothing ignores it.</param>
/// <param name="IsInHistory">Whether Git already has it.</param>
internal readonly record struct EnvFileFacts(bool WouldBeSaved, bool IsInHistory);
