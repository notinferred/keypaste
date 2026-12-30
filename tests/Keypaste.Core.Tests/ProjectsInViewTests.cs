using Keypaste.Core.Home;
using Keypaste.Core.Projects;
using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>What was last in view of a project is kept on this computer by IDs and follows a rename.</summary>
[Trait("Level", "Integration")]
public sealed class ProjectsInViewTests : IDisposable
{
    private const string _project = "shop";

    private readonly string _home = Directory.CreateTempSubdirectory("keypaste-in-view-").FullName;
    private readonly Vault _vault;

    public ProjectsInViewTests() => _vault = ClaimedVault.Create(Path.Combine(_home, "vault.kdbx"), EnvStoreTests.MasterPassword);

    public void Dispose()
    {
        _vault.Dispose();
        Directory.Delete(_home, recursive: true);
    }

    [Fact]
    public void It_is_kept_without_a_name_and_follows_a_rename()
    {
        var vault = _vault;
        Assert.Null(ProjectsInView.Read(vault, _project, _home));
        ProjectTableEdit.Apply(vault, _project, [.. new[] { "dev", "staging", "prod" }.Select(environment => new ProjectTableChange(ProjectTableChangeKind.SetValue, "PORT", environment, "80"))]);
        ProjectRecords.Ensure(vault, _project);

        ProjectsInView.Keep(vault, _project, "staging", _home);
        Assert.Equal("staging", ProjectsInView.Read(vault, _project, _home));
        var file = File.ReadAllText(KeypasteHome.ProjectsInViewPath(_home));
        Assert.DoesNotContain("staging", file, StringComparison.Ordinal);
        Assert.DoesNotContain(_project, file, StringComparison.Ordinal);

        Assert.True(StageRename.Preview(vault, _project, "staging", "preview").TryApply(vault, out _));
        Assert.Equal("preview", ProjectsInView.Read(vault, _project, _home));

        ProjectsInView.Keep(vault, _project, "prod", _home);
        ProjectsInView.Keep(vault, _project, null, _home);
        Assert.Null(ProjectsInView.Read(vault, _project, _home));
        Assert.Empty(File.ReadAllText(KeypasteHome.ProjectsInViewPath(_home)));
    }

    /// <summary>An environment made and taken back leaves the vault's items as they were, and its ID ends, so what was set for it isn't set for the next of its name.</summary>
    [Fact]
    public void A_new_environment_is_taken_out_whole()
    {
        var vault = _vault;
        ProjectTableEdit.Apply(vault, _project, [new ProjectTableChange(ProjectTableChangeKind.SetValue, "PORT", "dev", "80")]);
        var before = vault.ReadTags().Select(tagged => tagged.Name).ToList();
        var undo = ProjectUndo.Apply(vault, _project, [new ProjectTableChange(ProjectTableChangeKind.AddEnvironment, string.Empty, "qa")]);
        ProjectRecords.Ensure(vault, _project);
        var made = Id();

        Assert.True(undo.TryApply(vault, out _));
        Assert.Equal(before, vault.ReadTags().Select(tagged => tagged.Name));
        Assert.Empty(vault.ReadRecycled());

        ProjectTableEdit.Apply(vault, _project, [new ProjectTableChange(ProjectTableChangeKind.AddEnvironment, string.Empty, "qa")]);
        ProjectRecords.Ensure(vault, _project);
        Assert.NotEqual(made, Id());

        string Id() => new ProjectPlaces(ProjectRecords.Read(vault)).LiveNamed(_project)[0].LiveStages("qa")[0].Id;
    }
}
