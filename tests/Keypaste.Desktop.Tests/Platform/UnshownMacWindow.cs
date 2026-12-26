using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Keypaste.Desktop.Platform;
using Keypaste.Desktop.Views.Cards;
using Keypaste.Desktop.Views.Shell;
using Xunit;

namespace Keypaste.Desktop.Tests.Platform;

/// <summary>
/// Makes the app's windows in a copy of this test process, never shows them, and prints what macOS made of them: where the main window's buttons are
/// after each change, what the unlock card is, or how the main window is covered. AppKit makes
/// windows only on a process's first thread, which a test never has, and this runs there before the test runner starts.
/// </summary>
internal static class UnshownMacWindow
{
    /// <summary>The variable that makes a copy of this process print the window and end, instead of running tests.</summary>
    internal const string Variable = "KEYPASTE_TESTS_UNSHOWN_MAC_WINDOW";

    /// <summary>The variable's value that asks for the unlock card, in place of the main window.</summary>
    internal const string Card = "card";

    /// <summary>The variable's value that asks how the main window is covered, in place of where its buttons are.</summary>
    internal const string Cover = "cover";

    private const string _objc = "/usr/lib/libobjc.A.dylib";

    /// <summary>Where the buttons are after a step: each one's left edge and middle from the window's top left corner, close first.</summary>
    internal sealed record Reading(string Step, double WindowWidth, double Zoom, double ButtonWidth, double[] Left, double[] Middle);

    /// <summary>What macOS made of each window: whether it observes the main one through a class of its own, and which are panels.</summary>
    internal sealed record Made(bool Observed, bool MainIsPanel, bool CardIsPanel, bool NextIsPanel);

    /// <summary>How many layers the main window's content has before it is covered, while it is and after.</summary>
    internal sealed record Layers(int Before, int Covered, int After);

    /// <summary>Runs a copy of this process, which prints one line of JSON for each thing it made.</summary>
    /// <param name="asked">The variable's value.</param>
    /// <param name="host">The program to run: this process's own, or this project's under another SDK.</param>
    internal static async Task<List<string>> AskAsync(string asked, string host)
    {
        var start = new ProcessStartInfo(host) { RedirectStandardOutput = true, RedirectStandardError = true };

        if (Path.GetFileNameWithoutExtension(host) == "dotnet")
        {
            start.ArgumentList.Add(typeof(UnshownMacWindow).Assembly.Location);
        }

        start.Environment[Variable] = asked;
        start.Environment["DOTNET_ROOT"] = Path.GetFullPath(Path.Combine(RuntimeEnvironment.GetRuntimeDirectory(), "..", "..", ".."));

        using var process = Process.Start(start)!;
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        limit.CancelAfter(TimeSpan.FromSeconds(60));

        try
        {
            var said = process.StandardOutput.ReadToEndAsync(limit.Token);
            var errors = process.StandardError.ReadToEndAsync(limit.Token);
            await process.WaitForExitAsync(limit.Token);

            Assert.True(process.ExitCode == 0, await errors);
            return [.. (await said).Split('\n', StringSplitOptions.RemoveEmptyEntries).Where(line => line.StartsWith('{'))];
        }
        finally
        {
            if (!process.HasExited)
            {
                process.Kill();
            }
        }
    }

    /// <summary>This project's own program, stamped by the script that stamps the app and signed again, since that breaks the signature. The caller deletes it.</summary>
    internal static async Task<string> StampAsync()
    {
        var assembly = typeof(UnshownMacWindow).Assembly.Location;
        var folder = Path.GetDirectoryName(assembly)!;
        var work = Directory.CreateTempSubdirectory("keypaste-stamp-").FullName;

        try
        {
            var app = Path.Combine(work, "keypaste-app");
            File.Copy(Path.ChangeExtension(assembly, null), app);
            File.Copy(Directory.EnumerateFiles(folder, "libAvaloniaNative.dylib", SearchOption.AllDirectories).First(), Path.Combine(work, "libAvaloniaNative.dylib"));
            await RunAsync(Path.Combine(RepoRoot(), "scripts", "macos-app-sdk.sh"), "set", work);
            await RunAsync("codesign", "--force", "--sign", "-", app);

            // A .NET program finds its assembly beside it.
            var host = Path.Combine(folder, $"stamped-{Guid.NewGuid():N}");
            File.Move(app, host);
            return host;
        }
        finally
        {
            Directory.Delete(work, recursive: true);
        }
    }

    private static async Task RunAsync(string program, params string[] arguments)
    {
        using var process = Process.Start(new ProcessStartInfo(program, arguments) { RedirectStandardError = true })!;
        var errors = await process.StandardError.ReadToEndAsync(TestContext.Current.CancellationToken);
        await process.WaitForExitAsync(TestContext.Current.CancellationToken);
        Assert.True(process.ExitCode == 0, $"{Path.GetFileName(program)}: {errors}");
    }

    private static string RepoRoot()
    {
        var folder = new DirectoryInfo(AppContext.BaseDirectory);

        while (folder is not null && !Directory.Exists(Path.Combine(folder.FullName, "scripts")))
        {
            folder = folder.Parent;
        }

        return folder!.FullName;
    }

