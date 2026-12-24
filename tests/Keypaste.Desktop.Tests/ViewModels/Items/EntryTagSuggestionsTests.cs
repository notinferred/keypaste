using Keypaste.Core;
using Keypaste.Core.Tests;
using Keypaste.Desktop.Clipboard;
using Keypaste.Desktop.Session;
using Keypaste.Desktop.Tests.Clipboard;
using Keypaste.Desktop.ViewModels.Items;
using Xunit;

namespace Keypaste.Desktop.Tests.ViewModels.Items;

/// <summary>
/// The item pane's tag box offers every tag the vault's items carry less the item's own and every project's, well formed or not; an item in the
/// recycle bin offers nothing, and choosing a suggestion only fills the box.
/// </summary>
[Trait("Level", "Integration")]
public sealed class EntryTagSuggestionsTests : IDisposable
{
    private static readonly EntryName _token = new("api", "token");

    private readonly TempVault _fixture = new();
    private readonly AppVaultSession _session = new(CheapKeyDerivation.Policy, new ManualClock(AppClock.Start));
    private readonly ClipboardCountdown _countdown = new(new FakeClipboard(), new ManualClock(AppClock.Start));
    private readonly EntriesViewModel _entries;

    public EntryTagSuggestionsTests()
    {
        using (var vault = ClaimedVault.Open(_fixture.Path_, TempVault.Password))
        {
            vault.AddEntry(new VaultEntry { GroupPath = "api", Title = "token", Password = "token-pw" });
            Tagged(vault, "Stripe", "env:billing", "finance", "work");
            Tagged(vault, "Database", "env:billing:prod");
            Tagged(vault, "Shop", "env:shop:staging", "Env:billing:qa");
            Tagged(vault, "Old", "gone");
            Assert.NotEqual(DeletionOutcome.NothingMatched, vault.RemoveEntry(new EntryName("services", "Old")));
            Assert.True(vault.AddTag(_token, "env:billing"));
            vault.Save();
        }

        using (var master = TempVault.Secret(TempVault.Password))
        {
            Assert.Equal(UnlockOutcome.Opened, _session.TryUnlock(_fixture.Path_, master.Value));
        }

        _entries = new EntriesViewModel(_session, _countdown);
    }

    public void Dispose()
    {
        _entries.Dispose();
        _countdown.Dispose();
        _session.Dispose();
        _fixture.Dispose();
    }

    [Fact]
    public void Every_tag_in_the_vault_is_offered_but_the_items_own_and_a_projects()
    {
        var detail = Select("api/token");

        Assert.Equal(["finance", "work"], detail.TagSuggestions);
        Assert.Empty(Select("services/Stripe").TagSuggestions);
    }

    [Fact]
    public void A_chosen_suggestion_is_written_by_Save_and_then_offered_no_more()
    {
        var detail = Select("api/token");

        detail.EditCommand.Press();
        detail.DraftTag = detail.TagSuggestions[0];
        detail.AddTagCommand.Press();
        detail.SaveCommand.Press();

        Assert.False(detail.IsConfirmingSave);
        Assert.Equal(["env:billing", "finance"], _session.Unlocked!.Tags(_token)!.Order(StringComparer.Ordinal));
        Assert.Equal(["work"], detail.TagSuggestions);
    }

    private static void Tagged(Vault vault, string title, params string[] tags)
    {
        var name = new EntryName("services", title);
        vault.AddEntry(new VaultEntry { GroupPath = name.GroupPath, Title = title, Password = title + "-pw" });

        foreach (var tag in tags)
        {
            Assert.True(vault.AddTag(name, tag));
        }
    }

    private EntryDetailViewModel Select(string path)
    {
        _entries.Selected = _entries.Rows.Single(row => row.Path == path);
        return _entries.Detail!;
    }
}
