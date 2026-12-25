using Keypaste.Core.Projects;
using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>A folder stays itself while things in it come and go, and another folder at its path is told apart from it.</summary>
[Trait("Level", "Integration")]
public sealed class FolderIdentityTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("keypaste-folder-").FullName;

    private string Folder => Path.Combine(_root, "project");

    public void Dispose() => Directory.Delete(_root, recursive: true);

    [Fact]
    public void What_comes_and_goes_inside_a_folder_leaves_it_the_same_folder()
    {
        Directory.CreateDirectory(Folder);
        var chosen = FolderIdentity.Of(Folder);
        Assert.NotNull(chosen);

        Changing(() => File.WriteAllText(Path.Combine(Folder, $"{Guid.NewGuid()}.env"), "PORT=8080\n"));
        Assert.Equal(chosen, FolderIdentity.Of(Folder));

        Changing(() => Directory.CreateDirectory(Path.Combine(Folder, $"{Guid.NewGuid()}")));
        Assert.Equal(chosen, FolderIdentity.Of(Folder));

        Changing(() =>
        {
            var extra = Path.Combine(Folder, "extra");
            File.WriteAllText(extra, string.Empty);
            File.Delete(extra);
        });
        Assert.Equal(chosen, FolderIdentity.Of(Folder));
    }

    [Fact]
    public void Another_folder_moved_to_the_path_is_another_folder()
    {
        Directory.CreateDirectory(Folder);
        var chosen = FolderIdentity.Of(Folder);
        var other = Path.Combine(_root, "other");
        MakeLater(Directory.GetLastWriteTimeUtc(Folder), other);

        Directory.Move(Folder, Folder + "-moved");
        Directory.Move(other, Folder);

        if (OperatingSystem.IsWindows())
        {
            // Windows can hand a name's earlier creation time to what takes the name within seconds.
            Directory.SetCreationTimeUtc(Folder, DateTime.UnixEpoch);
        }

        Assert.NotEqual(chosen, FolderIdentity.Of(Folder));
        Assert.Equal(chosen, FolderIdentity.Of(Folder + "-moved"));
    }

    [Fact]
    public void A_folder_deleted_and_made_again_is_another_folder_even_with_the_same_number()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Windows can hand a deleted folder's creation time to the next one of its name");

        for (var attempt = 0; attempt < 20; attempt++)
        {
            Directory.CreateDirectory(Folder);
            var chosen = FolderIdentity.Of(Folder)!;
            Assert.SkipWhen(chosen.Born is null, "this file system keeps no birth time");
            var made = Directory.GetLastWriteTimeUtc(Folder);
            Directory.Delete(Folder);
            MakeLater(made, Folder);
            var again = FolderIdentity.Of(Folder)!;
            Assert.NotEqual(chosen, again);

            if ((again.Device, again.Number) == (chosen.Device, chosen.Number))
            {
                return;
            }

            Directory.Delete(Folder);
        }

        Assert.Skip("this file system gave the new folder another number every time");
    }

    [Fact]
    public void No_folder_at_the_path_has_no_identity()
    {
        Assert.Null(FolderIdentity.Of(Folder));
        File.WriteAllText(Folder, "a file");
        Assert.Null(FolderIdentity.Of(Folder));
    }

    /// <summary>Changes the folder until the file system's clock has moved on and its last change shows it.</summary>
    private void Changing(Action change)
    {
        var before = Directory.GetLastWriteTimeUtc(Folder);
        Eventually.Holds(() =>
        {
            change();
            return Directory.GetLastWriteTimeUtc(Folder) > before;
        }, TimeSpan.FromSeconds(10), "the file system's clock did not move");
    }

    /// <summary>Makes a folder at a later time of the file system's clock than another was made.</summary>
    private static void MakeLater(DateTime than, string folder) => Eventually.Holds(() =>
    {
        if (Directory.Exists(folder))
        {
            Directory.Delete(folder);
        }

        Directory.CreateDirectory(folder);
        return Directory.GetLastWriteTimeUtc(folder) > than;
    }, TimeSpan.FromSeconds(10), "the file system's clock did not move");
}
