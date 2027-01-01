using Keypaste.Core;
using Keypaste.Core.Tests;
using Keypaste.Desktop.Session;
using Keypaste.Desktop.ViewModels.Items;
using Keypaste.Desktop.ViewModels.Projects;
using Keypaste.Desktop.ViewModels.Search;
using Keypaste.Desktop.ViewModels.Shell;
using Xunit;

namespace Keypaste.Desktop.Tests.Clipboard;

[Trait("Level", "Integration")]
public sealed class CopyUseTests : IDisposable
{
    private static readonly EntryName _login = new(string.Empty, "service");
    private readonly TempVault _fixture = new();
    private readonly ManualClock _clock = new(AppClock.Start);
    private readonly HeldClipboard _clipboard = new();
    private readonly AppVaultSession _session;
    private readonly ShellViewModel _shell;
    private int _handedBack;

    public CopyUseTests()
    {
        using (var vault = ClaimedVault.Open(_fixture.Path_, TempVault.Password))
        {
            vault.AddEntry(new VaultEntry { Title = _login.Title, Username = "login", Password = "invented" });
            Assert.True(vault.SetTotp(_login, "JBSWY3DPEHPK3PXP"));
            Assert.True(vault.SetFields(_login, [new FieldWrite("REGION", "east")]));
            Assert.True(vault.AddTag(_login, "env:shop"));
            ProjectVariables.Set(vault, "shop", "API_TOKEN", "invented-token");
            vault.AddEntry(new VaultEntry { Title = "empty" });
            vault.Save();
        }

        _session = new AppVaultSession(CheapKeyDerivation.Policy, _clock, home: _fixture.Home);
        Unlock();
        _shell = new ShellViewModel(_session, _fixture.Home, null, _clipboard, _clock, post: run => run())
        {
            HandBackFromSearch = () => _handedBack++,
        };
    }

    public void Dispose()
    {
        _shell.Dispose();
        _session.Dispose();
        _fixture.Dispose();
    }

    [Fact]
    public async Task A_refused_username_does_not_count_the_password_that_landed_while_it_waited()
    {
        var entries = Assert.IsType<EntriesViewModel>(_shell.Content);
        entries.Selected = entries.Rows.Single(row => row.Title == _login.Title);
        var detail = entries.Detail!;

        _clipboard.HoldWrites = true;
        var password = detail.CopyPasswordCommand.ExecuteAsync(null);
        var username = detail.CopyUsernameCommand.ExecuteAsync(null);
        await FinishAsync(password, username, refuseSecond: true);

        Assert.Equal(1, _clipboard.ClearCount);
        Assert.False(_shell.Clipboard.IsCounting);
        Assert.Equal(1UL, Assert.Single(_session.Unlocked!.ReadUses()).Value.Count);
    }

    [Theory]
    [InlineData(false, true)]
    [InlineData(true, true)]
    [InlineData(false, false)]
    [InlineData(true, false)]
    public async Task A_queued_project_copy_counts_its_sources_only_if_it_lands(bool wholeEnvironment, bool refuse)
    {
        using var projects = new EnvSetsViewModel(_session, _shell.Clipboard);
        projects.OpenCommand.Press("shop");
        var project = projects.OpenProject!;

        var earlier = HoldPlainCopy();
        var copy = wholeEnvironment
            ? project.Copy.CopyAsync("dev")
            : project.Table.CopyAsync(project.Table.SavedCell("API_TOKEN", "dev"));
        await FinishAsync(earlier, copy, refuse);

        var vault = _session.Unlocked!;
        var uses = vault.ReadUses();
        if (refuse)
        {
            Assert.Empty(uses);
            return;
        }

        Assert.True(_shell.Clipboard.IsCounting);
        Assert.Equal(wholeEnvironment ? 2 : 1, uses.Count);
        Assert.Equal(1UL, uses[vault.EntryUuid(ProjectVariables.Home("shop"))!].Count);
        if (wholeEnvironment)
        {
            Assert.Equal(1UL, uses[vault.EntryUuid(_login)!].Count);
        }
    }

