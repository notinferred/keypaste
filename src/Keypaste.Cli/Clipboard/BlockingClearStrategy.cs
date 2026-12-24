using System.Globalization;
using System.Runtime.InteropServices;
using Keypaste.Core.Clipboard;

namespace Keypaste.Cli.Clipboard;

/// <summary>
/// Waits in the foreground, then clears the clipboard if it still holds keypaste's copy.
/// </summary>
/// <remarks>
/// <para>
/// The known cost, stated here rather than discovered later: <b>this holds the terminal for the
/// whole delay</b>, so <c>keypaste get x | foo</c> makes <c>foo</c> wait. That is precisely the
/// complaint against <c>keepassxc-cli clip</c> (upstream issue #3855). Status goes to stderr so
/// piping still <i>works</i>; it does not make it fast. <c>--timeout 0</c> skips the wait
/// entirely, and <see cref="IClipboardClearStrategy"/> is where a detached implementation goes.
/// </para>
/// <para>
/// <b>What no design here survives: SIGKILL.</b> <c>kill -9</c>, End Task, a power cut or an OOM
/// kill leaves the password on the clipboard until something overwrites it.
/// </para>
/// </remarks>
internal sealed class BlockingClearStrategy : IClipboardClearStrategy
{
    private const int _tries = 10;

    // Windows gives a program about five seconds once its terminal closes.
    private static readonly TimeSpan _closingLimit = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan _betweenTries = TimeSpan.FromMilliseconds(200);

    private readonly TimeProvider _clock;
    private readonly Func<Action, IDisposable> _onInterrupt;

    /// <param name="clock">Counts the wait.</param>
    /// <param name="onInterrupt">Calls an action on Ctrl+C and whatever else ends a command, until disposed; a test interrupts by itself.</param>
    internal BlockingClearStrategy(TimeProvider clock, Func<Action, IDisposable>? onInterrupt = null)
    {
        _clock = clock;
        _onInterrupt = onInterrupt ?? (interrupted => new Interrupts(interrupted));
    }

    /// <inheritdoc/>
    public string? ClearAfter(IClipboard clipboard, TimeSpan delay, TextWriter status)
    {
        ArgumentNullException.ThrowIfNull(clipboard);
        ArgumentNullException.ThrowIfNull(status);

        using var over = new ManualResetEventSlim(false);
        using var interrupts = _onInterrupt(over.Set);

        status.WriteLine(string.Format(
            CultureInfo.InvariantCulture,
            "Copied to clipboard. Clearing in {0}s (Ctrl+C to clear now).",
            (int)delay.TotalSeconds));

        Wait(delay, over);
        return TakeBack(clipboard, status);
    }

    /// <summary>Clears keypaste's copy, trying again while the system refuses, and leaves anything copied since.</summary>
    private string? TakeBack(IClipboard clipboard, TextWriter status)
    {
        var began = _clock.GetTimestamp();

        for (var tried = 1; ; tried++)
        {
            // Asked again before each try, since something can be copied between two.
            if (!ClipboardClear.Should(clipboard.IsStillOurs()))
            {
                status.WriteLine("Clipboard changed since the copy; leaving it alone.");
                return null;
            }

            if (clipboard.TryClear(out var error) == ClipboardStatus.Ok)
            {
                status.WriteLine("Clipboard cleared.");
                return null;
            }

            if (tried == _tries || _clock.GetElapsedTime(began) >= _closingLimit)
            {
                return error;
            }

            using var next = new ManualResetEventSlim(false);
            Wait(_betweenTries, next);
        }
    }

    /// <summary>Waits until <paramref name="delay"/> has passed or <paramref name="over"/> is set.</summary>
    private void Wait(TimeSpan delay, ManualResetEventSlim over)
    {
        // TimeProvider rather than Thread.Sleep, so a fake clock makes the wait instant in tests.
        using var timer = _clock.CreateTimer(
            _ => over.Set(),
            null,
            delay,
            System.Threading.Timeout.InfiniteTimeSpan);

        over.Wait();
    }

    /// <summary>Everything that asks a waiting command to end, turned into an early clear.</summary>
    /// <remarks>
    /// Both routes, because neither covers everything: CancelKeyPress catches Ctrl+C and Ctrl+Break, the POSIX registrations
    /// add kill, container stop, systemd, the terminal closing and SSH dropping. A handler only says so, and the clear runs
    /// on the command's own thread.
    /// </remarks>
    private sealed class Interrupts : IDisposable
    {
        private readonly Action _interrupted;
        private readonly List<PosixSignalRegistration> _signals = [];
        private readonly TaskCompletionSource _cleared = new();

        internal Interrupts(Action interrupted)
        {
            _interrupted = interrupted;
            Console.CancelKeyPress += OnCancel;

            foreach (var signal in new[] { PosixSignal.SIGINT, PosixSignal.SIGTERM, PosixSignal.SIGHUP })
            {
                try
                {
                    _signals.Add(PosixSignalRegistration.Create(signal, OnSignal));
                }
                catch (PlatformNotSupportedException)
                {
                    // One fewer route to the same handler is not an error.
                }
            }
        }

        public void Dispose()
        {
            _cleared.SetResult();
            Console.CancelKeyPress -= OnCancel;

            foreach (var registration in _signals)
            {
                registration.Dispose();
            }
        }

        private void OnCancel(object? sender, ConsoleCancelEventArgs e)
        {
            e.Cancel = true;
            _interrupted();
        }

        private void OnSignal(PosixSignalContext context)
        {
            context.Cancel = true;
            _interrupted();

            // Windows ends the program as soon as a handler for its closing terminal returns, cancelled or not.
            if (OperatingSystem.IsWindows() && context.Signal is not PosixSignal.SIGINT)
            {
                _cleared.Task.Wait(_closingLimit);
            }
        }
    }
}
