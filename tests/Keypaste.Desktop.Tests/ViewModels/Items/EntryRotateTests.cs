using Keypaste.Core;
using Keypaste.Core.Tests;
using Keypaste.Desktop.Clipboard;
using Keypaste.Desktop.Session;
using Keypaste.Desktop.Tests.Clipboard;
using Keypaste.Desktop.ViewModels.Items;
using Xunit;

namespace Keypaste.Desktop.Tests.ViewModels.Items;

/// <summary>The detail pane's Rotate: it asks first, replaces the password, keeps the old one in history and says when.</summary>
[Trait("Level", "Integration")]
public sealed class EntryRotateTests : IDisposable
{
    private const string _old = "ROTATE-PANE-OLD-8b1f";

    private readonly TempVault _fixture = new();
    private readonly AppVaultSession _session = new(CheapKeyDerivation.Policy, new ManualClock(AppClock.Start));
    private readonly ClipboardCountdown _countdown = new(new FakeClipboard(), new ManualClock(AppClock.Start));
    private readonly EntriesViewModel _entries;

    public EntryRotateTests()
    {
        using (var vault = ClaimedVault.Open(_fixture.Path_, TempVault.Password))
        {
            vault.AddEntry(new VaultEntry { GroupPath = "api", Title = "token", Password = _old });
            vault.Save();
        }

        using (var master = TempVault.Secret(TempVault.Password))
        {
            Assert.Equal(UnlockOutcome.Opened, _session.TryUnlock(_fixture.Path_, master.Value));
        }

        _entries = new EntriesViewModel(_session, _countdown);
        _entries.Selected = _entries.Rows.Single(row => row.Path == "api/token");
    }

    public void Dispose()
    {
        _entries.Dispose();
        _countdown.Dispose();
        _session.Dispose();
        _fixture.Dispose();
    }

    /// <summary>Rotate opens the one generator for the item: nothing changes until its value is applied and saved.</summary>
    [Fact]
    public void Rotate_opens_the_generator_and_changes_the_password_only_on_Save()
    {
        var detail = _entries.Detail!;
        var name = new EntryName("api", "token");
        Assert.NotEmpty(detail.Created);
        Assert.Equal(detail.Created, detail.Rotated);

        detail.GeneratePasswordCommand.Press();
        var opened = detail.Generators.Shown!;
        Assert.Equal("token", opened.Place!.Name);
        var made = opened.Reveal()!;
        opened.UseCommand.Press();
        Assert.Equal(_old, _session.Unlocked!.Find(name)!.Password);

        detail.SaveCommand.Press();

        Assert.Equal(made, _session.Unlocked.Find(name)!.Password);
        Assert.Contains(_session.Unlocked.ReadHistory(name)!, revision => revision.Fields.Password == _old);
        Assert.EndsWith("today", detail.Rotated, StringComparison.Ordinal);
    }

    [Fact]
    public void Closing_the_generator_Rotate_opened_changes_nothing()
    {
        var detail = _entries.Detail!;
        detail.GeneratePasswordCommand.Press();
        detail.Generators.Shown!.CancelCommand.Execute(null);

        Assert.Null(detail.Generators.Shown);
        Assert.False(detail.IsEditing);
        Assert.Equal(_old, _session.Unlocked!.Find(new EntryName("api", "token"))!.Password);
        Assert.Empty(_session.Unlocked.ReadGeneratorHistory());
    }

    [Fact]
    public void Closing_the_generator_leaves_an_edit_already_open()
    {
        var detail = _entries.Detail!;
        detail.EditCommand.Press();
        detail.DraftUsername = "typed";
        detail.GeneratePasswordCommand.Press();
        detail.Generators.Shown!.CancelCommand.Execute(null);

        Assert.True(detail.IsEditing);
        Assert.Equal("typed", detail.DraftUsername);
    }

    [Fact]
    public void Generate_on_a_field_still_without_a_name_says_it_is_new()
    {
        var detail = _entries.Detail!;
        detail.BeginAddFieldCommand.Press();
        detail.EditedFields[^1].GenerateCommand.Execute(null);

        Assert.Equal("new field", detail.Generators.Shown!.Place!.Detail);
    }
}
