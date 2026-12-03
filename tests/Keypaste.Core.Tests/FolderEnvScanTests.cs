using Keypaste.Core.Projects;
using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>A project folder's <c>.env</c> is set against its stage by name only, and only a plain one is offered to move in.</summary>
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

    [Fact]
    public void A_plain_dotenv_lists_the_names_the_stage_lacks_and_holds_and_never_a_value()
    {
        File.WriteAllText(_folder.File_(".env"), "DATABASE_URL=postgres://secret\nNEW_ONE=fresh-secret\nexport NEW_TWO=x\n");

        var scan = FolderEnvScan.Scan(_folder.Path_, ["DATABASE_URL", "OTHER"]);

        Assert.Equal(FolderEnvState.Plain, scan.State);
        Assert.Equal(["NEW_ONE", "NEW_TWO"], scan.NotInStage);
        Assert.Equal(["DATABASE_URL"], scan.InStage);
        Assert.True(scan.OffersMove);
    }

    [Fact]
    public void A_dotenv_the_stage_already_holds_every_name_of_is_not_offered()
    {
        File.WriteAllText(_folder.File_(".env"), "A=1\n");

        Assert.False(FolderEnvScan.Scan(_folder.Path_, ["A"]).OffersMove);
    }

    [Fact]
    public void No_dotenv_a_reference_file_and_an_unreadable_one_are_not_offered()
    {
        Assert.Equal(FolderEnvState.None, FolderEnvScan.Scan(_folder.Path_, []).State);

        File.WriteAllText(_folder.File_(".env"), "A=kp://billing/dev/A\n");
        Assert.Equal(FolderEnvState.References, FolderEnvScan.Scan(_folder.Path_, []).State);

        File.WriteAllText(_folder.File_(".env"), "A=1\nB=\"unclosed-secret\n");
        var unreadable = FolderEnvScan.Scan(_folder.Path_, []);
        Assert.Equal(FolderEnvState.Unreadable, unreadable.State);
        Assert.False(unreadable.OffersMove);
        Assert.Contains("line 2", unreadable.Problem, StringComparison.Ordinal);
        Assert.DoesNotContain("unclosed-secret", unreadable.Problem, StringComparison.Ordinal);
    }
}
