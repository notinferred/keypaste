using Keypaste.Core;
using Keypaste.Core.Tests;
using Keypaste.Desktop.Session;
using Xunit;

namespace Keypaste.Desktop.Tests.Session;

/// <summary>What a write read for the window is shown only while the vault is the one it was read of.</summary>
[Trait("Level", "Integration")]
public sealed class ReadAheadTests : IDisposable
{
    private readonly TempVault _fixture = new();
    private readonly Vault _vault;

    public ReadAheadTests()
    {
        _vault = ClaimedVault.Open(_fixture.Path_, TempVault.Password);
        _vault.AddEntry(new VaultEntry { Title = "One" });
        _vault.Save();
    }

    public void Dispose()
    {
        _vault.Dispose();
        _fixture.Dispose();
    }

    [Fact]
    public void It_is_taken_while_nothing_changed()
    {
        var read = Read();
        Assert.NotNull(read.For(_vault));
        Assert.Equal(Titles(_vault), read.For(_vault));
    }

    [Fact]
    public void An_edit_its_taking_back_and_a_save_each_leave_it_behind()
    {
        var checkpoint = _vault.Checkpoint();
        var beforeEdit = Read();
        _vault.AddEntry(new VaultEntry { Title = "Two" });
        Assert.Null(beforeEdit.For(_vault));

        var beforeTakingBack = Read();
        _vault.Restore(checkpoint);
        Assert.Null(beforeTakingBack.For(_vault));
        Assert.Null(beforeEdit.For(_vault));

        var beforeSave = Read();
        _vault.Save();
        Assert.Null(beforeSave.For(_vault));
    }

    [Fact]
    public void A_change_made_while_it_was_read_leaves_it_behind()
    {
        var read = ReadAhead<string>.Of(_vault, vault =>
        {
            var titles = Titles(vault);
            vault.AddEntry(new VaultEntry { Title = "Two" });
            return titles;
        });

        Assert.Null(read.For(_vault));
    }

    [Fact]
    public void Another_copy_of_the_same_file_never_takes_it()
    {
        var read = Read();
        using var other = Vault.OpenReadOnly(_fixture.Path_, TempVault.Password);

        Assert.Null(read.For(other));
    }

    private ReadAhead<string> Read() => ReadAhead<string>.Of(_vault, Titles);

    private static string Titles(Vault vault) => string.Join(',', vault.ReadItems().Select(item => item.Name.Title));
}
