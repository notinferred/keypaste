using Keypaste.Core;
using Keypaste.Core.Tests;
using Keypaste.Desktop.Clipboard;
using Keypaste.Desktop.Resources;
using Keypaste.Desktop.Session;
using Keypaste.Desktop.Tests.Clipboard;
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

    /// <summary>All items keeps to its vault once a search of every vault is cleared, whatever opens after.</summary>
    [Fact]
    public void All_items_lists_no_other_vault_after_a_search_a_lock_and_an_unlock()
    {
        using var shell = Shell(favorites: false, third: false);
        shell.SearchBar.Run("example");
        Leave(shell, close: false);
        shell.SearchBar.Clear();
        Assert.DoesNotContain("example-acme", Found(shell));

        Unlock(_acme, "acme");
        Tick();
        Assert.DoesNotContain("example-acme", Found(shell));
        Assert.Equal(shell.Account.Vaults[0].Title, Items(shell).ListSubtitle);
    }

    /// <summary>What Return would copy goes with its vault: nothing is chosen in its place, and no key copies another item until the person chooses again or types.</summary>
    [Theory]
    [InlineData(true, true, false)]
    [InlineData(true, true, true)]
    [InlineData(true, false, false)]
    [InlineData(false, true, false)]
    [InlineData(false, false, false)]
    public async Task No_key_copies_another_item_once_the_chosen_ones_vault_is_gone(bool handsBack, bool third, bool close)
    {
        var clipboard = new FakeClipboard();
        using var shell = Shell(favorites: false, third, clipboard);
        var bar = shell.SearchBar;
        Pick(bar, handsBack, "example-acme");
        Leave(shell, close);
        Assert.True(bar.IsDropdownOpen);
        Assert.DoesNotContain(bar.Suggestions, row => row.IsActive);

        // A second change, and the ticks after it, bring no choice back.
        Tick();
        await bar.ReturnAsync(command: true);
        Assert.False(await bar.CopyChosenAsync(SearchCopy.Username));

        if (handsBack)
        {
            await bar.ReturnAsync(command: false);
            Assert.Equal((true, true), (bar.HandsBack, bar.IsDropdownOpen));
        }

        Assert.Null(clipboard.Content);

        bar.MoveActive(1);
        PickOn(bar, "example");
        await bar.ReturnAsync(command: true);
        Assert.NotNull(clipboard.Content);
    }

    /// <summary>⌘Return with nothing chosen copies the first item, but not one that became first as a vault went; typing again starts afresh.</summary>
    [Fact]
    public async Task The_first_item_is_copied_only_in_the_search_it_was_first_in()
    {
        var clipboard = new FakeClipboard();
        using var shell = Shell(favorites: false, third: false, clipboard);
        var bar = shell.SearchBar;
        bar.IsFocused = true;
        bar.Text = "acme";
        Assert.Equal("example-acme", bar.Suggestions.First(row => row.Kind == SuggestionKind.Item).Text);
        bar.Text = "example";
        var first = bar.Suggestions.First(row => row.Kind == SuggestionKind.Item).Text;
        Leave(shell, close: false);
        await bar.ReturnAsync(command: true);
        Assert.Equal(first != "example-acme", clipboard.Content is not null);

        bar.Text = "exampl";
        await bar.ReturnAsync(command: true);
        Assert.NotNull(clipboard.Content);
    }

    /// <summary>Between a lock and the window hearing of it, Return copies nothing either.</summary>
    [Fact]
    public async Task Return_copies_nothing_from_a_vault_that_has_just_locked()
    {
        var clipboard = new FakeClipboard();
        using var shell = Shell(favorites: false, third: true, clipboard);
        Pick(shell.SearchBar, handsBack: true, "example-third");
        await shell.SearchBar.ReturnAsync(command: true);
        Assert.NotNull(clipboard.Content);
        clipboard.Plant("someone else's");
        Pick(shell.SearchBar, handsBack: true, "example-acme");
        _vaults.LockAlone(_acme);

        await shell.SearchBar.ReturnAsync(command: false);
        Assert.Equal("someone else's", clipboard.Content);
    }

    /// <summary>A choice in a vault that stays open survives another's lock, with one other vault as with two.</summary>
    [Fact]
    public void A_choice_stays_when_the_only_other_vault_locks()
    {
        using var shell = Shell(favorites: false, third: false);
        Assert.Equal(WriteOutcome.Saved, _personal.Session.Write(vault => { vault.AddEntry(new VaultEntry { Title = "example-two", Password = "hidden-two" }); return true; }, added => added).Outcome);
        var bar = shell.SearchBar;

        foreach (var title in new[] { "example", "example-two" })
        {
            Pick(bar, handsBack: true, title);
            Leave(shell, close: false);
            Assert.Equal((title, "example", true), (bar.Suggestions.Single(row => row.IsActive).Text, bar.Text, bar.IsDropdownOpen));
            Unlock(_acme, "acme");
            Tick();
            Assert.Equal(title, bar.Suggestions.Single(row => row.IsActive).Text);
            bar.ScopeChoices.Single(choice => choice.Scope == SearchScope.AllVaults).Command.Execute(SearchScope.AllVaults);
        }
    }

    /// <summary>A closed dropdown neither opens nor shows for a moment as the only other vault locks.</summary>
    [Fact]
    public void A_closed_menu_stays_closed_when_the_only_other_vault_locks()
    {
        using var shell = Shell(favorites: false, third: false);
        var bar = shell.SearchBar;
        bar.IsFocused = true;
        bar.Text = "example";
        bar.ChooseCommand.Execute(bar.Suggestions.Single(row => row.Text == "example"));
        Assert.False(bar.IsDropdownOpen);
        var opened = 0;
        bar.PropertyChanged += (_, e) => opened += e.PropertyName == nameof(SearchBarViewModel.IsDropdownOpen) ? 1 : 0;
        Leave(shell, close: false);
        Assert.Equal((0, false), (opened, bar.IsDropdownOpen));
    }

    /// <summary>An edit counted between a lock and the tick hides no lock from it, so the results let go all the same.</summary>
    [Fact]
    public void An_edit_between_a_lock_and_the_tick_hides_no_lock()
    {
        using var shell = Shell(favorites: false, third: true);
        shell.SearchBar.Run("example");
        _vaults.LockAlone(_acme);
        Assert.Equal(WriteOutcome.Saved, _personal.Session.Write(vault => { vault.AddEntry(new VaultEntry { Title = "notes", Password = "n" }); return true; }, added => added).Outcome);
        Tick();
        Assert.DoesNotContain("example-acme", Found(shell));
        Assert.DoesNotContain(_acme.Session, shell.VaultsHeldForSearch);
    }

    /// <summary>The filter form lets go of a gone vault's folders and field names, chosen or not, and keeps the rest of what it was given.</summary>
    [Theory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, false)]
    public void The_filter_form_lets_go_of_a_vault_that_left(bool open, bool close)
    {
        Unlock(_acme, "acme");
        Assert.Equal(WriteOutcome.Saved, _acme.Session.Write(vault =>
        {
            vault.AddEntry(new VaultEntry { GroupPath = "acme-folder", Title = "in-folder", Password = "f" });
            return vault.SetFields(new EntryName("acme-folder", "in-folder"), [new FieldWrite("acme-field", "v", Protect: false)]);
        }, added => added).Outcome);
        _vaults.LockAlone(_acme);
        using var shell = Shell(favorites: false, third: true);
        var bar = shell.SearchBar;
        bar.IsFilterOpen = true;
        bar.FormTitle = "typed";
        bar.FormFolder = bar.FolderChoices.Single(choice => choice.Label == "acme-folder");
        bar.FormField = bar.FieldChoices.Single(choice => choice.Label == "acme-field");
        bar.IsFilterOpen = open;
        Leave(shell, close);

        Assert.DoesNotContain(bar.FolderChoices, choice => choice.Label == "acme-folder");
        Assert.DoesNotContain(bar.FieldChoices, choice => choice.Label == "acme-field");
        Assert.Equal((string.Empty, string.Empty, "typed"), (bar.FormFolder.Value, bar.FormField.Value, bar.FormTitle));
    }

    /// <summary>What is being typed over results stays as another vault locks, and so do the results' own words.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_lock_while_typing_over_results_keeps_what_is_typed(bool third)
    {
        using var shell = Shell(favorites: false, third);
        shell.SearchBar.Run("example");
        shell.SearchBar.IsFocused = true;
        shell.SearchBar.Text = "tes";
        Leave(shell, close: false);
        Assert.Equal(("tes", "example"), (shell.SearchBar.Text, shell.SearchBar.Query));
        Assert.DoesNotContain("example-acme", Found(shell));
    }

    private static void Pick(SearchBarViewModel bar, bool handsBack, string title)
    {
        bar.IsFocused = true;
        bar.Start(handsBack);
        bar.Text = string.Empty;
        bar.Text = "example";
        PickOn(bar, title);
    }

    private static void PickOn(SearchBarViewModel bar, string title)
    {
        for (var tries = 0; tries < 12 && bar.Suggestions.FirstOrDefault(row => row.IsActive)?.Text != title; tries++)
        {
            bar.MoveActive(1);
        }

        Assert.Equal((title, SuggestionKind.Item), (bar.Suggestions.Single(row => row.IsActive).Text, bar.Suggestions.Single(row => row.IsActive).Kind));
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

    private ShellViewModel Shell(bool favorites, bool third, IAppClipboard? clipboard = null)
    {
        Unlock(_personal, Path.GetFileNameWithoutExtension(_fixture.Path_));
        Unlock(_acme, "acme");

        if (third)
        {
            Unlock(_third, "third");
        }

        Assert.Equal(WriteOutcome.Saved, _personal.Session.Write(vault => vault.ReadEntries().All(entry => vault.AddTag(EntryName.Of(entry), Favorites.Tag)), added => added).Outcome);
        var shell = new ShellViewModel(_personal.Session, _fixture.Home, authority: null, clipboard: clipboard, clock: _clock) { Vaults = _vaults };
        shell.SelectedSidebarRow = shell.Place(favorites ? ItemPlace.Favorites : ItemPlace.All);
        shell.SearchBar.ScopeChoices.Single(choice => choice.Scope == SearchScope.AllVaults).Command.Execute(SearchScope.AllVaults);
        return shell;
    }

    private static IReadOnlyList<string> Found(ShellViewModel shell) => [.. Items(shell).Rows.Select(row => row.Title)];

    private static EntriesViewModel Items(ShellViewModel shell) => Assert.IsType<EntriesViewModel>(shell.Content);
}
