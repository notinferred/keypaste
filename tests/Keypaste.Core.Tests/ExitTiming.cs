using System.Diagnostics;
using System.Globalization;
using System.Reflection;
using System.Runtime.CompilerServices;
using Keypaste.Core.Tests;
using Xunit;

[assembly: AssemblyFixture(typeof(ExitTiming.RunEnd))]

namespace Keypaste.Core.Tests;

/// <summary>Says on standard error what held this process past its last test, so a runner that forces the exit shows why.</summary>
/// <remarks>
/// The runner forces an exit still pending 11 seconds after the run and shows only a failing process's output, so a line
/// is written only past <see cref="_worthSaying"/>: for the wait on foreground threads before the exit handlers, and for
/// the temporary folder's release, which this first handler runs itself so that the release's own handler finds it done.
/// </remarks>
internal static class ExitTiming
{
    private static readonly TimeSpan _worthSaying = TimeSpan.FromSeconds(1);

    private static long _runEnded;

#pragma warning disable CA2255
    [ModuleInitializer]
#pragma warning restore CA2255
    internal static void Start() => AppDomain.CurrentDomain.ProcessExit += (_, _) => TimeTheExit();

    private static void TimeTheExit()
    {
        var runEnded = Volatile.Read(ref _runEnded);
        if (runEnded != 0)
        {
            Say("foreground threads held the exit handlers back", Stopwatch.GetElapsedTime(runEnded));
        }

        // ProcessTemporaryDirectory registers the release as its exit handler and exposes nothing else to run it by.
        if (typeof(ProcessTemporaryDirectory).GetMethod("Release", BindingFlags.NonPublic | BindingFlags.Static) is { } release)
        {
            var started = Stopwatch.GetTimestamp();
            release.Invoke(null, null);
            Say("ProcessTemporaryDirectory.Release", Stopwatch.GetElapsedTime(started));
        }
    }

    private static void Say(string what, TimeSpan took)
    {
        if (took > _worthSaying)
        {
            Console.Error.WriteLine(string.Create(CultureInfo.InvariantCulture, $"[exit] {what}: {took.TotalSeconds:F1} s"));
        }
    }

    /// <summary>Disposed once the assembly's last test has run.</summary>
    public sealed class RunEnd : IDisposable
    {
        public void Dispose() => Volatile.Write(ref _runEnded, Stopwatch.GetTimestamp());
    }
}
