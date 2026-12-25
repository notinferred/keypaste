using System.Diagnostics;
using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>A mark a person puts on a vault's file or folder to keep it as it is, taken off again on dispose.</summary>
internal sealed class ReadOnlyMark : IDisposable
{
    internal const string File = "file";
    internal const string Locked = "locked";
    internal const string Folder = "folder";

    private const UnixFileMode _ownerOnly = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;

    private readonly Action _undo;
    private bool _off;

    private ReadOnlyMark(Action undo) => _undo = undo;

    /// <summary>Why keypaste says a file with this mark can't be written.</summary>
    internal static string Why(string mark) => mark switch
    {
        File => "the vault file is read-only",
        Locked => "the vault file is locked",
        _ => "the vault's folder is read-only",
    };

    /// <summary>Marks the vault at <paramref name="path"/>, or skips the test where this system has no such mark a test can set.</summary>
    internal static ReadOnlyMark Put(string mark, string path)
    {
        var folder = Path.GetDirectoryName(path)!;

        if (OperatingSystem.IsWindows())
        {
            Assert.SkipUnless(mark == File, "Windows has no such mark a test can set");
            System.IO.File.SetAttributes(path, FileAttributes.ReadOnly);
            return new ReadOnlyMark(() => System.IO.File.SetAttributes(path, FileAttributes.Normal));
        }

        switch (mark)
        {
            case File:
                var held = System.IO.File.GetUnixFileMode(path);
                System.IO.File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.GroupRead | UnixFileMode.OtherRead);
                return new ReadOnlyMark(() =>
                {
                    if (!OperatingSystem.IsWindows())
                    {
                        System.IO.File.SetUnixFileMode(path, held);
                    }
                });
            case Locked when OperatingSystem.IsMacOS():
                Assert.True(Ran("/usr/bin/chflags", "uchg", path));
                return new ReadOnlyMark(() => Ran("/usr/bin/chflags", "nouchg", path));
            case Locked:
                Assert.SkipUnless(Ran("sudo", "-n", "chattr", "+i", path), "this machine can't mark a file immutable without a password");
                return new ReadOnlyMark(() => Ran("sudo", "-n", "chattr", "-i", path));
            default:
                System.IO.File.SetUnixFileMode(folder, UnixFileMode.UserRead | UnixFileMode.UserExecute);
                return new ReadOnlyMark(() =>
                {
                    if (!OperatingSystem.IsWindows())
                    {
                        System.IO.File.SetUnixFileMode(folder, _ownerOnly);
                    }
                });
        }
    }

    public void Dispose()
    {
        if (!_off)
        {
            _off = true;
            _undo();
        }
    }

    private static bool Ran(string program, params string[] arguments)
    {
        try
        {
            using var process = Process.Start(new ProcessStartInfo(program, arguments) { RedirectStandardError = true })!;
            process.WaitForExit();
            return process.ExitCode == 0;
        }
        catch (System.ComponentModel.Win32Exception)
        {
            return false;
        }
    }
}
