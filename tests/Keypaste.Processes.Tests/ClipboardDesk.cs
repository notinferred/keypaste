using System.Diagnostics;
using Xunit;

namespace Keypaste.Processes.Tests;

/// <summary>A desktop's clipboard as the programs beside keypaste reach it.</summary>
/// <remarks>
/// On Linux each desk is a display of its own, so any machine with the tools can use it. macOS and Windows have one clipboard a
/// user, which is the person's, so there only a CI runner's is used.
/// </remarks>
internal abstract class ClipboardDesk : IDisposable
{
    /// <summary>What a program needs in its environment to be on this desk.</summary>
    internal Dictionary<string, string> Environment { get; } = [];

    /// <summary>The kinds of desk a test runs on, those of other systems included, which skip.</summary>
    public static TheoryData<string> Kinds { get; } = ["xclip", "xsel", "wayland", "macos", "windows"];

    /// <summary>The kinds whose keypaste a signal can reach.</summary>
    public static TheoryData<string> UnixKinds { get; } = ["xclip", "xsel", "wayland", "macos"];

    internal static ClipboardDesk Open(string kind) => kind switch
    {
        "xclip" or "xsel" => new X11Desk(kind),
        "wayland" => new WaylandDesk(),
        "macos" => new MacDesk(),
        _ => new WindowsDesk(),
    };

    internal abstract void CopyText(string text);

    /// <summary>Copies something that is not text: an image, or a file.</summary>
    internal abstract void CopyImage();

    /// <summary>The text on the clipboard, empty when it holds none.</summary>
    internal abstract string Text();

    internal abstract bool HasImage();

    public abstract void Dispose();

    protected static void Only(bool here, string otherwise)
    {
        if (!here)
        {
            Assert.Skip(otherwise);
        }
    }

    /// <summary>Skips on Linux without the programs, or fails where <c>KEYPASTE_CLIPBOARD_TOOLS</c> says they were installed.</summary>
    protected static void OnlyWith(params string[] programs)
    {
        Only(OperatingSystem.IsLinux(), "It needs Linux.");

        var missing = programs.Distinct().Where(program => !Installed(program)).ToArray();
        if (missing.Length > 0 && System.Environment.GetEnvironmentVariable("KEYPASTE_CLIPBOARD_TOOLS") == "required")
        {
            Assert.Fail($"KEYPASTE_CLIPBOARD_TOOLS requires {string.Join(", ", missing)}, not found on PATH.");
        }

        Only(missing.Length == 0, $"It needs {string.Join(", ", missing)}.");
    }

    protected static bool OnRunner => System.Environment.GetEnvironmentVariable("GITHUB_ACTIONS") == "true";

    protected static bool Installed(string program) => Find(program) is not null;

    /// <summary>Where a program is on this machine's <c>PATH</c>, or null.</summary>
    protected static string? Find(string program) =>
        (System.Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator).Select(folder => Path.Combine(folder, program)).FirstOrDefault(File.Exists);

    /// <summary>Runs a program to its end; one that leaves a process holding its output is only waited for.</summary>
    protected (int Exit, string Output) Run(string program, string[] arguments, byte[]? input = null, bool leavesOne = false)
    {
        var start = new ProcessStartInfo(program, arguments) { RedirectStandardInput = true, RedirectStandardOutput = !leavesOne, UseShellExecute = false };
        foreach (var (name, value) in Environment)
        {
            start.Environment[name] = value;
        }

        using var process = Process.Start(start)!;
        process.StandardInput.BaseStream.Write(input ?? []);
        process.StandardInput.Close();
        var output = leavesOne ? "" : process.StandardOutput.ReadToEnd();
        Assert.True(process.WaitForExit(RunningProcess.Wait), $"{program} did not exit");
        return (process.ExitCode, output);
    }

    /// <summary>An X server of its own, with <c>xclip</c> as the other program and one tool for keypaste to find.</summary>
    private sealed class X11Desk : ClipboardDesk
    {
        private readonly Process _server;
        private readonly string _path;

        internal X11Desk(string tool)
        {
            OnlyWith("Xvfb", "xclip", tool);
            _path = Directory.CreateTempSubdirectory("keypaste-tool-").FullName;
            File.CreateSymbolicLink(Path.Combine(_path, tool), Find(tool)!);
            Environment["PATH"] = _path;
            _server = Process.Start(new ProcessStartInfo("Xvfb", ["-displayfd", "1", "-screen", "0", "640x480x24", "-nolisten", "tcp", "-noreset"]) { RedirectStandardOutput = true })!;
            Environment["DISPLAY"] = $":{_server.StandardOutput.ReadLine()}";
            Environment["WAYLAND_DISPLAY"] = "";
        }

        internal override void CopyText(string text) =>
            Run("xclip", ["-selection", "clipboard", "-in"], System.Text.Encoding.UTF8.GetBytes(text), leavesOne: true);

        internal override void CopyImage() =>
            Run("xclip", ["-selection", "clipboard", "-t", "image/png", "-in"], [0x89, 0x50, 0x4e, 0x47], leavesOne: true);

