using System.ComponentModel;
using System.Diagnostics;
using Keypaste.Core.Home;
using Keypaste.Core.Processes;

namespace Keypaste.Core.Install;

/// <summary>Starts keypaste's desktop app for a request that found it closed.</summary>
public interface IAppStarter
{
    /// <summary>Starts the app detached, at <paramref name="vault"/>'s unlock and without the keyboard, and returns without waiting for it.</summary>
    /// <param name="vault">The vault the request is for, a full path, which the unlock screen offers; null where there is no vault yet, which opens the app on its first page.</param>
    /// <returns>Null once it was started, or why it could not be.</returns>
    string? Start(string? vault);
}

/// <summary>What starts the app: a program, its arguments before the vault's path, and whether it leaves the requester's job.</summary>
/// <param name="Program">An absolute path, never looked up on <c>PATH</c>.</param>
/// <param name="Arguments">Its arguments, which name nothing but <see cref="InstalledApp.StartFlag"/> and, for <c>open</c>, the bundle; the vault's path follows them.</param>
/// <param name="BreaksAwayFromJob">Windows: started out of a job around the requester, so the job closing with the requester can't end it.</param>
public sealed record AppStartCommand(string Program, IReadOnlyList<string> Arguments, bool BreaksAwayFromJob);

/// <summary>
/// The desktop app installed with the running <c>keypaste</c>, found beside it and nowhere else (THREATS.md T-39): a Mac's bundle,
/// the folder Windows' installer and Linux's packages put both programs in, or the AppImage the command runs from.
/// </summary>
/// <remarks>
/// A command unpacked from its own archive has no app beside it, so it starts nothing. The app is started with
/// <see cref="StartFlag"/> and the vault's path, which is no secret, no password or other secret in its arguments, and the requester's
/// environment less <c>KEYPASTE_LAUNCH</c>; a second start with the flag, while another is under way, exits showing nothing.
/// </remarks>
public sealed class InstalledApp : IAppStarter
{
    /// <summary>The argument a start for a request carries, before the vault's path: the app opens at that vault's unlock without the keyboard, its field asleep.</summary>
    public const string StartFlag = "--for-request";

    internal const string MacOpener = "/usr/bin/open";

    /// <summary>The app's program name, beside the command; <c>.exe</c> follows it on Windows.</summary>
    internal const string AppName = "keypaste-app";

    private static readonly TimeSpan _openerBound = TimeSpan.FromSeconds(10);

    private InstalledApp(AppStartCommand command) => Command = command;

    /// <summary>What starts the app.</summary>
    public AppStartCommand Command { get; }

    /// <summary>The app installed with this process, or null for a command installed alone, or one with no desktop to show it on.</summary>
    /// <returns>The app, or null.</returns>
    public static InstalledApp? ForThisProcess()
    {
        var system = OperatingSystem.IsMacOS() ? HostSystem.MacOS : OperatingSystem.IsWindows() ? HostSystem.Windows : HostSystem.Linux;
        var display = !OperatingSystem.IsLinux()
            || Environment.GetEnvironmentVariable("DISPLAY") is { Length: > 0 }
            || Environment.GetEnvironmentVariable("WAYLAND_DISPLAY") is { Length: > 0 };

        // LaunchServices starts the bundle with launchd's environment, so a home set apart reaches no app started there.
        var homeReaches = system != HostSystem.MacOS || Environment.GetEnvironmentVariable(KeypasteHome.EnvironmentVariable) is not { Length: > 0 };

        return display && homeReaches
            && Find(system, AppContext.BaseDirectory, Environment.GetEnvironmentVariable("APPIMAGE"), Environment.GetEnvironmentVariable("APPDIR"), IsProgram) is { } command
            ? new InstalledApp(command)
            : null;
    }

