using Keypaste.Core.Ownership;
using Keypaste.Core.Processes;
using Keypaste.Core.Updates;

namespace Keypaste.Core.Removal;

/// <summary>Whether keypaste's Windows Hello key is there.</summary>
public enum WindowsHelloKeyPresence
{
    /// <summary>There is no key named keypaste, or no Windows Hello to hold one.</summary>
    Absent,

    /// <summary>The key is there.</summary>
    Present,

    /// <summary>Windows did not say, so keypaste cannot tell.</summary>
    Unknown,
}

/// <summary>What asking after keypaste's Windows Hello key found.</summary>
/// <param name="Presence">Whether the key is there.</param>
/// <param name="Reason">Why Windows did not say, when <paramref name="Presence"/> is <see cref="WindowsHelloKeyPresence.Unknown"/>; otherwise null.</param>
public sealed record WindowsHelloKeyReading(WindowsHelloKeyPresence Presence, string? Reason = null);

/// <summary>
/// The one Windows Hello key the app makes, named keypaste, the first time a vault is kept for quick unlock. Asking after it
/// or deleting it never shows Windows Hello's prompt.
/// </summary>
public interface IWindowsHelloKey
{
    /// <summary>Asks Windows whether the key is there.</summary>
    /// <returns>What Windows said.</returns>
    WindowsHelloKeyReading Read();

    /// <summary>Deletes the key; one already gone counts as deleted.</summary>
    /// <returns>Null once the key is gone, or why it is still there.</returns>
    string? Delete();
}

/// <summary>
/// keypaste's Windows Hello key, asked after and deleted by the desktop app installed beside the running <c>keypaste</c>, the
/// program that made it, since only the app's Windows build reaches Windows Hello.
/// </summary>
/// <param name="app">The app's absolute path.</param>
/// <param name="runner">Runs the app.</param>
/// <remarks>The app answers <see cref="Flag"/> without a window, as <see cref="KeyThroughApp"/> says.</remarks>
public sealed class WindowsHelloKeyThroughApp(string app, IProcessRunner runner) : IWindowsHelloKey
{
    /// <summary>The app's flag, followed by <see cref="KeyThroughApp.ReadAction"/> or <see cref="KeyThroughApp.DeleteAction"/>.</summary>
    public const string Flag = "--windows-hello-key";

    /// <summary>Gets the app's path.</summary>
    public string App { get; } = app;

    /// <summary>The key through the app installed beside this <c>keypaste</c> on Windows, or null elsewhere and for a command installed alone, whose app never made one.</summary>
    /// <param name="runner">Runs the app.</param>
    /// <returns>The key, or null.</returns>
    public static WindowsHelloKeyThroughApp? ForThisProcess(IProcessRunner runner) =>
        OperatingSystem.IsWindows() ? Beside(AppContext.BaseDirectory, runner, File.Exists) : null;

    /// <summary>The key through the app installed beside the command in <paramref name="commandDirectory"/> on Windows.</summary>
    /// <param name="commandDirectory">The running command's own directory.</param>
    /// <param name="runner">Runs the app.</param>
    /// <param name="isProgram">Whether a path is a program that can be run.</param>
    /// <returns>The key, or null when no app is installed with the command.</returns>
    internal static WindowsHelloKeyThroughApp? Beside(string commandDirectory, IProcessRunner runner, Func<string, bool> isProgram) =>
        InstalledApp.Find(HostSystem.Windows, commandDirectory, appImage: null, appDir: null, isProgram) is { } start
            ? new WindowsHelloKeyThroughApp(start.Program, runner)
            : null;

    /// <inheritdoc/>
    public WindowsHelloKeyReading Read()
    {
        var result = KeyThroughApp.Run(runner, App, Flag, KeyThroughApp.ReadAction);

        return result switch
        {
            { ToolFound: true, ExitCode: KeyThroughApp.PresentOrGone } => new(WindowsHelloKeyPresence.Present),
            { ToolFound: true, ExitCode: KeyThroughApp.Absent } => new(WindowsHelloKeyPresence.Absent),
            _ => new(WindowsHelloKeyPresence.Unknown, KeyThroughApp.Problem(App, result)),
        };
    }

    /// <inheritdoc/>
    public string? Delete()
    {
        var result = KeyThroughApp.Run(runner, App, Flag, KeyThroughApp.DeleteAction);

        return result is { ToolFound: true, ExitCode: KeyThroughApp.PresentOrGone } ? null : KeyThroughApp.Problem(App, result);
    }
}
