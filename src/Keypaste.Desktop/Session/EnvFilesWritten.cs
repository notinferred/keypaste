namespace Keypaste.Desktop.Session;

/// <summary>What a save did to the .env files it reaches, in any project.</summary>
/// <param name="Updated">How many now hold the new values.</param>
/// <param name="ChangedByHand">The folder of one that wasn't written because someone changed it by hand, or null.</param>
internal sealed record EnvFilesWritten(int Updated, string? ChangedByHand)
{
    internal static EnvFilesWritten None { get; } = new(0, null);
}