    /// <summary>What starts the app installed beside the command in <paramref name="commandDirectory"/>.</summary>
    /// <param name="system">The operating system.</param>
    /// <param name="commandDirectory">The running command's own directory.</param>
    /// <param name="appImage">The <c>APPIMAGE</c> variable an AppImage's runtime sets.</param>
    /// <param name="appDir">The <c>APPDIR</c> variable, the AppImage's mount.</param>
    /// <param name="isProgram">Whether a path is a regular file, no link, that can be run.</param>
    /// <returns>The command, or null when no app is installed with this one.</returns>
    /// <remarks>An AppImage's mount ends with the command, so its app is started through the image, which both variables must agree on.</remarks>
    internal static AppStartCommand? Find(HostSystem system, string commandDirectory, string? appImage, string? appDir, Func<string, bool> isProgram)
    {
        ArgumentException.ThrowIfNullOrEmpty(commandDirectory);
        ArgumentNullException.ThrowIfNull(isProgram);

        var directory = new DirectoryInfo(Path.TrimEndingDirectorySeparator(Path.GetFullPath(commandDirectory)));

        switch (system)
        {
            case HostSystem.MacOS:
                return directory is { Name: "MacOS", Parent: { Name: "Contents", Parent: { } bundle } }
                    && bundle.Name.EndsWith(".app", StringComparison.Ordinal)
                    && isProgram(Path.Combine(directory.FullName, AppName))
                    ? new AppStartCommand(MacOpener, ["-n", "-g", bundle.FullName, "--args", StartFlag], BreaksAwayFromJob: false)
                    : null;

            case HostSystem.Windows:
                var exe = Path.Combine(directory.FullName, AppName + ".exe");
                return isProgram(exe) ? new AppStartCommand(exe, [StartFlag], BreaksAwayFromJob: true) : null;

            default:
                if (appImage is { Length: > 0 } && appDir is { Length: > 0 } && IsWithin(directory.FullName, appDir))
                {
                    return isProgram(Path.Combine(directory.FullName, AppName)) && isProgram(appImage)
                        ? new AppStartCommand(Path.GetFullPath(appImage), [StartFlag], BreaksAwayFromJob: false)
                        : null;
                }

                var beside = Path.Combine(directory.FullName, AppName);
                return isProgram(beside) ? new AppStartCommand(beside, [StartFlag], BreaksAwayFromJob: false) : null;
        }
    }

    /// <inheritdoc/>
    public string? Start(string? vault)
    {
        var arguments = Arguments(Command, vault);

        if (OperatingSystem.IsWindows())
        {
            return WindowsAppStart.Start(Command.Program, arguments, Command.BreaksAwayFromJob, WindowsAppStart.System);
        }

        var info = new ProcessStartInfo
        {
            FileName = Command.Program,

            // Nothing of the requester's own reaches the app: not a bridge's or a relay's standard streams, nor a run's launch pass.
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };

        foreach (var argument in arguments)
        {
            info.ArgumentList.Add(argument);
        }

        info.Environment.Remove("KEYPASTE_LAUNCH");

        // Its own session on Linux, so neither a terminal's Ctrl+C nor its closing ends the app.
        if (OperatingSystem.IsLinux() && ChildContainment.SessionLeader is { } session)
        {
            info.FileName = session;
            info.ArgumentList.Insert(0, Command.Program);
        }

        try
        {
            var process = Process.Start(info);

            if (process is null)
            {
                return $"{Command.Program} did not start";
            }

            if (Command.Program == MacOpener)
            {
                using (process)
                {
                    process.StandardInput.Close();
                    var said = process.StandardError.ReadToEndAsync();

                    if (!process.WaitForExit(_openerBound))
                    {
                        return "macOS did not open keypaste in time";
                    }

                    return process.ExitCode == 0 ? null : $"macOS could not open keypaste: {said.GetAwaiter().GetResult().Trim()}";
                }
            }

            // Closed here so the app's writes fail at once rather than fill a pipe nobody reads.
            process.StandardInput.Close();
            process.StandardOutput.Close();
            process.StandardError.Close();
            ChildContainment.Spare(process);
            return null;
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or IOException)
        {
            return $"could not start {Command.Program}: {ex.Message}";
        }
    }

    /// <summary>What the app is started with: the command's own arguments, then the vault's full path when there is one.</summary>
    /// <param name="command">What starts the app.</param>
    /// <param name="vault">The vault, or null for none.</param>
    /// <returns>The arguments.</returns>
    internal static IReadOnlyList<string> Arguments(AppStartCommand command, string? vault)
    {
        ArgumentNullException.ThrowIfNull(command);

        return vault is null ? command.Arguments : [.. command.Arguments, Path.GetFullPath(vault)];
    }

    private static bool IsProgram(string path)
    {
        try
        {
            var file = new FileInfo(path);

            return file.Exists
                && file.LinkTarget is null
                && (OperatingSystem.IsWindows() || (file.UnixFileMode & UnixFileMode.UserExecute) != 0);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return false;
        }
    }

    private static bool IsWithin(string directory, string root)
    {
        var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(directory)) + Path.DirectorySeparatorChar;
        var prefix = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root)) + Path.DirectorySeparatorChar;

        return full.StartsWith(prefix, StringComparison.Ordinal);
    }
}
