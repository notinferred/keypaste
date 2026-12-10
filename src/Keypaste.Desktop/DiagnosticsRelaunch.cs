#pragma warning disable RS0030 // The app's one start of itself: the same program, given its own arguments.
using System.Collections;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;

namespace Keypaste.Desktop;

/// <summary>Starts the Windows or Linux app again with .NET's diagnostics port off, which would let any process of the same user read the unlocked vault.</summary>
/// <remarks>
/// The runtime reads <c>DOTNET_EnableDiagnostics</c> only from its environment, as it starts. The macOS bundle sets it, and
/// nothing else can: the MSI's shortcut, Run key and file type's command carry no environment, and on Linux the start at
/// login, the <c>keypaste:</c> link handler and an unpacked or packaged copy name the program itself. On Linux the
/// process replaces itself, keeping its process ID, terminal and signals; Windows has no such call, so it starts a child and
/// waits for it.
/// </remarks>
internal static class DiagnosticsRelaunch
{
    internal const string Variable = "DOTNET_EnableDiagnostics";

    /// <summary>Set beside <see cref="Variable"/> by a relaunch, so the relaunched app knows the setting is its own and not the person's.</summary>
    internal const string Marker = "KEYPASTE_DIAGNOSTICS_RELAUNCHED";

    private const string _windowsApp = "keypaste-app.exe";

    private const string _linuxApp = "keypaste-app";

    /// <summary>Whether a start must relaunch: the variable is unset, which a relaunch never leaves it, and the process is keypaste-app itself rather than a host running it.</summary>
    /// <param name="setting">The variable's value, null when unset; any value, <c>1</c> included, is kept as the person's own.</param>
    /// <param name="processPath">The running executable.</param>
    /// <param name="windows">Whether this is Windows, whose file names ignore case and end in <c>.exe</c>; otherwise Linux.</param>
    internal static bool IsNeeded(string? setting, string? processPath, bool windows) =>
        setting is null
        && (windows
            ? string.Equals(Path.GetFileName(processPath?.Replace('\\', '/')), _windowsApp, StringComparison.OrdinalIgnoreCase)
            : string.Equals(Path.GetFileName(processPath), _linuxApp, StringComparison.Ordinal));

    /// <summary>The relaunched app's environment: this one's, with the port off and the marker that says this relaunch turned it off.</summary>
    /// <param name="current">This process's variables.</param>
    internal static IReadOnlyDictionary<string, string> EnvironmentFor(IDictionary current)
    {
        ArgumentNullException.ThrowIfNull(current);

        var environment = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (DictionaryEntry entry in current)
        {
            if (entry.Key is string name && entry.Value is string value)
            {
                environment[name] = value;
            }
        }

        environment[Variable] = "0";
        environment[Marker] = "1";
        return environment;
    }

    /// <summary>
    /// In a relaunched app, takes the setting and its marker out of the environment once the runtime has read them, so the
    /// programs the app starts get the environment the person gave it; a setting the person made stays.
    /// </summary>
    /// <param name="read">Reads a variable.</param>
    /// <param name="write">Sets a variable, or removes it given null.</param>
    /// <returns>Whether this was a relaunched app.</returns>
    internal static bool ForgetOwnSetting(Func<string, string?> read, Action<string, string?> write)
    {
        ArgumentNullException.ThrowIfNull(read);
        ArgumentNullException.ThrowIfNull(write);

        if (read(Marker) != "1")
        {
            return false;
        }

        write(Variable, null);
        write(Marker, null);
        return true;
    }

    /// <summary>
    /// Replaces this process with <paramref name="program"/> and <paramref name="args"/>, the port off, after removing the
    /// diagnostics socket this start's runtime made, which no runtime would remove once the process image is gone.
    /// </summary>
    /// <returns>Only when the program could not be started: null, so this start runs as before.</returns>
    [SupportedOSPlatform("linux")]
    internal static int? Replace(string program, string[] args)
    {
        try
        {
            foreach (var socket in Directory.GetFiles(Path.GetTempPath(), string.Concat("dotnet-diagnostic-", Decimal(Environment.ProcessId), "-*-socket")))
            {
                File.Delete(socket);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // A socket left behind holds no vault: nothing answers on it once this image is replaced.
        }

        // Each array ends in a null pointer, as execve reads them; the strings are freed only if it returns, having failed.
        // An argument whose bytes were not UTF-8 reaches the relaunch with U+FFFD in their place, as .NET decoded it.
        var argv = Utf8Pointers([program, .. args]);
        var envp = Utf8Pointers([.. EnvironmentFor(Environment.GetEnvironmentVariables()).Select(pair => string.Concat(pair.Key, "=", pair.Value))]);
        try
        {
            _ = Exec(Encoding.UTF8.GetBytes(program + "\0"), argv, envp);
            return null;
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
            return null;
        }
        finally
        {
            Array.ForEach(argv, Marshal.FreeCoTaskMem);
            Array.ForEach(envp, Marshal.FreeCoTaskMem);
        }
    }

    /// <summary>Runs <paramref name="program"/> with <paramref name="args"/> and the port off, in this working directory, passing it the right to the foreground, and waits for it.</summary>
    /// <returns>Its exit code, or null when it could not be started, so this start runs as before.</returns>
    [SupportedOSPlatform("windows")]
    internal static int? Run(string program, string[] args)
    {
        // Redirecting input alone makes .NET hand the child this process's own output and error, which --version and --selftest write to.
        var start = new ProcessStartInfo(program) { UseShellExecute = false, RedirectStandardInput = true };
        foreach (var argument in args)
        {
            start.ArgumentList.Add(argument);
        }

        start.Environment[Variable] = "0";
        start.Environment[Marker] = "1";

        try
        {
            using var child = Process.Start(start);
            if (child is null)
            {
                return null;
            }

            WindowsForeground.LetProcessTakeIt(child.Id);
            child.StandardInput.Close();
            child.WaitForExit();
            return child.ExitCode;
        }
        catch (Win32Exception)
        {
            return null;
        }
    }

    // Formatting a number reads a culture, and without ICU that ends the process if IcuFallback has not run.
    private static string Decimal(int value)
    {
        Span<char> digits = stackalloc char[10];
        var start = digits.Length;
        do
        {
            digits[--start] = (char)('0' + (value % 10));
            value /= 10;
        }
        while (value > 0);

        return new string(digits[start..]);
    }

    private static nint[] Utf8Pointers(string[] values) => [.. values.Select(Marshal.StringToCoTaskMemUTF8), 0];

    [DllImport("libc", EntryPoint = "execve", SetLastError = true)]
    private static extern int Exec(byte[] nulTerminatedPath, nint[] argv, nint[] envp);
}
