using Keypaste.Core.Projects;
using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>A folder's <c>.env</c> files, which an import offers when a folder is chosen.</summary>
[Trait("Level", "Process")]
public sealed class FolderEnvScanTests : IDisposable
{
    private readonly GitFolder _folder = new();

    public void Dispose() => _folder.Dispose();

    /// <summary>A folder offers its .env first, then its .env.* files by name, never .env.keypaste, which holds references, nor anything else.</summary>
    [Fact]
    public void A_folders_candidates_are_its_dotenv_files_and_never_its_references()
    {
        foreach (var name in new[] { ".env.staging", ".env", ".env.keypaste", ".env.local", "package.json", "env.txt" })
        {
            File.WriteAllText(_folder.File_(name), "A=1\n");
        }

        Assert.Equal([".env", ".env.local", ".env.staging"], FolderEnvScan.Candidates(_folder.Path_).Select(Path.GetFileName));
        Assert.Empty(FolderEnvScan.Candidates(Path.Combine(_folder.Path_, "missing")));
    }
}
