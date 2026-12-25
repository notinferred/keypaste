namespace Keypaste.Desktop.Session;

/// <summary>The question a tool still asks by itself before its agent finds or asks for something.</summary>
/// <param name="File">The file it is stopped in, as it is shown.</param>
/// <param name="Lines">The lines that stop it.</param>
/// <param name="StopAsync">Adds them, and gives null or why it couldn't, in words for the person.</param>
internal sealed record ToolQuestion(string File, string Lines, Func<Task<string?>> StopAsync);
