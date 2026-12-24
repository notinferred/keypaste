using System.Text.Json;
using Keypaste.Core.Agents;
using Keypaste.Core.Home;
using Keypaste.Core.Projects;
using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>
/// The one Yes per folder (T-76): it holds only while its seal under the vault's key, this home and the vault's count holds; an edited,
/// copied or put-back file counts as no Yes, and a moved folder asks again.
/// </summary>
[Trait("Level", "Integration")]
public sealed class FolderAllowancesTests : IDisposable
{
    private const string _projectId = "p4qz9kab";

    private readonly string _directory = Directory.CreateTempSubdirectory("keypaste-folders-").FullName;
    private readonly Vault _vault;
    private readonly FolderAllowances _allows;

    public FolderAllowancesTests()
    {
        _vault = ClaimedVault.Create(VaultPath, EnvStoreTests.MasterPassword);
        _vault.Save();
        Directory.CreateDirectory(Folder("myapp"));
        Directory.CreateDirectory(Folder("copy"));
        _allows = AllowsIn(_directory);
    }

    private string VaultPath => Path.Combine(_directory, "vault.kdbx");

    public void Dispose()
    {
        _vault.Dispose();
        Directory.Delete(_directory, recursive: true);
    }

    [Fact]
    public void A_yes_is_kept_for_that_folder_and_project_with_its_verified_copy()
    {
        Assert.False(_allows.Allows(Folder("myapp"), _projectId));

        Assert.True(_allows.TryAllow(Folder("myapp"), _projectId, "[myapp id=p4qz9kab]", Now, out var problem), problem);

        Assert.True(_allows.Allows(Folder("myapp"), _projectId));
        Assert.True(AllowsIn(_directory).Allows(Folder("myapp") + Path.DirectorySeparatorChar, _projectId));
        Assert.Equal("[myapp id=p4qz9kab]", _allows.Of(Folder("myapp"))!.VerifiedCopy);
        Assert.False(_allows.Allows(Folder("myapp"), "zzzz9999"));
        Assert.Null(_allows.Ignored);
    }

    [Theory]
    [InlineData(true, false, true)]
    [InlineData(true, true, false)]
    [InlineData(false, false, false)]
    public void The_terminal_loads_a_folder_only_when_it_is_on_and_no_file_is_kept_there(bool automatic, bool keepsFile, bool loads) =>
        Assert.Equal(loads, new FolderAllowance("/code/acme", _projectId, string.Empty, Now) { AutomaticLoading = automatic, KeepsFile = keepsFile }.LoadsInTerminal);

    [Fact]
    public void Approving_a_link_keeps_the_normal_format_until_one_folder_opts_out()
    {
        var first = Folder("myapp");
        var other = Folder("copy");
        Assert.True(_allows.TryAllow(first, _projectId, "first", Now, out var problem), problem);
        Assert.True(AllowsIn(_directory).ForProject(first, _projectId)!.AutomaticLoading);
        using var original = JsonDocument.Parse(File.ReadAllBytes(_allows.Path));
        Assert.Equal(1, original.RootElement.GetProperty("v").GetInt32());
        Assert.False(original.RootElement.GetProperty("folders")[0].TryGetProperty("automatic", out _));

        Assert.True(_allows.TryAllow(other, _projectId, "other", Now, out problem, automaticLoading: false), problem);
        using var mixed = JsonDocument.Parse(File.ReadAllBytes(_allows.Path));
        // Readers that accept only version 1 must refuse the whole list.
        Assert.Equal(2, mixed.RootElement.GetProperty("v").GetInt32());
        var reloaded = AllowsIn(_directory);
        Assert.True(reloaded.ForProject(first, _projectId)!.AutomaticLoading);
        Assert.False(reloaded.ForProject(other, _projectId)!.AutomaticLoading);

        Assert.False(reloaded.TryAllow(other, _projectId, "different", Now, out _, automaticLoading: true));
        Assert.False(reloaded.TryAllow(other, "another", "different", Now, out _, automaticLoading: false));
        Assert.Equal("other", reloaded.ForProject(other, _projectId)!.VerifiedCopy);
        Assert.True(reloaded.TryKeepCopy(other, "updated", Now, out problem), problem);
        Assert.True(reloaded.TryAllow(other, _projectId, "resealed", Now, out problem), problem);
        Assert.False(_allows.ForProject(other, _projectId)!.AutomaticLoading);
        Assert.Equal("resealed", _allows.ForProject(other, _projectId)!.VerifiedCopy);
        Assert.True(reloaded.TrySetAutomaticLoading(other, _projectId, true, out problem), problem);
        Assert.True(_allows.ForProject(other, _projectId)!.AutomaticLoading);
        using var enabled = JsonDocument.Parse(File.ReadAllBytes(_allows.Path));
        Assert.Equal(1, enabled.RootElement.GetProperty("v").GetInt32());
    }

