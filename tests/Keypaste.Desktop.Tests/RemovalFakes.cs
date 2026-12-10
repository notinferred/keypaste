using System.Text;
using Keypaste.Core.Login;
using Keypaste.Core.Processes;
using Keypaste.Core.Removal;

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
