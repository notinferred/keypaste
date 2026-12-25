using System.Diagnostics;
using Xunit;

namespace Keypaste.Desktop.Tests.Session;

/// <summary>A message bus of a test's own, a <c>dbus-daemon</c> nothing else is on; a computer without one skips the test.</summary>
internal sealed class PrivateBus : IDisposable
{
    private readonly Process _daemon;
    private bool _stopped;

    private PrivateBus(Process daemon, string address)
    {
        _daemon = daemon;
        Address = address;
    }

    internal string Address { get; }

    /// <param name="at">The socket to listen on, for a bus that comes back where it was, or null for one of its own.</param>
    internal static PrivateBus Start(string? at = null)
    {
        var program = new[] { "/usr/bin/dbus-daemon", "/bin/dbus-daemon" }.FirstOrDefault(File.Exists);
        Assert.SkipWhen(program is null, "No dbus-daemon to start a private bus with.");

        var start = new ProcessStartInfo(program!, "--session --nofork --print-address" + (at is null ? string.Empty : $" --address=unix:path={at}"))
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        var daemon = Process.Start(start)!;
        var address = daemon.StandardOutput.ReadLine();
        Assert.False(string.IsNullOrEmpty(address), "dbus-daemon printed no address");
        return new PrivateBus(daemon, address!);
    }

    public void Dispose()
    {
        if (_stopped)
        {
            return;
        }

        _stopped = true;
        _daemon.Kill();
        _daemon.WaitForExit();
        _daemon.Dispose();
    }
}