    [Fact]
    public void The_switch_requires_a_matching_link_and_an_earlier_yes_cannot_turn_it_back_on()
    {
        var folder = Folder("myapp");
        Assert.False(_allows.TrySetAutomaticLoading(folder, _projectId, true, out _));
        Assert.False(File.Exists(_allows.Path));
        Assert.True(_allows.TryAllow(folder, _projectId, string.Empty, Now, out var problem), problem);
        var before = File.ReadAllBytes(_allows.Path);
        Assert.False(_allows.TrySetAutomaticLoading(folder, "another", true, out _));
        Assert.False(_allows.TrySetAutomaticLoading(Folder("copy"), _projectId, true, out _));
        Assert.Equal(before, File.ReadAllBytes(_allows.Path));

        Assert.True(_allows.TrySetAutomaticLoading(folder, _projectId, false, out problem), problem);
        Assert.True(_allows.Allows(folder, _projectId));
        File.WriteAllBytes(_allows.Path, before);
        Assert.Null(_allows.ForProject(folder, _projectId));
        Assert.False(_allows.TrySetAutomaticLoading(folder, _projectId, true, out _));
        Assert.True(_allows.TryAllow(folder, _projectId, string.Empty, Now, out problem), problem);
        Assert.False(_allows.ForProject(folder, _projectId)!.AutomaticLoading);

        File.Delete(_allows.Path);
        Assert.True(_allows.TryAllow(folder, _projectId, string.Empty, Now, out problem), problem);
        Assert.False(_allows.ForProject(folder, _projectId)!.AutomaticLoading);
    }

    [Theory]
    [InlineData("\"automatic\": false", "\"automatic\": true")]
    [InlineData("\"automatic\": false", "\"automatic\": \"false\"")]
    [InlineData("\"automatic\": false", "\"automatic\": false, \"automatic\": true")]
    [InlineData("\"automatic\": false", "\"unknown\": false")]
    [InlineData("\"automatic\": false", "\"automatic\": false, \"unknown\": false")]
    [InlineData("\"v\": 2", "\"v\": 2, \"unknown\": false")]
    [InlineData("\"v\": 2", "\"v\": 1")]
    [InlineData("\"v\": 2", "\"v\": 3")]
    public void An_edited_missing_or_malformed_mode_or_version_invalidates_the_whole_file(string before, string after)
    {
        var folder = Folder("myapp");
        Assert.True(_allows.TryAllow(folder, _projectId, string.Empty, Now, out var problem, automaticLoading: false), problem);
        Assert.True(_allows.TryAllow(Folder("copy"), _projectId, string.Empty, Now, out problem), problem);
        var text = File.ReadAllText(_allows.Path);
        Assert.Contains(before, text, StringComparison.Ordinal);
        File.WriteAllText(_allows.Path, text.Replace(before, after, StringComparison.Ordinal));
        Assert.Empty(_allows.All());
        Assert.False(_allows.TrySetAutomaticLoading(folder, _projectId, true, out _));
        Assert.False(_allows.TryAllow(folder, _projectId, string.Empty, Now, out _, automaticLoading: true));
        Assert.False(_allows.TryRemove(folder, out _));
        Assert.Equal(FolderAllowances.IgnoredText, _allows.Ignored);
    }

