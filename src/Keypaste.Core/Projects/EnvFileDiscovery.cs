using System.Diagnostics.CodeAnalysis;

namespace Keypaste.Core.Projects;

/// <summary>The <c>.env.keypaste</c> nearest a folder, and the folder holding it, which is the folder a Yes is asked for.</summary>
/// <param name="Folder">The folder holding the file, as a full path.</param>
/// <param name="Path">The file.</param>
public sealed record DiscoveredEnvFile(string Folder, string Path);

/// <summary>
/// Finds the <c>.env.keypaste</c> a run or the shell hook uses: the nearest at or above the working folder, stopping at the
/// repository's root, the folder holding <c>.git</c>, or the home folder, so a subproject's file stands in for its repository's.
/// </summary>
/// <remarks>
/// <para>
/// The nearest file is the folder's, whatever it holds: one that fails its seal or cannot be read is refused, and the search never
/// goes on to a parent's file, which would let a broken file quietly hand a folder to another project.
/// </para>
/// <para>
/// A file that is a symbolic link is followed only to a file inside the folder holding the link, so a link cannot make one folder's
/// Yes cover a file that lives, and is edited, somewhere else.
/// </para>
/// <para>
/// On macOS and Linux a file another user owns is passed over as if it were not there, so a file someone else placed in a shared
/// folder above the working one, such as <c>/tmp</c>, neither blocks the folder nor asks the person anything; above the home folder
/// that is the only way the search meets another user's file. A file whose owner the system could not tell is found and refused,
/// never passed over. Only a regular file is read, opened without waiting and read through the same descriptor that was checked, so
/// a FIFO cannot hold a run waiting and nothing can be swapped in between.
/// </para>
/// <para>
/// On Windows, where keypaste does not ask a file's owner, the search goes up only to the home folder or a repository's root: a
/// folder under neither is searched alone, so a file in a shared folder above it, up to the drive's root, is never used.
/// </para>
/// </remarks>
public static class EnvFileDiscovery
{
    /// <summary>The nearest <c>.env.keypaste</c> at or above a folder.</summary>
    /// <param name="workingDirectory">The folder a run or shell is in.</param>
    /// <param name="homeDirectory">The person's home folder, where the search stops, or null.</param>
    /// <returns>The file and its folder, or null when there is none up to the stop.</returns>
    public static DiscoveredEnvFile? Find(string workingDirectory, string? homeDirectory) =>
        Find(workingDirectory, homeDirectory, OperatingSystem.IsWindows() ? null : Internal.UnixFileFacts.OwnerOf);

    /// <summary><see cref="Find(string, string?)"/> with who owns a name given, or null where owners are not asked, as on Windows.</summary>
    internal static DiscoveredEnvFile? Find(string workingDirectory, string? homeDirectory, Func<string, Internal.FileOwner>? ownerOf)
    {
        ArgumentException.ThrowIfNullOrEmpty(workingDirectory);

        var home = homeDirectory is { Length: > 0 } ? Path.TrimEndingDirectorySeparator(Path.GetFullPath(homeDirectory)) : null;
        var start = Path.TrimEndingDirectorySeparator(Path.GetFullPath(workingDirectory));
        var bounded = ownerOf is not null || Stop(start, home) is not null;

        for (var folder = start; folder is not null; folder = bounded ? Path.GetDirectoryName(folder) : null)
        {
            var file = Path.Combine(folder, EnvReferenceFile.FileName);

            if ((File.Exists(file) || IsLink(file)) && ownerOf?.Invoke(file) is not Internal.FileOwner.AnotherUser)
            {
                return new DiscoveredEnvFile(folder, file);
            }

            if (IsStop(folder, home))
            {
                return null;
            }
        }

        return null;
    }

    /// <summary>Reads a discovered file's bytes, at most <see cref="DotEnv.MaximumBytes"/>, refusing a link out of its folder.</summary>
    /// <param name="found">The file.</param>
    /// <param name="bytes">Its bytes, when read.</param>
    /// <param name="problem">Why it was not read, otherwise empty.</param>
    /// <returns>Whether it was read.</returns>
    public static bool TryRead(DiscoveredEnvFile found, [NotNullWhen(true)] out byte[]? bytes, out string problem) =>
        TryRead(found, OperatingSystem.IsWindows() ? null : Internal.UnixFileFacts.OwnerOf, out bytes, out problem);