        internal override string Text() => Run("xclip", ["-selection", "clipboard", "-out"]).Output;

        internal override bool HasImage() =>
            Run("xclip", ["-selection", "clipboard", "-out", "-t", "TARGETS"]).Output.Contains("image/png", StringComparison.Ordinal);

        public override void Dispose()
        {
            End(_server);
            Directory.Delete(_path, recursive: true);
        }
    }

    /// <summary>A Wayland compositor of its own without a screen, with <c>wl-copy</c> as the other program.</summary>
    private sealed class WaylandDesk : ClipboardDesk
    {
        private readonly string _runtime;
        private readonly Process _compositor;

        internal WaylandDesk()
        {
            OnlyWith("sway", "wl-copy", "wl-paste");
            _runtime = Directory.CreateTempSubdirectory("keypaste-wayland-").FullName;
            var config = Path.Combine(_runtime, "config");
            File.WriteAllText(config, "xwayland disable\n");
            Environment["XDG_RUNTIME_DIR"] = _runtime;
            Environment["DISPLAY"] = "";

            var start = new ProcessStartInfo("sway", ["--config", config]);
            start.Environment["XDG_RUNTIME_DIR"] = _runtime;
            start.Environment["WLR_BACKENDS"] = "headless";
            start.Environment["WLR_LIBINPUT_NO_DEVICES"] = "1";
            start.Environment["WLR_RENDERER"] = "pixman";
            start.Environment.Remove("WAYLAND_DISPLAY");
            _compositor = Process.Start(start)!;

            var waited = Stopwatch.StartNew();
            string? socket;
            while ((socket = Directory.EnumerateFiles(_runtime, "wayland-*").FirstOrDefault(file => !file.EndsWith(".lock", StringComparison.Ordinal))) is null)
            {
                Assert.True(!_compositor.HasExited && waited.Elapsed < RunningProcess.Wait, "sway did not start");
                Thread.Sleep(50);
            }

            Environment["WAYLAND_DISPLAY"] = Path.GetFileName(socket);
        }

        internal override void CopyText(string text) =>
            Run("wl-copy", ["--type", "text/plain"], System.Text.Encoding.UTF8.GetBytes(text), leavesOne: true);

        internal override void CopyImage() => Run("wl-copy", ["--type", "image/png"], [0x89, 0x50, 0x4e, 0x47], leavesOne: true);

        internal override string Text() => Run("wl-paste", ["--no-newline"]).Output;

        internal override bool HasImage() => Run("wl-paste", ["--list-types"]).Output.Contains("image/png", StringComparison.Ordinal);

        public override void Dispose()
        {
            End(_compositor);
            Directory.Delete(_runtime, recursive: true);
        }
    }

    private sealed class MacDesk : ClipboardDesk
    {
        internal MacDesk() => Only(OperatingSystem.IsMacOS() && OnRunner, "It replaces what is on a Mac's clipboard, so only a CI runner's is used.");

        public override void Dispose()
        {
        }

        internal override void CopyText(string text) => Script($"pb.clearContents; pb.setStringForType('{text}', 'public.utf8-plain-text')");

        internal override void CopyImage() => Script("pb.clearContents; pb.setDataForType($('png').dataUsingEncoding(4), 'public.png')");

        internal override string Text() => Script("ObjC.unwrap(pb.stringForType('public.utf8-plain-text')) || ''");

        internal override bool HasImage() => Script("pb.types.containsObject('public.png')") == "true";

        private string Script(string script)
        {
            var (exit, output) = Run("/usr/bin/osascript", ["-l", "JavaScript", "-e", $"ObjC.import('AppKit'); const pb = $.NSPasteboard.generalPasteboard; {script}"]);
            Assert.Equal(0, exit);
            return output.TrimEnd('\n');
        }
    }

    private sealed class WindowsDesk : ClipboardDesk
    {
        internal WindowsDesk() => Only(OperatingSystem.IsWindows() && OnRunner, "It replaces what is on the Windows clipboard, so only a CI runner's is used.");

        public override void Dispose()
        {
        }

        internal override void CopyText(string text) => PowerShell($"[Windows.Forms.Clipboard]::SetText('{text}')");

        internal override void CopyImage() => PowerShell("[Windows.Forms.Clipboard]::SetImage((New-Object Drawing.Bitmap 2, 2))");

        internal override string Text() => PowerShell("[Console]::Out.Write([Windows.Forms.Clipboard]::GetText())");

        internal override bool HasImage() => PowerShell("[Console]::Out.Write([Windows.Forms.Clipboard]::ContainsImage())") == "True";

        private string PowerShell(string script)
        {
            var (exit, output) = Run("powershell.exe", ["-NoProfile", "-NonInteractive", "-STA", "-Command", $"Add-Type -AssemblyName System.Windows.Forms, System.Drawing; {script}"]);
            Assert.Equal(0, exit);
            return output;
        }
    }

    private static void End(Process server)
    {
        if (!server.HasExited)
        {
            server.Kill(entireProcessTree: true);
            server.WaitForExit();
        }

        server.Dispose();
    }
}