    [Fact]
    public void Removing_a_shown_link_cannot_remove_a_different_project_that_took_its_place()
    {
        var folder = Folder("myapp");
        Assert.True(_allows.TryAllow(folder, _projectId, string.Empty, Now, out var problem), problem);
        var selected = Assert.Single(_allows.All());
        Assert.True(_allows.TryAllow(folder, "other", string.Empty, Now, out problem), problem);

        Assert.False(_allows.TryRemove(selected, out _));
        Assert.True(_allows.Allows(folder, "other"));
    }

    [Fact]
    public void A_refused_count_change_leaves_only_the_previous_sealed_list()
    {
        var first = Folder("myapp");
        var second = Folder("copy");
        Assert.True(_allows.TryAllow(first, _projectId, string.Empty, Now, out var problem, automaticLoading: false), problem);
        Assert.True(_allows.TryAllow(second, _projectId, string.Empty, Now, out problem), problem);
        var before = File.ReadAllBytes(_allows.Path);
        var directory = Path.GetDirectoryName(_allows.Path)!;
        var refused = FolderAllowances.For(_directory, VaultIdentity.Of(_directory, VaultPath), () => _vault, _ =>
        {
            // No valid seal for a potentially reusable count may reach the disk.
            var staged = Assert.Single(Directory.EnumerateFiles(directory, "*.tmp"));
            Assert.DoesNotContain("\"seal\"", File.ReadAllText(staged), StringComparison.Ordinal);
            return new AgentSave(AgentSaveOutcome.Refused, "the vault could not be saved");
        });

        Assert.False(refused.TrySetAutomaticLoading(first, _projectId, true, out problem));
        Assert.Contains("vault", problem, StringComparison.Ordinal);
        Assert.Empty(Directory.EnumerateFiles(directory, "*.tmp"));
        Assert.Equal(before, File.ReadAllBytes(_allows.Path));
        Assert.False(_allows.Of(first)!.AutomaticLoading);
        Assert.True(_allows.Of(second)!.AutomaticLoading);
    }

    [Fact]
    public void A_replace_failure_after_the_count_change_requires_fresh_approval()
    {
        var first = Folder("myapp");
        var second = Folder("copy");
        Assert.True(_allows.TryAllow(first, _projectId, string.Empty, Now, out var problem, automaticLoading: false), problem);
        Assert.True(_allows.TryAllow(second, _projectId, string.Empty, Now, out problem), problem);
        var previous = _allows.Path + ".before";
        var blocked = FolderAllowances.For(_directory, VaultIdentity.Of(_directory, VaultPath), () => _vault, edit =>
        {
            Assert.True(edit(_vault));
            _vault.Save();
            File.Move(_allows.Path, previous);
            Directory.CreateDirectory(_allows.Path);
            return AgentSave.Saved;
        });

        Assert.False(blocked.TrySetAutomaticLoading(first, _projectId, true, out problem));
        Assert.Contains("Allow each folder again", problem, StringComparison.Ordinal);
        Directory.Delete(_allows.Path);
        File.Move(previous, _allows.Path);
        var reopened = AllowsIn(_directory);
        Assert.Empty(reopened.All());
        Assert.Equal(FolderAllowances.IgnoredText, reopened.Ignored);
        Assert.False(reopened.TrySetAutomaticLoading(first, _projectId, true, out _));
        Assert.True(reopened.TryAllow(first, _projectId, string.Empty, Now, out problem), problem);
        Assert.False(reopened.Of(first)!.AutomaticLoading);
        Assert.Null(reopened.Of(second));
    }

