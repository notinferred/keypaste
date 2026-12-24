using Keypaste.Core;
using Keypaste.Core.Tests;
using Keypaste.Desktop.Resources;
using Keypaste.Desktop.Session;
using Keypaste.Desktop.ViewModels.Items;
using Keypaste.Desktop.ViewModels.Search;
using Keypaste.Desktop.ViewModels.Shell;
using Xunit;

namespace Keypaste.Desktop.Tests.Session;

/// <summary>What a search says it covers against what it covers, as vaults open, lock and close under it.</summary>
[Trait("Level", "Integration")]
public sealed class SearchAcrossVaultsTests : IDisposable
{
    private readonly TempVault _fixture = new();
    private readonly ManualClock _clock = new(AppClock.Start);
    private readonly OpenVaults _vaults;
    private readonly OpenVault _personal;
    private readonly OpenVault _acme;
    private readonly OpenVault _third;

    public SearchAcrossVaultsTests()
    {
        foreach (var name in new[] { "acme", "third" })
        {
            using var made = ClaimedVault.Create(PathOf(name), TempVault.Password, new ManualClock(AppClock.Start - TimeSpan.FromMinutes(1)));
            made.AddEntry(new VaultEntry { Title = "example-" + name, Username = "user-" + name, Password = "hidden-" + name });
            made.AddTag(new EntryName(string.Empty, "example-" + name), Favorites.Tag);
            made.Save();
        }

#pragma warning disable CA2000 // The open vaults own every session and authority made here.
        _vaults = new OpenVaults(
            new AppVaultSession(CheapKeyDerivation.Policy, _clock, home: _fixture.Home),
            () => new AppVaultSession(CheapKeyDerivation.Policy, _clock, home: _fixture.Home),
            (open, session) => new AppAuthority(session, approverOverride: null, () => new NobodyToAsk(), turns: open.Turns, otherKeys: () => open.KeysBesides(session), pairings: open.Pairings));
#pragma warning restore CA2000
        _personal = _vaults.InView;
        _acme = _vaults.Add();
        _third = _vaults.Add();
    }

    public void Dispose()
    {
        _vaults.Dispose();
        _fixture.Dispose();
    }

    /// <summary>A vault that opens joins the results at once, and in the next search, and the item in the pane stays open.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_vault_opened_under_a_search_of_every_vault_is_searched(bool favorites)
    {
        using var shell = Shell(favorites, third: false);
        shell.SearchBar.Run("example-acme");
        shell.SearchBar.Run("example");
        Assert.DoesNotContain("example-third", Found(shell));
        Assert.Equal("example-acme", Items(shell).Detail?.Title);

        Unlock(_third, "third");
        Tick();
        Assert.Equal(SearchScope.AllVaults, shell.SearchBar.Scope);
        Assert.Contains("example-third", Found(shell));
        Assert.Equal(("example-acme", Strings.AllVaults), (Items(shell).Detail?.Title, Items(shell).ListSubtitle));

        shell.SearchBar.Run("example");
        Assert.Contains("example-third", Found(shell));
    }

    /// <summary>A search run before the window has seen a vault open still covers it.</summary>
    [Fact]
    public void A_search_run_as_a_vault_opens_covers_it()
    {
        using var shell = Shell(favorites: false, third: false);
        shell.SearchBar.Run("example");
        Unlock(_third, "third");
        Assert.Equal(3, shell.Account.Vaults.Count);

        shell.SearchBar.Run("example-t");
        Assert.Equal(["example-third"], Found(shell));
    }

    /// <summary>The results hold nothing of a vault that locked or closed, and the search goes on over the others.</summary>
    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void A_vault_locked_or_closed_under_its_results_leaves_them(bool favorites, bool close)
    {
        using var shell = Shell(favorites, third: true);
        shell.SearchBar.Run("example");
        Assert.Contains("example-acme", Found(shell));
        Leave(shell, close);

        Assert.DoesNotContain("example-acme", Found(shell));
        Assert.Contains("example-third", Found(shell));
        Assert.Equal(SearchScope.AllVaults, shell.SearchBar.Scope);
    }

    /// <summary>With one vault left there is one scope, This vault.</summary>
    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void The_scope_is_This_vault_once_the_only_other_vault_is_gone(bool favorites, bool close)
    {
        using var shell = Shell(favorites, third: false);
        shell.SearchBar.Run("example");
        Leave(shell, close);

        Assert.DoesNotContain("example-acme", Found(shell));
        Assert.Equal((SearchScope.ThisVault, false), (shell.SearchBar.Scope, shell.SearchBar.HasScopeChoice));
    }