    /// <summary><see cref="TryRead(DiscoveredEnvFile, out byte[], out string)"/> with who owns a name given, or null where owners are not asked, as on Windows.</summary>
    internal static bool TryRead(DiscoveredEnvFile found, Func<string, Internal.FileOwner>? ownerOf, [NotNullWhen(true)] out byte[]? bytes, out string problem)
    {
        ArgumentNullException.ThrowIfNull(found);

        bytes = null;

        switch (ownerOf?.Invoke(found.Path))
        {
            case Internal.FileOwner.AnotherUser:
                problem = $"{found.Path} belongs to another user, so keypaste does not read it";
                return false;

            case Internal.FileOwner.Unknown:
                problem = $"{found.Path} is not read, since keypaste could not tell who owns it";
                return false;
        }

        if (!TryTarget(found, out var target, out problem))
        {
            return false;
        }

        return OperatingSystem.IsWindows() ? TryReadPath(found, target, out bytes, out problem) : TryReadRegular(found, target, out bytes, out problem);
    }

    /// <summary>Opens the file without waiting and reads it through the descriptor that was found to be a regular file.</summary>
    [System.Runtime.Versioning.UnsupportedOSPlatform("windows")]
    private static bool TryReadRegular(DiscoveredEnvFile found, string target, [NotNullWhen(true)] out byte[]? bytes, out string problem)
    {
        bytes = null;
        FileStream? stream = null;

        try
        {
            if (!Internal.UnixFileFacts.TryOpenRegular(target, out stream, out var missing, out var why))
            {
                problem = missing ? $"{found.Path} is gone" : $"{found.Path} {why}";
                return false;
            }

            if (!DotEnvFile.TryReadWithin(stream, out var read))
            {
                problem = $"{found.Path} is larger than a .env file can be";
                return false;
            }

            bytes = read;
            problem = string.Empty;
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            problem = $"{found.Path} could not be read: {ex.Message}";
            return false;
        }
        finally
        {
            stream?.Dispose();
        }
    }

    private static bool TryReadPath(DiscoveredEnvFile found, string target, [NotNullWhen(true)] out byte[]? bytes, out string problem)
    {
        bytes = null;

        if (!DotEnvFile.TryRead(target, out var read, out var failure, out var error))
        {
            problem = failure switch
            {
                DotEnvFileFailure.Missing => $"{found.Path} is gone",
                DotEnvFileFailure.TooLarge => $"{found.Path} is larger than a .env file can be",
                _ => $"{found.Path} could not be read: {error}",
            };
            return false;
        }

        bytes = read;
        problem = string.Empty;
        return true;
    }

    /// <summary>The file a discovered path is, following a link only to a file inside the folder holding it.</summary>
    private static bool TryTarget(DiscoveredEnvFile found, [NotNullWhen(true)] out string? target, out string problem)
    {
        target = null;

        try
        {
            var info = new FileInfo(found.Path);

            if (info.LinkTarget is not null)
            {
                if (info.ResolveLinkTarget(returnFinalTarget: true) is not FileInfo { Exists: true } resolved)
                {
                    problem = $"{found.Path} is a link to nothing";
                    return false;
                }

                var folder = PathIdentity.Canonical(found.Folder) + Path.DirectorySeparatorChar;

                if (!PathIdentity.Canonical(resolved.FullName).StartsWith(folder, PathIdentity.Comparison))
                {
                    problem = $"{found.Path} is a link to a file outside its folder, which keypaste does not follow";
                    return false;
                }

                info = resolved;
            }

            if (!info.Exists || (info.Attributes & (FileAttributes.Directory | FileAttributes.Device)) != 0)
            {
                problem = $"{found.Path} is not a regular file, so keypaste does not read it";
                return false;
            }

            target = info.FullName;
            problem = string.Empty;
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            problem = $"{found.Path} could not be read: {ex.Message}";
            return false;
        }
    }

    /// <summary>The nearest folder at or above <paramref name="folder"/> where the search stops, or null when there is none below the drive's root.</summary>
    private static string? Stop(string folder, string? home)
    {
        for (string? at = folder; at is not null; at = Path.GetDirectoryName(at))
        {
            if (IsStop(at, home))
            {
                return at;
            }
        }

        return null;
    }

    /// <summary>Whether the search stops at a folder: a repository's root or the home folder.</summary>
    private static bool IsStop(string folder, string? home) =>
        Directory.Exists(Path.Combine(folder, ".git")) || File.Exists(Path.Combine(folder, ".git"))
        || (home is not null && string.Equals(folder, home, PathIdentity.Comparison));

    private static bool IsLink(string path)
    {
        try
        {
            return new FileInfo(path).LinkTarget is not null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }
}
