namespace Keypaste.Core.Install;

/// <summary>The <c>keypaste</c> command's file, which the app ships beside itself and every package installs.</summary>
public static class CliProgram
{
    /// <summary>The CLI binary's file name, without the platform's extension.</summary>
    public const string FileName = "keypaste";

    /// <summary>The CLI binary's file name on this platform.</summary>
    public static string ExecutableName => OperatingSystem.IsWindows() ? FileName + ".exe" : FileName;
}
