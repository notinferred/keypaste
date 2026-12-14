using System.Diagnostics.CodeAnalysis;

namespace Keypaste.Core.Launch;

/// <summary>
/// The File variables of one run, each served from this process's memory at a path its variable holds instead, until disposed:
/// an in-memory file on Linux and a pipe on macOS and Windows, never the content on disk (SECURITY.md law 4).
/// </summary>
/// <remarks>
/// A reader can read each path to its end as often as it opens it while the run lasts. A pipe has no size and cannot be seeked or
/// mapped, so a tool that needs that needs the person's own export of the file. Disposing stops serving and removes every pipe,
/// folder and descriptor, and zeroes the content held.
/// </remarks>
public sealed class ServedFiles : IDisposable
{
    private readonly List<(string Key, IServedFile File)> _served;

    private ServedFiles(List<(string Key, IServedFile File)> served) => _served = served;

    /// <summary>Whether a set holds a File variable, whose value is its content as base64 until it is served.</summary>
    /// <param name="variables">The set.</param>
    /// <returns><see langword="true"/> when one of them <see cref="EnvVariable.IsFile"/>.</returns>
    public static bool AnyIn(IReadOnlyList<EnvVariable> variables)
    {
        ArgumentNullException.ThrowIfNull(variables);

        return variables.Any(variable => variable.IsFile);
    }

    /// <summary>Starts serving each File variable of a set; nothing is served when one cannot be (law 7).</summary>
    /// <param name="variables">The set; each File variable's value is its content as base64.</param>
    /// <param name="served">What serves them, to be disposed when the run ends.</param>
    /// <param name="error">Why they could not be served, naming the variable and never its content; otherwise empty.</param>
    /// <returns>Whether every File variable is served.</returns>
    public static bool TryServe(IReadOnlyList<EnvVariable> variables, [NotNullWhen(true)] out ServedFiles? served, out string error)
    {
        ArgumentNullException.ThrowIfNull(variables);

        List<(string Key, IServedFile File)> started = [];

        foreach (var variable in variables.Where(variable => variable.IsFile))
        {
            byte[] content;

            try
            {
                content = Convert.FromBase64String(variable.Value);
            }
            catch (FormatException)
            {
                content = [];
            }

            if (content.Length == 0)
            {
                Stop(started);
                (served, error) = (null, $"the file variable {variable.Key} did not arrive whole");
                return false;
            }

            try
            {
                started.Add((variable.Key, Serve(variable.Key, content)));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or PlatformNotSupportedException)
            {
                Stop(started);
                (served, error) = (null, $"the file variable {variable.Key} could not be served from memory: {ex.Message}");
                return false;
            }
            catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
            {
                Stop(started);
                (served, error) = (null, $"the file variable {variable.Key} could not be served from memory: this system's C library lacks a call keypaste serves files with{(OperatingSystem.IsLinux() ? " (memfd_create, in glibc 2.27 and later)" : string.Empty)}");
                return false;
            }
            finally
            {
                // Each server holds its own copy.
                Array.Clear(content);
            }
        }

        (served, error) = (new ServedFiles(started), string.Empty);
        return true;
    }

    /// <summary>The set with each File variable's value replaced by the path it is served at.</summary>
    /// <param name="variables">The set <see cref="TryServe"/> served.</param>
    /// <returns>The set as the child's environment holds it.</returns>
    /// <exception cref="InvalidOperationException">A File variable of the set is not one this serves.</exception>
    public IReadOnlyList<EnvVariable> Over(IReadOnlyList<EnvVariable> variables)
    {
        ArgumentNullException.ThrowIfNull(variables);

        return [.. variables.Select(variable => variable.IsFile
            ? new EnvVariable(variable.Key, _served.FirstOrDefault(served => string.Equals(served.Key, variable.Key, StringComparison.Ordinal)).File?.Path
                ?? throw new InvalidOperationException($"the file variable {variable.Key} is not served"))
            : variable)];
    }

    /// <summary>Why a File variable stopped being served while the run lasted, naming it; null while every one is served.</summary>
    public string? Failure => _served.Select(served => served.File.Failure is { } failure ? $"the file variable {served.Key} {failure}" : null).FirstOrDefault(failure => failure is not null);

    /// <inheritdoc/>
    public void Dispose() => Stop(_served);

    private static IServedFile Serve(string key, byte[] content) =>
        OperatingSystem.IsLinux() ? new MemoryFile(content)
            : OperatingSystem.IsMacOS() ? new FifoFile(key, content)
            : OperatingSystem.IsWindows() ? new PipeFile(content)
            : throw new PlatformNotSupportedException("this system has no way keypaste serves a file from memory");

    private static void Stop(List<(string Key, IServedFile File)> served)
    {
        foreach (var (_, file) in served)
        {
            file.Dispose();
        }

        served.Clear();
    }
}

/// <summary>One file served from memory at a path, until disposed.</summary>
internal interface IServedFile : IDisposable
{
    /// <summary>Where a reader opens it.</summary>
    string Path { get; }

    /// <summary>Why it stopped being served before it was disposed, such as <c>stopped being served after a read: …</c>; otherwise null.</summary>
    string? Failure => null;
}
