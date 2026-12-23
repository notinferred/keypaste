using System.Runtime.InteropServices;
using System.Text;
using Keypaste.Core.Install;
using Keypaste.Core.Login;
using Keypaste.Core.Processes;
using Keypaste.Core.Removal;
using Keypaste.Core.Updates;

namespace Keypaste.Desktop.Tests;

/// <summary>Starts nothing, so a removal finds no AI tool that runs its own command.</summary>
internal sealed class NothingRuns : IProcessRunner
{
    public ProcessResult Run(string fileName, IReadOnlyList<string> arguments, string? stdin, Encoding stdinEncoding, TimeSpan timeout) =>
        new(ToolFound: false, ExitCode: -1, string.Empty, string.Empty);
}

/// <summary>A login entry that only records what it was asked, so no test reaches the real one.</summary>
internal sealed class RecordingLoginItem : ILoginItem
{
    internal int Disables { get; private set; }

    internal int KeepCurrents { get; private set; }

    public bool IsEnabled => false;

    public LoginEntry Entry { get; set; } = LoginEntry.Keypaste;

    public string Place => "/home/person/.config/autostart/keypaste.desktop";

    public bool Enable() => throw new InvalidOperationException("a removal never turns Open at login on");

    public bool KeepCurrent()
    {
        KeepCurrents++;
        return false;
    }

    public bool Disable()
    {
        Disables++;
        Entry = LoginEntry.None;
        return true;
    }
}

/// <summary>A Windows Hello key that is there until deleted and counts its deletes, so no test reaches Windows Hello.</summary>
internal sealed class RecordingHelloKey : IWindowsHelloKey
{
    private bool _present = true;

    internal int Deletes { get; private set; }

    public WindowsHelloKeyReading Read() => new(_present ? WindowsHelloKeyPresence.Present : WindowsHelloKeyPresence.Absent);

    public string? Delete()
    {
        Deletes++;
        _present = false;
        return null;
    }
}

/// <summary>Records what would remove the app and starts nothing, so no test removes a program.</summary>
internal sealed class RecordedRemoval : IUpdateLauncher
{
    internal List<string[]> Started { get; } = [];

    /// <summary>What the system does instead of starting it.</summary>
    internal Exception? Fails { get; init; }

    public void Start(string fileName, IReadOnlyList<string> arguments)
    {
        if (Fails is { } failure)
        {
            throw failure;
        }

        Started.Add([fileName, .. arguments]);
    }

    /// <summary>What removes a Mac's app, or a Linux package, which asks for a password; neither is on this computer.</summary>
    internal AppRemoval App(bool package = false, bool everyone = false) => AppRemoval.Find(
        package ? new InstallRoute(InstalledBy.Apt, null, null) : new InstallRoute(InstalledBy.App, new UpdateTarget(UpdateKind.MacBundle, Architecture.Arm64, "/Applications/keypaste.app"), null),
        new RemovalPlace(KeypasteProgram.App, "/nowhere/keypaste-app", "/nowhere", null, string.Empty, _ => true, _ => false, () => null, () => everyone) { Launcher = this })!;
}