    /// <summary>The dropdown keeps nothing of a vault that locked or closed, open under the field or not, and doesn't open for it.</summary>
    [Theory]
    [InlineData(false, false, false, false)]
    [InlineData(false, false, false, true)]
    [InlineData(false, false, true, false)]
    [InlineData(false, false, true, true)]
    [InlineData(false, true, false, false)]
    [InlineData(false, true, false, true)]
    [InlineData(false, true, true, false)]
    [InlineData(false, true, true, true)]
    [InlineData(true, false, false, false)]
    [InlineData(true, false, false, true)]
    [InlineData(true, false, true, false)]
    [InlineData(true, false, true, true)]
    [InlineData(true, true, false, false)]
    [InlineData(true, true, false, true)]
    [InlineData(true, true, true, false)]
    [InlineData(true, true, true, true)]
    public void The_menu_lets_go_of_a_vault_that_left(bool favorites, bool close, bool third, bool focused)
    {
        using var shell = Shell(favorites, third);
        var bar = shell.SearchBar;
        bar.IsFocused = true;
        bar.Text = "example";
        Assert.Contains(bar.Suggestions, row => row.Text == "example-acme");
        Assert.Contains(_acme.Session, shell.VaultsHeldForSearch);
        bar.IsFocused = focused;
        Leave(shell, close);

        Assert.DoesNotContain(bar.Suggestions, row => row.Text == "example-acme");
        Assert.DoesNotContain(_acme.Session, shell.VaultsHeldForSearch);
        Assert.Equal((focused, "example"), (bar.IsDropdownOpen, bar.Text));
        Assert.Equal(focused && third, bar.Suggestions.Any(row => row.Text == "example-third"));

        bar.IsFocused = false;
        bar.IsFocused = true;
        Assert.Equal(third, bar.Suggestions.Any(row => row.Text == "example-third"));
        Assert.DoesNotContain(bar.Suggestions, row => row.Text == "example-acme");
    }

    /// <summary>The item chosen in the dropdown stays chosen as another vault locks, so Return copies no other in its place, and results already searched for don't bring the dropdown back.</summary>
    [Fact]
    public void A_vault_that_locks_leaves_the_choice_and_a_closed_menu_alone()
    {
        using var shell = Shell(favorites: false, third: true);
        var bar = shell.SearchBar;
        bar.IsFocused = true;
        bar.Start(handsBack: true);
        bar.Text = "example";

        for (var tries = 0; tries < 9 && bar.Suggestions.Single(row => row.IsActive).Text != "example-third"; tries++)
        {
            bar.MoveActive(1);
        }

        Leave(shell, close: false);
        Assert.Equal("example-third", bar.Suggestions.Single(row => row.IsActive).Text);

        bar.Run("example");
        Assert.False(bar.IsDropdownOpen);
        _vaults.LockAlone(_third);
        Tick();
        Assert.False(bar.IsDropdownOpen);
    }

    /// <summary>What a search that found nothing offers follows the open vaults: every vault while another is open to look in, clearing while none is.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void An_empty_search_offers_every_vault_only_while_another_is_open(bool close)
    {
        using var shell = Shell(favorites: false, third: false);
        shell.SearchBar.ScopeChoices.Single(choice => choice.Scope == SearchScope.ThisVault).Command.Execute(SearchScope.ThisVault);
        shell.SearchBar.Run("no-such-item");
        var (offersAll, offersClear) = Offers();
        Assert.Equal((true, false), (offersAll(), offersClear()));

        Leave(shell, close);
        Assert.Equal((false, true), (offersAll(), offersClear()));

        Unlock(_third, "third");
        Tick();
        Assert.Equal((true, false), (offersAll(), offersClear()));

        // Read as the list's buttons read them: again only when told, or when the list itself is another.
        (Func<bool> All, Func<bool> Clear) Offers()
        {
            EntriesViewModel? read = null;
            var (all, clear) = (false, false);
            void Read()
            {
                if (!ReferenceEquals(read, Items(shell)))
                {
                    read = Items(shell);
                    (all, clear) = (read.ListEmptyOffersAllVaults, read.ListEmptyOffersClearSearch);
                    read.PropertyChanged += (_, e) =>
                    {
                        all = e.PropertyName == nameof(EntriesViewModel.ListEmptyOffersAllVaults) ? read.ListEmptyOffersAllVaults : all;
                        clear = e.PropertyName == nameof(EntriesViewModel.ListEmptyOffersClearSearch) ? read.ListEmptyOffersClearSearch : clear;
                    };
                }
            }

            Read();
            return (() => { Read(); return all; }, () => { Read(); return clear; });
        }
    }

