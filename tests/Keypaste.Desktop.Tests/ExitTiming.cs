using System.Diagnostics;
using Keypaste.Core;
using Keypaste.Desktop.Tests;
using Xunit;

[assembly: AssemblyFixture(typeof(ExitTiming))]

namespace Keypaste.Desktop.Tests;

/// <summary>Times shutdown in the Windows views and controls shard.</summary>
internal sealed class ExitTiming : IDisposable
{
    private readonly bool _measure = OperatingSystem.IsWindows() && ViewsAndControls(Environment.GetCommandLineArgs());

    public void Dispose()
    {
        if (_measure)
        {
            var runEnded = Stopwatch.GetTimestamp();
            ProcessTemporaryDirectory.StartReleaseTiming = () => Start(runEnded);
        }
    }

    private static bool ViewsAndControls(string[] args)
    {
        var filter = Array.IndexOf(args, "--filter-namespace");
        return filter >= 0
            && filter == Array.LastIndexOf(args, "--filter-namespace")
            && args.Skip(filter + 1).TakeWhile(arg => !arg.StartsWith("--", StringComparison.Ordinal))
                .SequenceEqual(["Keypaste.Desktop.Tests.Views", "Keypaste.Desktop.Tests.Controls", "Keypaste.Desktop.Tests.Clipboard"]);
    }

    private static Action<TimeSpan> Start(long runEnded)
    {
        // The latest test endTime in this shard's TRX can precede assembly fixture disposal.
        var entered = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var delay = Stopwatch.GetElapsedTime(runEnded);
        Write($"[exit] ProcessTemporaryDirectory handler entered at {entered} Unix ms, {delay.TotalMilliseconds:F1} ms after assembly fixture disposal began");

        return elapsed => Write($"[exit] ProcessTemporaryDirectory.Release took {elapsed.TotalMilliseconds:F1} ms");
    }

    private static void Write(FormattableString message)
    {
        try
        {
            Console.Error.WriteLine(FormattableString.Invariant(message));
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException)
        {
            // A closed log must leave cleanup and the test result alone.
        }
    }
}