    [Theory]
    [InlineData(nameof(SearchCopy.Password))]
    [InlineData(nameof(SearchCopy.Username))]
    [InlineData(nameof(SearchCopy.OneTimeCode))]
    public async Task Search_hands_back_only_after_its_own_copy_lands(string field)
    {
        var what = Enum.Parse<SearchCopy>(field);
        var search = _shell.SearchBar;
        search.IsFocused = true;
        search.Start(handsBack: true);
        search.Text = _login.Title;
        Assert.True(search.CanCopyChosen);

        var earlier = HoldPlainCopy();
        var copy = search.CopyChosenAsync(what);
        await FinishAsync(earlier, copy, refuseSecond: true);

        Assert.Equal(0, _handedBack);
        Assert.True(search.HandsBack);
        Assert.Empty(_session.Unlocked!.ReadUses());

        _clipboard.SetFails = false;
        Assert.True(await search.CopyChosenAsync(what));
        Assert.Equal(1, _handedBack);
        Assert.Equal(1UL, Assert.Single(_session.Unlocked!.ReadUses()).Value.Count);
    }

    [Fact]
    public async Task Search_does_not_copy_the_previous_password_for_a_missing_value()
    {
        ISearchBarHost search = _shell;
        var login = Assert.Single(search.Find(_login.Title, SearchScope.ThisVault));
        Assert.True(await search.CopyAsync(login, SearchCopy.Password));
        var empty = Assert.Single(search.Find("empty", SearchScope.ThisVault));

        Assert.False(await search.CopyAsync(empty, SearchCopy.Password));
        Assert.Equal(1, _clipboard.SetCount);
        Assert.Equal(1UL, Assert.Single(_session.Unlocked!.ReadUses()).Value.Count);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_password_returned_after_lock_is_cleared_and_cannot_count_in_a_new_unlock(bool queued)
    {
        ISearchBarHost search = _shell;
        var login = Assert.Single(search.Find(_login.Title, SearchScope.ThisVault));
        _clipboard.HoldWrites = true;
        var earlier = queued ? HoldPlainCopy() : Task.CompletedTask;
        var copy = search.CopyAsync(login, SearchCopy.Password);
        Assert.Equal(1, _clipboard.WritesInFlight);
        Assert.False(copy.IsCompleted);

        await _session.LockAsync(VaultLockReason.Manual);
        _shell.Dispose();
        await _session.LockFinished.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        Unlock();
        ReleaseWrites();
        await earlier;
        var copied = await copy;
        await _shell.Clipboard.SettledAsync();

        Assert.Equal(1, _clipboard.ClearCount);
        Assert.False(_clipboard.ContentWasSetAsASecret);
        Assert.False(_shell.Clipboard.IsCounting);
        Assert.Empty(_session.Unlocked!.ReadUses());
        Assert.False(copied);
    }

    [Fact]
    public async Task An_environment_copied_before_a_lock_is_cleared_and_cannot_count_in_a_new_unlock()
    {
        using var projects = new EnvSetsViewModel(_session, _shell.Clipboard);
        projects.OpenCommand.Press("shop");
        _clipboard.HoldWrites = true;
        var copy = projects.OpenProject!.Copy.CopyAsync("dev");
        Assert.Equal(1, _clipboard.WritesInFlight);

        await _session.LockAsync(VaultLockReason.Manual);
        _shell.Dispose();
        await _session.LockFinished.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        Unlock();
        ReleaseWrites();
        await copy;
        await _shell.Clipboard.SettledAsync();

        Assert.Equal(1, _clipboard.ClearCount);
        Assert.Empty(_session.Unlocked!.ReadUses());
    }

    private void Unlock()
    {
        using var password = TempVault.Secret(TempVault.Password);
        Assert.Equal(UnlockOutcome.Opened, _session.TryUnlock(_fixture.Path_, password.Value));
    }

    private Task<bool> HoldPlainCopy()
    {
        _clipboard.HoldWrites = true;
        return _shell.Clipboard.CopyPlainAsync("first", "Name");
    }

    private async Task FinishAsync(Task first, Task second, bool refuseSecond)
    {
        Assert.Equal(1, _clipboard.WritesInFlight);
        Assert.False(second.IsCompleted);
        _shell.Clipboard.Landed += (_, _, _) => _clipboard.SetFails = refuseSecond;
        ReleaseWrites();
        await Task.WhenAll(first, second);

        Assert.Equal(refuseSecond ? 1 : 2, _clipboard.SetCount);
        Assert.Equal(refuseSecond, _shell.Clipboard.Failure is not null);
    }

    private void ReleaseWrites()
    {
        _clipboard.HoldWrites = false;
        _clipboard.ReleaseWrites();
    }
}
