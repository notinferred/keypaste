using System.IO.Pipes;
using Avalonia;
using Avalonia.Threading;
using Keypaste.Core;
using Keypaste.Core.Browser;
using Keypaste.Core.Home;
using Keypaste.Desktop.Clipboard;
using Keypaste.Desktop.Platform;
using Keypaste.Desktop.Theme.Tokens;
using Keypaste.Desktop.ViewModels.Generator;
using Keypaste.Desktop.Views.Generator;
using Keypaste.Messages.Ipc;
using Keypaste.Model;

namespace Keypaste.AppDriver;

/// <summary>
/// The app's real generator window on a real screen, opened for a page by a host the browser started, as the relay does: whether it gets the
/// keyboard, and closed on a line of standard input so the page can say whether it has it back (scripts/check-generator-window.js).
/// </summary>
internal static class ShownGenerator
{
    internal const string PipeVariable = "KEYPASTE_DRIVER_GENERATOR_PIPE";

    private static readonly TimeSpan _taking = TimeSpan.FromSeconds(5);

    /// <summary>The host's part: lets the process with the window come in front, then asks for the window.</summary>
    internal static async Task<int> PressAsync()
    {
        using var pipe = new NamedPipeClientStream(".", Pipe(), PipeDirection.Out, PipeOptions.Asynchronous);
        await pipe.ConnectAsync(5000).ConfigureAwait(false);
        ForegroundRight.PassTo(pipe);
        await pipe.WriteAsync(new byte[] { 1 }).ConfigureAwait(false);
        await pipe.FlushAsync().ConfigureAwait(false);

        // The browser ends its host by closing standard input.
        using var input = Console.OpenStandardInput();
        await input.CopyToAsync(Stream.Null).ConfigureAwait(false);
        return 0;
    }

    /// <summary>The app's part, on the thread the process started on, as macOS asks of windows.</summary>
    internal static int Run()
    {
        _ = AppBuilder.Configure<Desktop.App>()
            .UsePlatformDetect()
            .With(new MacOSPlatformOptions { ShowInDock = false, DisableDefaultApplicationMenuItems = true })
            .WithBundledFonts()
            .SetupWithoutStarting();

        using var over = new CancellationTokenSource();
        _ = AnswerAsync(over);
        Dispatcher.UIThread.MainLoop(over.Token);
        return 0;
    }

    private static async Task AnswerAsync(CancellationTokenSource over)
    {
        try
        {
            IWindowKeyboard keyboard = OperatingSystem.IsMacOS() ? new MacWindowKeyboard() : new SystemWindowKeyboard();
            var generators = new Generators();
            using var windows = new GeneratorWindows(generators, () => null, keyboard: keyboard);
            using var clipboard = new ClipboardCountdown(NoClipboard.Instance, TimeProvider.System);
            using var pipe = new NamedPipeServerStream(Pipe(), PipeDirection.In, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
            Console.Out.WriteLine("ready");
            await pipe.WaitForConnectionAsync().ConfigureAwait(true);
            _ = await pipe.ReadAsync(new byte[1]).ConfigureAwait(true);

            _ = WebOrigin.TryRead("https://shop.example/", out var origin, out _);
            _ = PagePasswordRules.TryRead(origin!.Host, string.Empty, null, null, string.Empty, out var limits, out _);
            using var page = new PageGenerator("check", "Chrome", origin, VaultIdentity.Of(Path.GetTempPath(), Path.Combine(Path.GetTempPath(), "none.kdbx")), limits!, TimeProvider.System);
            // The window owns it once open; CA2000 cannot see that handoff.
#pragma warning disable CA2000
            generators.Open(new GeneratorWindowViewModel(
                generators,
                clipboard,
                _ => Task.FromResult<string?>(null),
                new GeneratorUse(new GeneratorPlace("globe", page.Site, "in Chrome"), _ => false) { Page = page }));
#pragma warning restore CA2000

            var until = DateTime.UtcNow + _taking;

            while (windows.Window is { } waiting && !keyboard.Holds(waiting) && DateTime.UtcNow < until)
            {
                await Task.Delay(100).ConfigureAwait(true);
            }

            Console.Out.WriteLine($"window keyboard={windows.Window is { } window && keyboard.Holds(window)}");
            await Task.Run(Console.In.ReadLine).ConfigureAwait(true);
            generators.Close();
            Console.Out.WriteLine("closed");

            // Stays up as the app does, so its ending is not what gives the keyboard back.
            await Task.Run(Console.In.ReadLine).ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"generator window failed: {ex}");
        }
        finally
        {
            await over.CancelAsync().ConfigureAwait(true);
        }
    }

    private static string Pipe() => Environment.GetEnvironmentVariable(PipeVariable) ?? throw new DriverException($"{PipeVariable} is unset");
}