    /// <summary>With every open vault empty, a search of them all says so rather than naming the one in view.</summary>
    [Fact]
    public void A_search_of_empty_vaults_names_them_all()
    {
        foreach (var name in new[] { "empty", "vacant" })
        {
            using var made = ClaimedVault.Create(PathOf(name), TempVault.Password, new ManualClock(AppClock.Start));
            made.Save();
        }

        Unlock(_personal, "empty");
        Unlock(_acme, "vacant");
        using var shell = new ShellViewModel(_personal.Session, _fixture.Home, authority: null, clock: _clock) { Vaults = _vaults };
        shell.SelectedSidebarRow = shell.Place(ItemPlace.All);
        Assert.Equal("Search empty", shell.SearchPlaceholder);
        shell.SearchBar.ScopeChoices.Single(choice => choice.Scope == SearchScope.AllVaults).Command.Execute(SearchScope.AllVaults);
        Assert.Equal((Strings.SearchAllVaults, Strings.SearchAllVaults), (shell.SearchPlaceholder, shell.SearchBar.Placeholder));
    }

    /// <summary>An item chosen from the dropdown opens in its own vault, a search says its count once, and none finds a hidden value.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void An_item_chosen_from_the_menu_opens_in_its_vault_and_hidden_values_find_nothing(bool favorites)
    {
        using var shell = Shell(favorites, third: true);
        shell.SearchBar.Run("hidden-acme");
        Assert.Empty(Found(shell));
        List<string> said = [];
        shell.SearchBar.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(SearchBarViewModel.Announcement))
            {
                said.Add(shell.SearchBar.Announcement);
            }
        };
        shell.SearchBar.Run("example-acme");
        Assert.Single(said);
        shell.SearchBar.IsFocused = true;
        shell.SearchBar.Text = "example-third";
        shell.SearchBar.MoveActive(1);
        var chosen = shell.SearchBar.Suggestions.Single(row => row.IsActive);
        Assert.Equal("example-third", chosen.Text);
        shell.SearchBar.ChooseCommand.Execute(chosen);

        var items = Assert.IsType<EntriesViewModel>(shell.Content);
        Assert.Equal(("example-third", "third"), (items.Detail?.Title, items.ListSubtitle));
        Assert.Equal(favorites ? SearchScope.ThisVault : SearchScope.AllVaults, shell.SearchBar.Scope);
    }

    private string PathOf(string name) => Path.Combine(_fixture.Home, name + ".kdbx");

    private void Tick() => _clock.Advance(TimeSpan.FromSeconds(1));

    private void Leave(ShellViewModel shell, bool close)
    {
        if (close)
        {
            shell.CloseVault(shell.Account.Vaults.Single(vault => vault.Title == "acme"));
        }
        else
        {
            _vaults.LockAlone(_acme);
        }

        Tick();
    }

    private void Unlock(OpenVault vault, string name)
    {
        using var master = TempVault.Secret(TempVault.Password);
        Assert.Equal(UnlockOutcome.Opened, vault.Session.TryUnlock(PathOf(name), master.Value));
    }

    private ShellViewModel Shell(bool favorites, bool third)
    {
        Unlock(_personal, Path.GetFileNameWithoutExtension(_fixture.Path_));
        Unlock(_acme, "acme");

        if (third)
        {
            Unlock(_third, "third");
        }

        Assert.Equal(WriteOutcome.Saved, _personal.Session.Write(vault => vault.ReadEntries().All(entry => vault.AddTag(EntryName.Of(entry), Favorites.Tag)), added => added).Outcome);
        var shell = new ShellViewModel(_personal.Session, _fixture.Home, authority: null, clock: _clock) { Vaults = _vaults };
        shell.SelectedSidebarRow = shell.Place(favorites ? ItemPlace.Favorites : ItemPlace.All);
        shell.SearchBar.ScopeChoices.Single(choice => choice.Scope == SearchScope.AllVaults).Command.Execute(SearchScope.AllVaults);
        return shell;
    }

    private static IReadOnlyList<string> Found(ShellViewModel shell) => [.. Items(shell).Rows.Select(row => row.Title)];

    private static EntriesViewModel Items(ShellViewModel shell) => Assert.IsType<EntriesViewModel>(shell.Content);
}
