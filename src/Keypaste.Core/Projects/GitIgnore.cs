using Keypaste.Core.Processes;
using Keypaste.Infrastructure;

namespace Keypaste.Core.Projects;

/// <summary>What <see cref="GitIgnore.EnsureIgnored"/> did.</summary>
public enum GitIgnoreOutcome
{
    /// <summary>A line ignoring the file was added to the folder's <c>.gitignore</c>, which was created when missing.</summary>
    Added = 0,

    /// <summary>The file was already ignored, so nothing was written.</summary>
    AlreadyIgnored = 1,

    /// <summary>The folder is not inside a git work tree, so nothing was written.</summary>
    NotInWorkTree = 2,

    /// <summary>The <c>.gitignore</c> could not be read or written, and is as it was.</summary>
    Failed = 3,
}

/// <summary>What git says about one file: null for each answer git could not give, such as when git is not installed.</summary>
/// <param name="Repository">The work tree the file is in, or null when it is in none.</param>
/// <param name="Tracked">Whether the file is in the git index. Tracking alone says nothing about past commits.</param>
/// <param name="Ignored">Whether git treats the file as ignored under the current rules.</param>
public sealed record GitFileState(string? Repository, bool? Tracked, bool? Ignored);

/// <summary>Whether git tracks or ignores a file in a project's folder, and adding the line that ignores one.</summary>
/// <remarks>
/// <para>
/// Asking git itself is the only exact answer: ignore rules come from every <c>.gitignore</c> above the file, the
/// repository's exclude file and the person's global one, and tracking from the index. Only file names are passed to
/// git, never a value, and <c>core.fsmonitor</c> is turned off so a repository's own configuration starts no program.
/// Without git each answer is null, and the line is added by reading the folder's own <c>.gitignore</c>.
/// </para>
/// <para>
/// The line is <c>/&lt;name&gt;</c> in the folder's own <c>.gitignore</c>, which ignores that file in that folder only,
/// written in one rename with the file's line endings and permissions kept.
/// </para>
/// </remarks>
public static class GitIgnore
{
    /// <summary>The ignore file's name.</summary>
    public const string FileName = ".gitignore";

    /// <summary>The largest <c>.gitignore</c> read, in bytes.</summary>
    public const int MaximumBytes = 1024 * 1024;

    private static readonly TimeSpan _timeout = TimeSpan.FromSeconds(10);

    /// <summary>Asks git whether it tracks and whether it ignores a file, which need not exist.</summary>
    /// <param name="path">The file's full path.</param>
    /// <param name="git">What runs git.</param>
    /// <returns>What git said.</returns>
    public static GitFileState Inspect(string path, IProcessRunner git)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        ArgumentNullException.ThrowIfNull(git);

        if (GitRepository.Find(path) is not { } repository)
        {
            return new GitFileState(null, false, false);
        }

        var tracked = Ask(git, path, "--literal-pathspecs", "ls-files", "--error-unmatch");
        // check-ignore cannot use --literal-pathspecs. Once untracked, skip the index so another matching file cannot mask a rule.
        var ignored = tracked == false ? Ask(git, path, "check-ignore", "-q", "--no-index") : Ask(git, path, "check-ignore", "-q");
        return new GitFileState(repository, tracked, ignored);
    }

    /// <summary>Whether any commit Git can reach from a branch or tag here holds the file, which adding it to .gitignore doesn't undo.</summary>
    /// <param name="path">The file, which need not exist.</param>
    /// <param name="git">What runs Git.</param>
    /// <returns>Null when Git couldn't say.</returns>
    public static bool? InHistory(string path, IProcessRunner git)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        ArgumentNullException.ThrowIfNull(git);

        if (GitRepository.Find(path) is null)
        {
            return false;
        }

        var result = Run(git, path, "--literal-pathspecs", "log", "--all", "-1", "--format=%H");
        return result.Succeeded ? result.StandardOutput.Trim().Length > 0 : null;
    }

    /// <summary>Makes git ignore a file in a folder, adding <c>/&lt;name&gt;</c> to the folder's <c>.gitignore</c> unless something already ignores it.</summary>
    /// <param name="folder">The folder, as a full path.</param>
    /// <param name="name">The file's name in it, such as <c>.env</c>.</param>
    /// <param name="git">What runs git.</param>
    /// <param name="error">Why the file could not be written, when the result is <see cref="GitIgnoreOutcome.Failed"/>; otherwise empty.</param>
    /// <returns>What was done. Running it again changes nothing.</returns>
    public static GitIgnoreOutcome EnsureIgnored(string folder, string name, IProcessRunner git, out string error)
    {
        ArgumentException.ThrowIfNullOrEmpty(folder);
        ArgumentException.ThrowIfNullOrEmpty(name);
        ArgumentNullException.ThrowIfNull(git);

        error = string.Empty;
        var path = Path.Combine(folder, name);

        if (GitRepository.Find(path) is null)
        {
            return GitIgnoreOutcome.NotInWorkTree;
        }

        var ignored = Ask(git, path, "check-ignore", "-q");

        if (ignored == true)
        {
            return GitIgnoreOutcome.AlreadyIgnored;
        }

        var file = Path.Combine(folder, FileName);
        byte[] bytes;

        try
        {
            bytes = File.Exists(file) ? ReadBounded(file) : [];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            error = ex.Message;
            return GitIgnoreOutcome.Failed;
        }

        var text = Encoding.UTF8.GetString(bytes);
        var line = "/" + name;

        // Without git, a line naming the file is taken as ignoring it; with git, such a line was negated later and the
        // new one, last in the file, wins.
        if (ignored is null && text.Split('\n').Select(each => each.TrimEnd('\r', ' ', '\t')).Any(each => each == name || each == line))
        {
            return GitIgnoreOutcome.AlreadyIgnored;
        }

        var newline = text.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
        var separator = text.Length == 0 || text.EndsWith('\n', StringComparison.Ordinal) ? string.Empty : newline;
        var written = Encoding.UTF8.GetBytes(text + separator + line + newline);

        try
        {
            var mode = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead | UnixFileMode.OtherRead;

            if (!OperatingSystem.IsWindows() && File.Exists(file))
            {
                mode = File.GetUnixFileMode(file);
            }

            AtomicFile.Write(file, written, mode);
            return GitIgnoreOutcome.Added;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            error = ex.Message;
            return GitIgnoreOutcome.Failed;
        }
    }

    /// <summary>Runs one git query about a file from its own folder: true for exit 0, false for 1, null for anything else.</summary>
    private static bool? Ask(IProcessRunner git, string path, params ReadOnlySpan<string> query)
    {
        return Run(git, path, query) switch
        {
            { ToolFound: false } => null,
            { ExitCode: 0 } => true,
            { ExitCode: 1 } => false,
            _ => null,
        };
    }

    private static ProcessResult Run(IProcessRunner git, string path, params ReadOnlySpan<string> query) =>
        git.Run(
            "git",
            ["-c", "core.fsmonitor=false", "-C", Path.GetDirectoryName(path)!, .. query, "--", Path.GetFileName(path)],
            stdin: null,
            new UTF8Encoding(false),
            _timeout);

    private static byte[] ReadBounded(string file)
    {
        if (new FileInfo(file).Length > MaximumBytes)
        {
            throw new IOException($"{file} is larger than {MaximumBytes / 1024} KiB");
        }

        return File.ReadAllBytes(file);
    }
}
