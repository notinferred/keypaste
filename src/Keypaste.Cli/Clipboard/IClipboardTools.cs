using System.ComponentModel;
using System.Diagnostics;
using System.Text;

namespace Keypaste.Cli.Clipboard;

/// <summary>Starts the clipboard tools a Linux desktop has, as a seam.</summary>
internal interface IClipboardTools
{
    /// <summary>Starts <paramref name="tool"/>, writes <paramref name="input"/> to its standard input and closes it.</summary>
    /// <remarks>What is copied goes in <paramref name="input"/>, never in <paramref name="arguments"/>, which any user can read in <c>/proc</c>.</remarks>
    /// <returns>The running tool, or null when it is not installed.</returns>
    IClipboardTool? Start(string tool, IReadOnlyList<string> arguments, string? input);
}

/// <summary>A clipboard tool that was started.</summary>
internal interface IClipboardTool
{
    /// <summary>Its exit code, 128 and the signal's number when a signal ended it, or null while it runs.</summary>
    int? ExitCode { get; }

    /// <summary>What it has written to standard output, all of it once it has exited.</summary>
    string Output { get; }

    /// <summary>What it has written to standard error, all of it once it has exited.</summary>
    string Error { get; }

    /// <summary>Waits for it to exit, for at most <paramref name="limit"/>.</summary>
    bool WaitForExit(TimeSpan limit);

    /// <summary>Ends it.</summary>
    void Kill();
}

/// <summary>The tools on <c>PATH</c>, which have no fixed place on Linux.</summary>
/// <remarks>
/// Not Core's process runner, which reads a tool's output to its end: a tool that copies leaves a process holding those pipes
/// until the next copy, so every copy would wait out that read's time limit.
/// </remarks>
internal sealed class SystemClipboardTools : IClipboardTools
{
    /// <inheritdoc/>
    public IClipboardTool? Start(string tool, IReadOnlyList<string> arguments, string? input)
    {
        var info = new ProcessStartInfo(tool, arguments)
        {
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardInputEncoding = new UTF8Encoding(false),
        };

        try
        {
            return Process.Start(info) is { } process ? new RunningTool(process, input) : null;
        }
        catch (Win32Exception)
        {
            return null;
        }
    }

    private sealed class RunningTool : IClipboardTool
    {
        // A process a tool left behind can hold its pipes open after it exits.
        private static readonly TimeSpan _lastWords = TimeSpan.FromSeconds(1);

        private readonly Process _process;
        private readonly StringBuilder _output = new();
        private readonly StringBuilder _error = new();
        private readonly Task _outputEnds;
        private readonly Task _errorEnds;

        internal RunningTool(Process process, string? input)
        {
            _process = process;
            _outputEnds = KeepAsync(process.StandardOutput, _output);
            _errorEnds = KeepAsync(process.StandardError, _error);

            try
            {
                process.StandardInput.Write(input);
                process.StandardInput.Close();
            }
            catch (IOException)
            {
                // It ended without reading, and its exit code says why.
            }
        }

        public int? ExitCode => _process.HasExited ? _process.ExitCode : null;

        public string Output => Kept(_output, _outputEnds);

        public string Error => Kept(_error, _errorEnds);

        public bool WaitForExit(TimeSpan limit) => _process.WaitForExit(limit);

        public void Kill()
        {
            try
            {
                _process.Kill();
            }
            catch (InvalidOperationException)
            {
                // It has already exited.
            }
        }

        private string Kept(StringBuilder text, Task ends)
        {
            if (_process.HasExited)
            {
                ends.Wait(_lastWords);
            }

            lock (text)
            {
                return text.ToString();
            }
        }

        private static async Task KeepAsync(StreamReader from, StringBuilder into)
        {
            var buffer = new char[256];

            while (await from.ReadAsync(buffer).ConfigureAwait(false) is > 0 and var read)
            {
                lock (into)
                {
                    into.Append(buffer, 0, read);
                }
            }
        }
    }
}
