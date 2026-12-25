using KeePassLib;
using KeePassLib.Security;
using Keypaste.Core;
using Keypaste.Core.Projects;
using Keypaste.Core.Tests;
using Xunit;

namespace Keypaste.Desktop.Tests.Rendering;

/// <summary>A copy of the vault an older keypaste still changes on another computer, whose changes reach the open one through a merge.</summary>
internal static class OlderCopy
{
    /// <summary>Has changes made in the other copy's <c>.env</c> item of one environment reach the vault, which held the same values before.</summary>
    /// <param name="vault">The open vault, which is saved.</param>
    /// <param name="master">Its master password.</param>
    /// <param name="project">The project.</param>
    /// <param name="environment">The environment.</param>
    /// <param name="changes">Each key with its value there, or null where it was removed, and when.</param>
    internal static void Reaches(Vault vault, string master, string project, string environment, params (string Key, string? Value, DateTime At)[] changes)
    {
        vault.Save();
        var older = vault.Path + ".older";
        File.Copy(vault.Path, older);
        Assert.True(ProjectTag.TryFor(project, environment, out var tag, out var invalid), invalid);
        var started = changes.Min(change => change.At).AddDays(-1);
        ForeignEdit.InFile(older, master, database =>
        {
            var home = new PwEntry(true, true) { CreationTime = started, LastModificationTime = started, LastAccessTime = started, LocationChanged = started, ExpiryTime = started };
            home.Strings.Set(PwDefs.TitleField, new ProtectedString(false, ".env"));
            home.AddTag(tag);

            foreach (var key in changes.Select(change => change.Key).Distinct())
            {
                if (ProjectTable.ReadValue(vault, project, key, environment) is { } value)
                {
                    home.Strings.Set(key, new ProtectedString(true, value));
                }
            }

            FolderOf(database, project).AddEntry(home, true);
        });
        Merge(vault, older);

        foreach (var edit in changes.GroupBy(change => change.At).OrderBy(edit => edit.Key))
        {
            ForeignEdit.InFile(older, master, database =>
            {
                var home = FolderOf(database, project).Entries.Single(entry => entry.HasTag(tag) && entry.Strings.ReadSafe(PwDefs.TitleField) == ".env");
                home.CreateBackup(null);

                foreach (var (key, value, _) in edit)
                {
                    if (value is null)
                    {
                        home.Strings.Remove(key);
                    }
                    else
                    {
                        home.Strings.Set(key, new ProtectedString(true, value));
                    }
                }

                home.LastModificationTime = edit.Key;
            });
        }

        Merge(vault, older);
        File.Delete(older);
    }

    private static PwGroup FolderOf(PwDatabase database, string project) =>
        database.RootGroup.Groups.Single(group => group.Name == EnvConvention.RootGroup).Groups.Single(group => group.Name == project);

    private static void Merge(Vault vault, string older)
    {
        var arrived = older + ".kdbx";
        File.Copy(older, arrived, overwrite: true);
        var merged = vault.MergeConflictedCopy(arrived, save: true);
        Assert.True(merged.Outcome == VaultMergeSaveOutcome.Saved, merged.Reason);
        File.Delete(arrived);
    }
}
