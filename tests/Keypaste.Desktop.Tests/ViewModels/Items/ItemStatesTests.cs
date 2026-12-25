using Keypaste.Core;
using Keypaste.Core.Tests;
using Xunit;

namespace Keypaste.Desktop.Tests.ViewModels.Items;

/// <summary>
/// The item pane's states (DESIGN, Empty and error states; final 401 to 409b): the empty list's one line, "Saving…" then "Saved" in the
/// header, and the pane-level reason a vault that can't be written gives, with no field opening for an edit.
/// </summary>
[Trait("Level", "Integration")]
public sealed class ItemStatesTests : IDisposable
{
    private const string _master = "correct horse battery staple";

    private readonly string _directory;
    private readonly string _vaultPath;

    public ItemStatesTests()
    {
        _directory = Directory.CreateTempSubdirectory("keypaste-item-states-").FullName;
        _vaultPath = Path.Combine(_directory, "vault.kdbx");

        using var vault = ClaimedVault.Create(_vaultPath, _master);
        vault.AddEntry(new VaultEntry { Title = "github", Password = "gh" });
        vault.Save();
    }

    public void Dispose()
    {
        File.SetAttributes(_vaultPath, FileAttributes.Normal);

        try
        {
            Directory.Delete(_directory, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    [Fact]
    public void A_kept_edit_says_saved_in_the_header_once_it_is_written()
    {
        using var context = new UnlockedScreens(_vaultPath, _master);
        var entries = context.Entries;
        entries.Selected = entries.Rows.Single(row => row.Title == "github");
        var detail = entries.Detail!;
        Assert.False(detail.HasSaveWords);

        detail.EditCommand.Press();
        detail.NewNotes.Replace("rotated");
        detail.SaveCommand.Press();

        Assert.False(detail.IsEditing, entries.Error);
        Assert.Equal("Saved", detail.SaveWords);
        Assert.True(detail.HasSaveWords);
        Assert.False(detail.IsSaving);
    }

    [Fact]
    public void A_vault_whose_file_is_read_only_says_so_across_the_pane_and_opens_no_field()
    {
        using var context = new UnlockedScreens(_vaultPath, _master);
        File.SetAttributes(_vaultPath, FileAttributes.ReadOnly);
        var entries = context.Entries;
        entries.Selected = entries.Rows.Single(row => row.Title == "github");
        var detail = entries.Detail!;

        // Marked since the last look at the file, so Edit still shows as on, and asks the file itself.
        detail.EditCommand.Press();

        Assert.False(detail.IsEditing);
        Assert.True(detail.IsReadOnlyVault);
        Assert.Equal("Read-only: this vault's file can't be written.", detail.ReadOnlyReason);
        Assert.Equal(detail.ReadOnlyReason, entries.Error);
        Assert.False(detail.EditCommand.CanExecute(null));
    }

    [Fact]
    public void An_empty_list_says_why_in_one_line()
    {
        using var context = new UnlockedScreens(_vaultPath, _master);
        var entries = context.Entries;

        entries.Search = "nothing-is-called-this";
        Assert.Equal("No results for ‘nothing-is-called-this’", entries.ListEmptyNote);
        Assert.True(entries.ListEmptyOffersClearSearch);
    }
}