    [Fact]
    public void A_copied_or_moved_folder_is_not_allowed_and_names_the_folder_that_is()
    {
        Assert.True(_allows.TryAllow(Folder("myapp"), _projectId, string.Empty, Now, out var problem), problem);

        Assert.False(_allows.Allows(Folder("copy"), _projectId));
        Assert.Equal(PathIdentity.Canonical(Folder("myapp")), _allows.AllowedElsewhere(Folder("copy"), _projectId));
    }

    [Fact]
    public void A_file_edited_outside_keypaste_counts_as_no_yes_and_says_so()
    {
        Assert.True(_allows.TryAllow(Folder("myapp"), _projectId, string.Empty, Now, out var problem), problem);
        var text = File.ReadAllText(_allows.Path);
        File.WriteAllText(_allows.Path, text.Replace("myapp", "copy", StringComparison.Ordinal));

        Assert.False(_allows.Allows(Folder("copy"), _projectId));
        Assert.False(_allows.Allows(Folder("myapp"), _projectId));
        Assert.Equal(FolderAllowances.IgnoredText, _allows.Ignored);
    }

    [Fact]
    public void A_file_put_back_from_before_a_removal_counts_as_no_yes()
    {
        Assert.True(_allows.TryAllow(Folder("myapp"), _projectId, string.Empty, Now, out var problem), problem);
        var before = File.ReadAllBytes(_allows.Path);
        Assert.True(_allows.TryRemove(Folder("myapp"), out problem), problem);

        File.WriteAllBytes(_allows.Path, before);

        Assert.False(_allows.Allows(Folder("myapp"), _projectId));
    }

    [Fact]
    public void A_file_copied_from_another_home_counts_as_no_yes_here()
    {
        var other = Path.Combine(_directory, "other-home");
        var there = AllowsIn(other);
        Assert.True(there.TryAllow(Folder("myapp"), _projectId, string.Empty, Now, out var problem), problem);

        Directory.CreateDirectory(Path.GetDirectoryName(_allows.Path)!);
        File.Copy(there.Path, _allows.Path);

        Assert.False(_allows.Allows(Folder("myapp"), _projectId));
    }

    [Fact]
    public void Keeping_a_newer_copy_reseals_without_counting_and_the_yes_stands()
    {
        Assert.True(_allows.TryAllow(Folder("myapp"), _projectId, "first", Now, out var problem), problem);
        Assert.True(_allows.TryKeepCopy(Folder("myapp"), "second", Now, out problem), problem);

        Assert.True(_allows.Allows(Folder("myapp"), _projectId));
        Assert.Equal("second", _allows.Of(Folder("myapp"))!.VerifiedCopy);
        Assert.Equal(Now, _allows.Of(Folder("myapp"))!.VerifiedAt);
        Assert.False(_allows.TryKeepCopy(Folder("copy"), "third", Now, out _));
    }

    [Fact]
    public void Nothing_is_allowed_while_the_vault_is_locked()
    {
        Assert.True(_allows.TryAllow(Folder("myapp"), _projectId, string.Empty, Now, out var problem), problem);
        var locked = new FolderAllowances(_allows.Path, AgentRulesFile.For(_directory, VaultIdentity.Of(_directory, VaultPath)), () => null, _ => AgentSave.Saved);

        Assert.False(locked.Allows(Folder("myapp"), _projectId));
        Assert.False(locked.TryAllow(Folder("myapp"), _projectId, string.Empty, Now, out problem));
        Assert.Equal("the vault is locked", problem);
    }

    private static DateTimeOffset Now => new(2026, 12, 3, 10, 14, 0, TimeSpan.Zero);

    private string Folder(string name) => Path.Combine(_directory, "code", name);

    private FolderAllowances AllowsIn(string home) => FolderAllowances.For(home, VaultIdentity.Of(home, VaultPath), () => _vault, edit =>
    {
        edit(_vault);
        _vault.Save();
        return AgentSave.Saved;
    });
}
