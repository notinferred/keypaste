using Keypaste.Core.Approval;
using Keypaste.Core.Ipc;

namespace Keypaste.Core.Ownership;

/// <summary>The interactive shell a hook's request came from, as the system described it when the connection was accepted.</summary>
/// <remarks>
/// A grant is held under all three: an id the system reuses for a newer process has another start time, and a shell is never
/// the same one on another terminal.
/// </remarks>
/// <param name="Pid">The shell's process id.</param>
/// <param name="Started">When it started, in the system's own units.</param>
/// <param name="Terminal">Its controlling terminal on Linux and macOS; null on Windows, which has none to read.</param>
/// <param name="Shell">The kind of shell it is.</param>
/// <param name="Program">The shell's executable.</param>
/// <param name="App">The app the shell runs in, such as Terminal or VS Code, or null when none was found.</param>
internal sealed record ShellBinding(int Pid, long Started, long? Terminal, ShellKind Shell, string Program, string? App)
{
    /// <summary>What the hook's caller must be called: the <c>keypaste</c> program itself.</summary>
    internal const string Caller = "keypaste";

    /// <summary>
    /// Finds the shell a request names above the connection: the asking <c>keypaste</c>'s parent, or reached from it only
    /// through subshells running the same program, which is how <c>$(…)</c> runs it.
    /// </summary>
    /// <param name="lineage">The connection's lineage, or null outside one.</param>
    /// <param name="request">What the hook says about its shell.</param>
    /// <param name="problem">keypaste's own words for why there is no binding.</param>
    /// <returns>The binding, or null when any process between the caller and the shell is not that shell's program, the caller is
    /// not keypaste, the shell is not found, started at another time than the request says, or has no terminal where one is read.</returns>
    internal static ShellBinding? Of(PeerLineage? lineage, ShellLoadRequest request, out string problem)
    {
        ArgumentNullException.ThrowIfNull(request);

        if (lineage is not { Chain.Count: > 0 })
        {
            problem = "keypaste could not read which program is asking";
            return null;
        }

        var caller = lineage.Chain[0];
        var above = lineage.Chain.Skip(1).ToList();

        if (!lineage.IsKeypaste && !string.Equals(Name(caller), Caller, StringComparison.OrdinalIgnoreCase))
        {
            problem = $"the program asking is {Shown(caller)}, not keypaste";
            return null;
        }

        for (var i = 0; i < above.Count; i++)
        {
            var process = above[i];

            if (!request.Shell.RunsAs(Name(process)))
            {
                problem = i == 0
                    ? $"keypaste was started by {Shown(process)}, not by a {request.Shell.Wire()} shell"
                    : $"{Shown(process)} stands between keypaste and the {request.Shell.Wire()} shell, so the shell did not start it";
                return null;
            }

            if (process.Pid != request.ShellPid)
            {
                continue;
            }

            if (process.Started is not { } started || (request.ShellStart is { } claimed && claimed != started))
            {
                problem = "the shell named is not the one that started keypaste: it started at another time";
                return null;
            }

            if (!OperatingSystem.IsWindows() && process.Terminal is null)
            {
                problem = "the shell has no terminal, so it is not an interactive one";
                return null;
            }

            problem = string.Empty;
            return new ShellBinding(
                process.Pid,
                started,
                process.Terminal,
                request.Shell,
                process.Path ?? request.Shell.Wire(),
                RequesterIdentity.AppOf([.. lineage.Ancestors.Skip(i)]));
        }

        problem = "the shell named is not the one that started keypaste";
        return null;
    }

    private static string Name(ProcessFacts process) =>
        process.Path is { } path ? PeerLineage.ProgramName(path.Replace('\\', '/')) : string.Empty;

    private static string Shown(ProcessFacts process) =>
        process.Path is null ? "a program keypaste could not read" : DisplayTextSanitizer.Sanitize(Name(process), 64).Text;
}
