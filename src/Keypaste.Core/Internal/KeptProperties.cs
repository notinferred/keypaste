using System.Runtime.Versioning;
using System.Security.AccessControl;
using Microsoft.Win32.SafeHandles;

namespace Keypaste.Core.Internal;

/// <summary>What a vault's file has apart from its contents, which a new file in its place would lose: its mode, or on Windows its access rules, hidden mark and encryption, and its creation date.</summary>
/// <remarks>What the system would not say or take is left as the new file has it, since the vault is encrypted either way (T-24).</remarks>
internal sealed class KeptProperties
{
    private UnixFileMode? _mode;
    private DateTime? _created;
    private bool _hidden;
    private byte[]? _access;

    /// <summary>Whether Windows encrypts the file, which a new one is told as it is made.</summary>
    internal bool IsEncrypted { get; private set; }

    /// <summary>What the file at a path has.</summary>
    internal static KeptProperties Of(string path)
    {
        KeptProperties kept = new();

        if (OperatingSystem.IsWindows())
        {
            kept.ReadMarksAndAccess(path);
        }
        else
        {
            kept.ReadMode(path);
        }

        // Linux keeps no creation date a program can set: .NET would date the last write with it.
        if (!OperatingSystem.IsLinux())
        {
            Try(() => kept._created = File.GetCreationTimeUtc(path) is { Year: > 1970 } created ? created : null);
        }

        return kept;
    }

    /// <summary>Gives a file that is still being written what the vault's had.</summary>
    /// <param name="path">The file.</param>
    /// <param name="file">The handle that writes it.</param>
    internal void GiveTo(string path, SafeFileHandle file)
    {
        if (OperatingSystem.IsWindows())
        {
            GiveMarksAndAccess(path);
        }
        else
        {
            GiveMode(file);
        }

        if (_created is { } created)
        {
            Try(() => File.SetCreationTimeUtc(file, created));
        }
    }

    [UnsupportedOSPlatform("windows")]
    private void ReadMode(string path) => Try(() => _mode = File.GetUnixFileMode(path));

    [UnsupportedOSPlatform("windows")]
    private void GiveMode(SafeFileHandle file)
    {
        if (_mode is { } mode)
        {
            Try(() => VaultFiles.SetMode(file, mode));
        }
    }

    [SupportedOSPlatform("windows")]
    private void ReadMarksAndAccess(string path)
    {
        Try(() =>
        {
            var attributes = File.GetAttributes(path);
            _hidden = attributes.HasFlag(FileAttributes.Hidden);
            IsEncrypted = attributes.HasFlag(FileAttributes.Encrypted);
        });

        // The rules alone: reading the audit part takes a privilege, and setting the owner can be refused.
        Try(() => _access = new FileSecurity(Named(path), AccessControlSections.Access).GetSecurityDescriptorBinaryForm());
    }

    [SupportedOSPlatform("windows")]
    private void GiveMarksAndAccess(string path)
    {
        if (_hidden)
        {
            Try(() => File.SetAttributes(path, File.GetAttributes(path) | FileAttributes.Hidden));
        }

        if (_access is { Length: > 0 } access)
        {
            Try(() =>
            {
                // A FileSecurity read from another file sets nothing, so its bytes go into a new one.
                FileSecurity rules = new();
                rules.SetSecurityDescriptorBinaryForm(access, AccessControlSections.Access);
                new FileInfo(Named(path)).SetAccessControl(rules);
            });
        }
    }

    private static string Named(string path) => VaultFiles.ForWindows(Path.GetFullPath(path));

    private static void Try(Action act)
    {
        try
        {
            act();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or InvalidOperationException or ArgumentException)
        {
        }
    }
}
