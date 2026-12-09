using Keypaste.Core.Ownership;
using Keypaste.Core.Processes;
using Keypaste.Core.Updates;

namespace Keypaste.Core.Removal;

/// <summary>
/// The keys Touch ID's quick unlock keeps in a Mac's keychain, under every keypaste home. The app deletes its own home's at
/// each start and quit, so only a run that crashed, or one under another home, leaves any.
/// </summary>
/// <remarks>Only the app's Developer ID build reaches them: the keychain admits a program by an entitlement its provisioning profile authorizes, which the <c>keypaste</c> command lacks, so the command reaches them through the app (<see cref="TouchIdKeysThroughApp"/>).</remarks>
public interface ITouchIdKeys
{
    /// <summary>Whether any are there, read without asking the person.</summary>
    /// <param name="reason">Why the keychain could not be read; null when it could.</param>
    /// <returns>Whether one or more are there; false when none are or the keychain could not be read.</returns>
    bool Any(out string? reason);

    /// <summary>Deletes every one; one already gone counts as deleted.</summary>
    /// <returns>Null once none is left, or why one is still there.</returns>
    string? DeleteAll();
}

/// <summary>
/// The Touch ID keys a crash left, asked after and deleted by the desktop app of the Mac bundle the running <c>keypaste</c> is inside,
/// since only the app's build reaches the keychain they are in.
/// </summary>
/// <param name="app">The app's absolute path, inside the bundle.</param>
/// <param name="runner">Runs the app.</param>
/// <remarks>The app answers <see cref="Flag"/> without a window, as <see cref="KeyThroughApp"/> says.</remarks>
public sealed class TouchIdKeysThroughApp(string app, IProcessRunner runner) : ITouchIdKeys
{
    /// <summary>The app's flag, followed by <see cref="KeyThroughApp.ReadAction"/> or <see cref="KeyThroughApp.DeleteAction"/>.</summary>
    public const string Flag = "--touch-id-keys";

    /// <summary>Gets the app's path.</summary>
    public string App { get; } = app;

    /// <summary>The keys through the app of the bundle this <c>keypaste</c> is inside on a Mac, or null elsewhere and for a command installed alone, whose app never made any.</summary>
    /// <param name="runner">Runs the app.</param>
    /// <returns>The keys, or null.</returns>
    public static TouchIdKeysThroughApp? ForThisProcess(IProcessRunner runner) =>
        OperatingSystem.IsMacOS() ? Beside(AppContext.BaseDirectory, runner, File.Exists) : null;

    /// <summary>The keys through the app beside the command in <paramref name="commandDirectory"/>, inside a Mac bundle.</summary>
    /// <param name="commandDirectory">The running command's own directory.</param>
    /// <param name="runner">Runs the app.</param>
    /// <param name="isProgram">Whether a path is a program that can be run.</param>
    /// <returns>The keys, or null when the command is not inside a bundle with the app.</returns>
    internal static TouchIdKeysThroughApp? Beside(string commandDirectory, IProcessRunner runner, Func<string, bool> isProgram) =>
        InstalledApp.Find(HostSystem.MacOS, commandDirectory, appImage: null, appDir: null, isProgram) is not null
            ? new TouchIdKeysThroughApp(Path.Combine(Path.GetFullPath(commandDirectory), InstalledApp.AppName), runner)
            : null;

    /// <inheritdoc/>
    public bool Any(out string? reason)
    {
        var result = KeyThroughApp.Run(runner, App, Flag, KeyThroughApp.ReadAction);
        reason = result is { ToolFound: true, ExitCode: KeyThroughApp.PresentOrGone or KeyThroughApp.Absent } ? null : KeyThroughApp.Problem(App, result);
        return result is { ToolFound: true, ExitCode: KeyThroughApp.PresentOrGone };
    }

    /// <inheritdoc/>
    public string? DeleteAll()
    {
        var result = KeyThroughApp.Run(runner, App, Flag, KeyThroughApp.DeleteAction);

        return result is { ToolFound: true, ExitCode: KeyThroughApp.PresentOrGone } ? null : KeyThroughApp.Problem(App, result);
    }
}
