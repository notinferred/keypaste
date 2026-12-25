#pragma warning disable RS0030 // The one program the app starts: the platform's opener, handed a web address.
using System.ComponentModel;
using System.Diagnostics;
using Keypaste.Desktop.Session;

namespace Keypaste.Desktop.Platform;

/// <summary>Hands an address to the platform's opener as its one argument, with no shell between, and reports the opener's exit.</summary>
/// <remarks>Avalonia's launcher runs <c>/bin/sh -c "xdg-open ..."</c> on Linux, which adds backslashes and expands <c>$NAME</c>, and on macOS and Linux it reports success before the opener has said whether anything handles the address.</remarks>
internal sealed class OpenerProcess(string opener, TimeSpan patience, bool selectsFiles = false) : IWebLauncher
{
    public static OpenerProcess? ForCurrentPlatform() =>
        OperatingSystem.IsLinux() ? new("xdg-open", TimeSpan.FromSeconds(10))
        : OperatingSystem.IsMacOS() ? new("open", TimeSpan.FromSeconds(10), selectsFiles: true)
        : null;

    public Task<bool> OpenAsync(Uri address) => RunAsync(address.AbsoluteUri);

    // macOS opens a folder named like an app as that app, so there Finder is asked to select the file instead.
    public Task<bool> ShowFileAsync(string path) =>
        selectsFiles ? RunAsync("-R", path)
        : Path.GetDirectoryName(path) is { } folder ? RunAsync(new Uri(folder).AbsoluteUri)
        : Task.FromResult(false);

    private async Task<bool> RunAsync(params string[] arguments)
    {
        var start = new ProcessStartInfo(opener, arguments) { UseShellExecute = false };

        try
        {
            using var process = Process.Start(start);
            if (process is null)
            {
                return false;
            }

            using var waiting = new CancellationTokenSource(patience);
            await process.WaitForExitAsync(waiting.Token).ConfigureAwait(false);
            return process.ExitCode == 0;
        }
        catch (Win32Exception)
        {
            return false;
        }
        catch (OperationCanceledException)
        {
            // An opener that falls back to running the handler in the foreground has started it by now.
            return true;
        }
    }
}