    [ModuleInitializer]
    internal static void Run()
    {
        if (Environment.GetEnvironmentVariable(Variable) is not { } asked)
        {
            return;
        }

        _ = Desktop.Program.BuildAvaloniaApp()
            .With(new MacOSPlatformOptions { ShowInDock = false, DisableDefaultApplicationMenuItems = true })
            .SetupWithoutStarting();

        if (asked == Card)
        {
            MakeCard();
            Environment.Exit(0);
        }

        if (asked == Cover)
        {
            CoverMain();
            Environment.Exit(0);
        }

        var window = new MainWindow();
        var native = window.TryGetPlatformHandle()!.Handle;

        Read("made", window, native);
        Resize(native, 1300, 860);
        Read("resized", window, native);
        InterfaceZoom.Set(200);
        Read("text at 200%", window, native);
        Resize(native, 1000, 700);
        Read("text at 200%, resized", window, native);
        InterfaceZoom.Set(100);
        Read("text back at 100%", window, native);
        window.FlowDirection = FlowDirection.RightToLeft;
        Read("right to left", window, native);
        Resize(native, 1200, 800);
        Read("right to left, resized", window, native);

        Environment.Exit(0);
    }

    private static void MakeCard()
    {
        var main = new MainWindow();
        var card = UnlockCardWindow.MadeFor(new MacWindowKeyboard(), form: null, TimeProvider.System);
        var next = new Window();

        Console.WriteLine(JsonSerializer.Serialize(new Made(
            Marshal.PtrToStringUTF8(ClassNameOf(NativeOf(main)))!.StartsWith("NSKVO", StringComparison.Ordinal),
            MacWindowKeyboard.IsPanel(NativeOf(main)),
            MacWindowKeyboard.IsPanel(NativeOf(card)),
            MacWindowKeyboard.IsPanel(NativeOf(next)))));
        card.Close();
        GC.KeepAlive(main);
        GC.KeepAlive(next);
    }

    private static void CoverMain()
    {
        var main = new MainWindow();
        var held = Send(Send(NativeOf(main), Selector("contentView")), Selector("layer"));
        int Count() => (int)Send(Send(held, Selector("sublayers")), Selector("count"));
        var cover = new MacWindowCover();

        var before = Count();
        cover.Cover(main, true);
        var covered = Count();
        cover.Cover(main, false);
        Console.WriteLine(JsonSerializer.Serialize(new Layers(before, covered, Count())));
    }

    private static nint NativeOf(Window window) => window.TryGetPlatformHandle()!.Handle;

    private static void Read(string step, MainWindow window, nint native)
    {
        _ = Send(native, Selector("layoutIfNeeded"));
        var frame = Rect(native, "frame");
        var buttons = Enumerable.Range(0, 3)
            .Select(kind => Send(native, Selector("standardWindowButton:"), kind))
            .Select(button => (Frame: Rect(button, "frame"), Bar: Rect(Send(button, Selector("superview")), "frame"), Holder: Rect(Send(Send(button, Selector("superview")), Selector("superview")), "frame")))
            .Select(each => (Left: each.Holder.X + each.Bar.X + each.Frame.X, Middle: frame.Height - (each.Holder.Y + each.Bar.Y + each.Frame.Y + (each.Frame.Height / 2)), each.Frame.Width))
            .ToList();

        Console.WriteLine(JsonSerializer.Serialize(new Reading(step, frame.Width, InterfaceZoom.Factor, buttons[0].Width, [.. buttons.Select(button => button.Left)], [.. buttons.Select(button => button.Middle)])));
        GC.KeepAlive(window);
    }

    private static void Resize(nint native, double width, double height) =>
        SetFrame(native, Selector("setFrame:display:"), new MacWindowButtons.CgRect(0, 0, width, height), 0);

    private static MacWindowButtons.CgRect Rect(nint receiver, string name)
    {
        if (RuntimeInformation.ProcessArchitecture == Architecture.Arm64)
        {
            return SendForRect(receiver, Selector(name));
        }

        SendForRectStret(out var rect, receiver, Selector(name));
        return rect;
    }

    private static nint Selector(string name) => RegisterName(System.Text.Encoding.UTF8.GetBytes(name + '\0'));

    [DllImport(_objc, EntryPoint = "object_getClassName")]
    private static extern nint ClassNameOf(nint instance);

    [DllImport(_objc, EntryPoint = "sel_registerName")]
    private static extern nint RegisterName(byte[] name);

    [DllImport(_objc, EntryPoint = "objc_msgSend")]
    private static extern nint Send(nint receiver, nint selector);

    [DllImport(_objc, EntryPoint = "objc_msgSend")]
    private static extern nint Send(nint receiver, nint selector, nint argument);

    [DllImport(_objc, EntryPoint = "objc_msgSend")]
    private static extern void SetFrame(nint receiver, nint selector, MacWindowButtons.CgRect frame, nint display);

    [DllImport(_objc, EntryPoint = "objc_msgSend")]
    private static extern MacWindowButtons.CgRect SendForRect(nint receiver, nint selector);

    [DllImport(_objc, EntryPoint = "objc_msgSend_stret")]
    private static extern void SendForRectStret(out MacWindowButtons.CgRect rect, nint receiver, nint selector);
}
