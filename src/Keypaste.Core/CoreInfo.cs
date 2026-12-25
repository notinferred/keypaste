using System.Reflection;

namespace Keypaste.Core;

/// <summary>Identity of the loaded keypaste-core assembly, and the native Argon2 it derives vault keys with.</summary>
public static class CoreInfo
{
    /// <summary>Gets the version of the loaded keypaste-core assembly.</summary>
    public static string Version { get; } = ReadVersion();

    /// <summary>Gets the first seven characters of the commit this copy was built from, or <see langword="null"/> where the build recorded none.</summary>
    public static string? Commit { get; } = ReadCommit(Informational);

    /// <summary>
    /// Gets the native libargon2 KeePassLib derives vault keys with in this process: the path of the file keypaste carries
    /// beside its binary, or the system library's name. <see langword="null"/> before the first derivation, and while no
    /// library loads, when KeePassLib derives the same key in managed code.
    /// </summary>
    public static string? NativeArgon2 => Internal.NativeArgon2.Bound;

    private static string? Informational => typeof(CoreInfo).Assembly
        .GetCustomAttribute<AssemblyInformationalVersionAttribute>()
        ?.InformationalVersion;

    internal static string? ReadCommit(string? informational)
    {
        var commit = informational?.Split('+', 2) is [_, var metadata] ? metadata : string.Empty;
        return commit.Length >= 7 && commit.All(char.IsAsciiHexDigit) ? commit[..7] : null;
    }

    private static string ReadVersion()
    {
        var informational = Informational;

        if (string.IsNullOrEmpty(informational))
        {
            return "0.0.0-unknown";
        }

        // Deterministic CI builds append "+<commit sha>"; keep the user-facing version clean.
        var metadata = informational.IndexOf('+', StringComparison.Ordinal);
        return metadata < 0 ? informational : informational[..metadata];
    }
}
