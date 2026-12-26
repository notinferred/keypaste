using System.Text;
using Keypaste.Core.Processes;
using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>A temporary project folder, made a git work tree on request with the git installed here.</summary>
internal sealed class GitFolder : IDisposable
{
    private static readonly TimeSpan _timeout = TimeSpan.FromSeconds(30);

    internal GitFolder()
    {
        Path_ = Directory.CreateTempSubdirectory("keypaste-folder-").FullName;
        Assert.SkipWhen(GitRepository.Find(Path.Combine(Path_, "x")) is not null, "the temporary directory is inside a git work tree");
    }

    internal string Path_ { get; }

    internal static IProcessRunner Runner { get; } = new SystemProcessRunner();

    internal string File_(string name) => Path.Combine(Path_, name);

    /// <summary>Makes the folder a git work tree, skipping the test when git is not installed.</summary>
    internal GitFolder Init()
    {
        var result = Git("init", "-q");
        Assert.SkipUnless(result.ToolFound, "git is not installed");
        Assert.True(result.Succeeded, result.StandardError);
        return this;
    }

    internal ProcessResult Git(params string[] arguments) =>
        Runner.Run("git", ["-C", Path_, .. arguments], null, new UTF8Encoding(false), _timeout);

    public void Dispose() => Delete(Path_);

    internal static void Delete(string folder)
    {
        // git writes its objects read-only, which Windows refuses to delete.
        foreach (var file in Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories))
        {
            File.SetAttributes(file, FileAttributes.Normal);
        }

        Directory.Delete(folder, recursive: true);
    }
}
