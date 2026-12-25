namespace Keypaste.Desktop.Session;

/// <summary>The question a tool asks by itself before its agent finds or asks for something, as the tool's file has it now.</summary>
/// <param name="File">The file it is stopped in, as it is shown.</param>
/// <param name="Lines">The lines that stop it, or while it is stopped those that leave so it asks again.</param>
/// <param name="IsStopped">Whether the file stops it.</param>
/// <param name="ChangeAsync">Adds them, or takes them out while it is stopped, and gives null or why it couldn't, in words for the person.</param>
internal sealed record ToolQuestion(string File, string Lines, bool IsStopped, Func<Task<string?>> ChangeAsync);
