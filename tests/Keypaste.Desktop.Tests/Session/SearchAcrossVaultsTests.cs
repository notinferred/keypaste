using Keypaste.Core;
using Keypaste.Core.Tests;
using Keypaste.Desktop.Clipboard;
using Keypaste.Desktop.Navigation;
using Keypaste.Desktop.Resources;
using Keypaste.Desktop.Session;
using Keypaste.Desktop.Tests.Clipboard;
using Keypaste.Desktop.Tests.ViewModels.Agents;
using Keypaste.Desktop.ViewModels.Items;
using Keypaste.Desktop.ViewModels.Search;
using Keypaste.Desktop.ViewModels.Shell;
using Keypaste.Desktop.ViewModels.Vaults;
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
        Assert.Equal("example-acme", Items(shell).Detail?.Title);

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
        Assert.Equal(("example-third", "third"), (items.Detail?.Title, shell.VaultHeading.Title));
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
        Assert.Equal(shell.Account.Vaults[0].Title, shell.VaultHeading.Title);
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

    /// <summary>⌘Return with nothing highlighted copies nothing, whichever item is first and however it became so.</summary>
    [Fact]
    public async Task The_first_item_is_not_copied_unless_it_is_chosen()
    {
        var clipboard = new FakeClipboard();
        using var shell = Shell(favorites: false, third: false, clipboard);
        var bar = shell.SearchBar;
        bar.IsFocused = true;
        bar.Text = "acme";
        Assert.Equal("example-acme", bar.Suggestions.First(row => row.Kind == SuggestionKind.Item).Text);
        bar.Text = "example";
        await bar.ReturnAsync(command: true);
        Assert.Null(clipboard.Content);
        Leave(shell, close: false);
        await bar.ReturnAsync(command: true);
        Assert.Null(clipboard.Content);

        bar.Text = "exampl";
        PickOn(bar, "example");
        await bar.ReturnAsync(command: true);
        Assert.NotNull(clipboard.Content);
    }

    /// <summary>
    /// Only the person moves the choice: whatever else happens, in whatever order, the suggestion chosen stays chosen or nothing is, what is
    /// typed stays, and a copy takes the item shown chosen or none.
    /// </summary>
    [Theory]
    [MemberData(nameof(Orders))]
    public async Task Nothing_but_the_person_moves_the_choice(int order)
    {
        var random = new Random(order);
        var clipboard = new FakeClipboard();
        using var shell = Shell(favorites: random.Next(4) == 0, third: random.Next(2) == 0, clipboard, two: true);
        var passwords = new Dictionary<string, string> { ["example"] = TempVault.ExamplePassword, ["example-two"] = "hidden-example-two", ["example-acme"] = "hidden-acme", ["example-third"] = "hidden-third" };
        var bar = shell.SearchBar;
        var handsBack = random.Next(3) > 0;
        bar.IsFocused = true;
        bar.Start(handsBack);
        bar.Text = "example";
        List<string> done = [];
        var added = 0;

        for (var step = 0; step < 14; step++)
        {
            if (random.Next(4) == 0)
            {
                bar.MoveActive(random.Next(2) == 0 ? 1 : -1);
                done.Add("move to " + Chosen());
                continue;
            }

            var (before, open, typed) = (Chosen(), bar.IsDropdownOpen, bar.Text);
            done.Add(Happen(random.Next(9)));
            Assert.True(Chosen() is not { } now || now == before, $"{before} became {Chosen()}: {string.Join(", ", done)}");
            Assert.Equal((open, typed), (bar.IsDropdownOpen, bar.Text));
        }

        // Once without a tick and once after one, so a copy never outruns the lock either.
        for (var last = 0; last < 2; last++)
        {
            var chosen = bar.Suggestions.FirstOrDefault(row => row.IsActive);
            clipboard.Plant("someone else's");
            await bar.ReturnAsync(command: true);
            Assert.True(
                clipboard.Content == "someone else's" || (chosen is not null && clipboard.Content == passwords.GetValueOrDefault(chosen.Text, "hidden-" + chosen.Text)),
                $"{chosen?.Text ?? "nothing"} chosen, another copied: {string.Join(", ", done)}");
            Tick();
        }

        string? Chosen() => bar.Suggestions.SingleOrDefault(row => row.IsActive) is { } row ? row.Kind + " " + row.Text + " " + row.Item?.Uuid : null;

        string Happen(int what)
        {
            var vault = random.Next(2) == 0 ? _acme : _third;
            var name = ReferenceEquals(vault, _acme) ? "acme" : "third";

            switch (what)
            {
                case 0 or 1 when vault.Session.IsUnlocked:
                    _vaults.LockAlone(vault);
                    return "lock " + name;
                case 0 or 1 or 2 when !vault.Session.IsUnlocked:
                    Unlock(vault, name);
                    return "unlock " + name;
                case 3:
                    Edit(_personal, "note-" + added++);
                    return "edit";
                case 4:
                    Edit(_personal, "example-more-" + added++);
                    return "edit what is found";
                case 5 when bar.OfferedScopes[random.Next(bar.OfferedScopes.Count)] is var scope:
                    bar.ChooseScopeCommand.Execute(scope);
                    return "scope " + scope;
                case 6:
                    shell.CountWhenAVaultChanged();
                    return "hear of the vaults";
                default:
                    Tick();
                    return "tick";
            }
        }
    }

    public static TheoryData<int> Orders => [.. Enumerable.Range(1, 60)];

    /// <summary>The one vault left is edited, or merges another program's save, before the window hears that the other locked.</summary>
    [Theory]
    [InlineData("example-acme", false)]
    [InlineData("example-acme", true)]
    [InlineData("example-two", false)]
    [InlineData("example-two", true)]
    public async Task A_change_before_the_lock_is_heard_chooses_nothing_else(string picked, bool elsewhere)
    {
        var clipboard = new FakeClipboard();
        using var shell = Shell(favorites: false, third: false, clipboard, two: true);
        var bar = shell.SearchBar;
        Pick(bar, handsBack: true, picked);
        _vaults.LockAlone(_acme);

        if (elsewhere)
        {
            using (var other = ClaimedVault.Open(_fixture.Path_, TempVault.Password))
            {
                other.AddEntry(new VaultEntry { Title = "synced", Password = "from-another-device" });
                other.Save();
            }

            _personal.Session.Merge();
            Assert.NotNull(_personal.Session.Unlocked!.Find(new EntryName(string.Empty, "synced")));
        }
        else
        {
            Edit(_personal, "notes");
        }

        var left = picked == "example-two" ? picked : null;
        Assert.Equal(left, bar.Suggestions.SingleOrDefault(row => row.IsActive)?.Text);
        Tick();
        Assert.Equal(left, bar.Suggestions.SingleOrDefault(row => row.IsActive)?.Text);
        Assert.StartsWith(left ?? UseText.ItemsSelected(0), bar.Announcement, StringComparison.Ordinal);
        await bar.ReturnAsync(command: false);
        Assert.Equal(left is null ? null : "hidden-example-two", clipboard.Content);
    }

    /// <summary>The vault in view locks with the choice in the other: Return copies that item or nothing, and never runs a search in its place.</summary>
    [Fact]
    public async Task Return_runs_no_search_once_the_vault_in_view_locked()
    {
        var clipboard = new FakeClipboard();
        using var shell = Shell(favorites: false, third: false, clipboard, two: true);
        shell.ShowVaultFromMenuCommand.Execute(shell.VaultMenuRows.Single(row => row.Title == "acme"));
        shell.SearchBar.ChooseScopeCommand.Execute(SearchScope.AllVaults);
        Pick(shell.SearchBar, handsBack: true, "example-two");
        Leave(shell, close: false);
        Assert.Equal(("example-two", SearchScope.AllVaults), (shell.SearchBar.Suggestions.SingleOrDefault(row => row.IsActive)?.Text, shell.SearchBar.Scope));

        await shell.SearchBar.ReturnAsync(command: false);
        Assert.Equal(("hidden-example-two", string.Empty), (clipboard.Content, shell.SearchBar.Query));
    }

    /// <summary>All vaults stands in for This vault only while the vault in view is locked; chosen by the person it stays.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void This_vault_comes_back_with_the_vault_in_view(bool choseAll)
    {
        using var shell = Shell(favorites: false, third: false, two: true);
        var bar = shell.SearchBar;
        shell.ShowVaultFromMenuCommand.Execute(shell.VaultMenuRows.Single(row => row.Title == "acme"));
        bar.ChooseScopeCommand.Execute(choseAll ? SearchScope.AllVaults : SearchScope.ThisVault);
        Leave(shell, close: false);
        Assert.Equal((SearchScope.AllVaults, false), (bar.Scope, bar.HasScopeChoice));
        bar.IsFocused = true;
        bar.Text = "example-two";
        Assert.Contains(bar.Suggestions, row => row.Text == "example-two" && row.Kind == SuggestionKind.Item);

        Unlock(_acme, "acme");
        Tick();
        // All vaults stays offered with both open, but the person's own scope is the one in force.
        Assert.Equal(choseAll ? SearchScope.AllVaults : SearchScope.ThisVault, bar.Scope);
    }

    /// <summary>
    /// Handing back, only the person's own act chooses an item in a search that had found none: a wider scope has the first one chosen and
    /// said, and one that arrives as a vault opens is listed and no more, so Return searches.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Only_a_chosen_scope_chooses_an_item_that_comes_into_an_empty_copy_search(bool widens)
    {
        var clipboard = new FakeClipboard();
        using var shell = Shell(favorites: false, third: true, clipboard);
        var bar = shell.SearchBar;
        bar.IsFocused = true;

        if (widens)
        {
            bar.ChooseScopeCommand.Execute(SearchScope.ThisVault);
        }
        else
        {
            Leave(shell, close: false);
        }

        bar.Start(handsBack: true);
        bar.Text = "acme";
        Assert.DoesNotContain(bar.Suggestions, row => row.Kind == SuggestionKind.Item);

        if (widens)
        {
            bar.ChooseScopeCommand.Execute(SearchScope.AllVaults);
        }
        else
        {
            Unlock(_acme, "acme");
            Tick();
        }

        Assert.Contains(bar.Suggestions, row => row.Text == "example-acme");
        var chosen = bar.Suggestions.SingleOrDefault(row => row.IsActive);
        Assert.Equal((widens ? "example-acme" : null, chosen?.ToString() ?? string.Empty), (chosen?.Text, bar.Announcement));
        await bar.ReturnAsync(command: false);
        Assert.Equal((widens ? "hidden-acme" : null, widens ? string.Empty : "acme"), (clipboard.Content, bar.Query));
    }

    /// <summary>An item that arrives by itself is copied by no key, under typed text or a closed dropdown, until the person types.</summary>
    [Theory]
    [InlineData(false, "acme")]
    [InlineData(false, "")]
    [InlineData(true, "acme")]
    [InlineData(true, "")]
    public async Task An_item_that_arrives_by_itself_is_not_copied(bool handsBack, string typed)
    {
        var clipboard = new FakeClipboard();
        using var shell = Shell(favorites: false, third: true, clipboard);
        var bar = shell.SearchBar;

        foreach (var open in new[] { _personal, _third })
        {
            Assert.Equal(WriteOutcome.Saved, open.Session.Write(vault => vault.ReadEntries().All(entry => vault.RemoveTags(EntryName.Of(entry), [Favorites.Tag])), done => done).Outcome);
        }

        Leave(shell, close: false);
        bar.IsFocused = true;
        bar.Start(handsBack);
        bar.Text = typed;
        Assert.DoesNotContain(bar.Suggestions, row => row.Kind == SuggestionKind.Item);

        Unlock(_acme, "acme");
        Tick();
        Assert.Contains(bar.Suggestions, row => row.Text == "example-acme");
        await bar.ReturnAsync(command: true);
        await bar.CopyChosenAsync(SearchCopy.Username);
        await bar.ReturnAsync(command: false);
        Assert.Null(clipboard.Content);

        bar.IsFocused = true;
        bar.Start(handsBack);
        bar.Text = "example-a";

        if (!handsBack)
        {
            PickOn(bar, "example-acme");
        }

        await bar.ReturnAsync(command: true);
        Assert.Equal("hidden-acme", clipboard.Content);
    }

    /// <summary>While All vaults stands in for the locked vault in view, each item names its vault, with one other open as with two, and no longer once This vault is back.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void An_item_names_its_vault_while_the_vault_in_view_is_locked(bool third)
    {
        using var shell = Shell(favorites: false, third);
        var bar = shell.SearchBar;
        bar.ChooseScopeCommand.Execute(SearchScope.ThisVault);
        _vaults.LockAlone(_personal);
        Tick();
        bar.IsFocused = true;
        Assert.Equal("acme", bar.Suggestions.Single(row => row.Text == "example-acme").Trail);
        bar.Text = "example-a";
        Assert.Equal("user-acme" + UseText.DetailSeparator + "acme", bar.Suggestions.Single(row => row.Text == "example-acme").Detail);

        Unlock(_personal, Path.GetFileNameWithoutExtension(_fixture.Path_));
        shell.ShowVaultFromMenuCommand.Execute(shell.VaultMenuRows.Single(row => row.Title == "acme"));
        Tick();
        bar.Text = "example-ac";
        Assert.Equal((SearchScope.ThisVault, "user-acme"), (bar.Scope, bar.Suggestions.Single(row => row.Text == "example-acme").Detail));
    }

    /// <summary>Once the field is left, what was last said names no item of a vault that has locked; a choice lost in the field is said once.</summary>
    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void What_was_said_lets_go_of_a_locked_vaults_item(bool handsBack, bool left)
    {
        using var shell = Shell(favorites: false, third: false);
        Pick(shell.SearchBar, handsBack, "example-acme");
        Assert.Contains("acme", shell.SearchBar.Announcement, StringComparison.Ordinal);
        shell.SearchBar.IsFocused = !left;
        List<string> said = [];
        shell.SearchBar.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(SearchBarViewModel.Announcement))
            {
                said.Add(shell.SearchBar.Announcement);
            }
        };
        _vaults.LockAlone(_acme);
        Edit(_personal, "notes");
        Tick();
        Tick();
        Assert.Equal([left ? string.Empty : UseText.ItemsSelected(0)], said);
    }

    /// <summary>The dropdown's next reading holds an item added or merged since it was first filled, and none removed since.</summary>
    [Fact]
    public void An_item_added_since_is_suggested()
    {
        using var shell = Shell(favorites: false, third: true);
        var bar = shell.SearchBar;
        bar.IsFocused = true;
        bar.Text = "example";
        Edit(_personal, "example-new");
        Edit(_third, "example-other");
        bar.Text = "example-n";
        Assert.Contains(bar.Suggestions, row => row.Text == "example-new");
        bar.Text = "example-o";
        Assert.Contains(bar.Suggestions, row => row.Text == "example-other");

        Assert.Equal(WriteOutcome.Saved, _personal.Session.Write(vault => vault.RemoveEntry(new EntryName(string.Empty, "example-new")) != DeletionOutcome.NothingMatched, gone => gone).Outcome);
        bar.Text = "example-n";
        Assert.DoesNotContain(bar.Suggestions, row => row.Text == "example-new");
    }

    private static void Edit(OpenVault open, string title) =>
        Assert.Equal(WriteOutcome.Saved, open.Session.Write(vault => { vault.AddEntry(new VaultEntry { Title = title, Password = "hidden-" + title }); return true; }, added => added).Outcome);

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
        using var shell = Shell(favorites: false, third: false, two: true);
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

    [Fact]
    public void The_last_vaults_lock_empties_the_filter_even_without_a_vault_list()
    {
        AddFilters(_fixture.Path_, "last");
        Unlock(_personal, Path.GetFileNameWithoutExtension(_fixture.Path_));
        using var shell = new ShellViewModel(_personal.Session, _fixture.Home, authority: null, clock: _clock);
        var bar = shell.SearchBar;
        bar.IsFilterOpen = true;
        bar.FormFolder = bar.FolderChoices.Single(choice => choice.Label == "last-folder");
        bar.FormField = bar.FieldChoices.Single(choice => choice.Label == "last-field");

        _personal.Session.Lock(VaultLockReason.Manual);

        Assert.Equal(string.Empty, Assert.Single(bar.FolderChoices).Value);
        Assert.Equal(string.Empty, Assert.Single(bar.FieldChoices).Value);
        Assert.Empty(bar.FormText());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void An_open_filter_keeps_only_choices_still_available_when_a_vault_locks(bool keepSelection)
    {
        AddFilters(PathOf("acme"), "acme");
        AddFilters(_fixture.Path_, "kept");
        using var shell = Shell(favorites: false, third: true);
        var bar = shell.SearchBar;
        bar.IsFilterOpen = true;
        var chosen = keepSelection ? "kept" : "acme";
        bar.FormFolder = bar.FolderChoices.Single(choice => choice.Value == chosen + "-folder");
        bar.FormField = bar.FieldChoices.Single(choice => choice.Value == chosen + "-field");
        bar.FormTitle = "unfinished";

        _vaults.LockAlone(_acme);

        Assert.True(bar.IsFilterOpen);
        Assert.Equal([string.Empty, "kept-folder", "kept-other"], bar.FolderChoices.Select(choice => choice.Value));
        Assert.Equal([string.Empty, "kept-field", "kept-other"], bar.FieldChoices.Select(choice => choice.Value));
        Assert.Equal(keepSelection ? "title:unfinished folder:kept-folder field:kept-field" : "title:unfinished", bar.FormText());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_lock_removes_the_vaults_filter_terms_including_the_ones_without_a_row(bool open)
    {
        AddFilters(PathOf("acme"), "acme");
        AddFilters(_fixture.Path_, "kept");
        using var shell = Shell(favorites: false, third: false);
        var bar = shell.SearchBar;
        bar.Text = "folder:acme-folder field:acme-field folder:acme-other field:acme-other tag:test tag:extra words";
        bar.IsFilterOpen = true;
        Assert.Contains("field:acme-other", bar.FormText(), StringComparison.Ordinal);
        Assert.NotNull(bar.FormFolder);
        Assert.NotNull(bar.FormField);
        Assert.Equal(("acme-folder", "acme-field"), (bar.FormFolder.Value, bar.FormField.Value));
        bar.IsFilterOpen = open;

        Leave(shell, close: false);

        Assert.DoesNotContain(bar.FolderChoices, choice => choice.Value.StartsWith("acme-", StringComparison.Ordinal));
        Assert.DoesNotContain(bar.FieldChoices, choice => choice.Value.StartsWith("acme-", StringComparison.Ordinal));
        Assert.Equal("tag:test tag:extra words", bar.FormText());
        if (!open)
        {
            bar.IsFilterOpen = true;
        }

        Assert.Equal("tag:test tag:extra words", bar.FormText());
        Assert.Contains(bar.FolderChoices, choice => choice.Value == "kept-folder");
        Assert.Contains(bar.FieldChoices, choice => choice.Value == "kept-field");
    }

    [Fact]
    public void An_applied_choice_does_not_return_to_the_form_from_the_search_bar_after_a_lock()
    {
        AddFilters(PathOf("acme"), "acme");
        using var shell = Shell(favorites: false, third: false);
        var bar = shell.SearchBar;
        bar.IsFilterOpen = true;
        bar.FormFolder = bar.FolderChoices.Single(choice => choice.Value == "acme-folder");
        bar.FormField = bar.FieldChoices.Single(choice => choice.Value == "acme-field");
        bar.ApplyFilterCommand.Execute(null);
        Assert.False(bar.IsFilterOpen);

        Leave(shell, close: false);
        bar.IsFilterOpen = true;

        Assert.Equal("folder:acme-folder field:acme-field", bar.Query);
        Assert.Equal(bar.Query, bar.Text);
        Assert.Empty(bar.FormText());
        Assert.Equal(string.Empty, Assert.Single(bar.FolderChoices).Value);
        Assert.Equal(string.Empty, Assert.Single(bar.FieldChoices).Value);
    }

    [Fact]
    public void A_lock_keeps_shared_names_other_vaults_terms_and_what_was_typed_by_hand()
    {
        AddFilters(PathOf("acme"), "shared");
        AddFilters(_fixture.Path_, "shared");
        AddFilters(PathOf("third"), "gone");
        using var shell = Shell(favorites: false, third: true);
        var bar = shell.SearchBar;
        const string typed = "folder:shared-folder field:shared-field field:gone-other folder:shared-other field:typed words";
        bar.Text = typed;
        bar.IsFilterOpen = true;

        _vaults.LockAlone(_acme);
        _vaults.LockAlone(_third);

        Assert.Equal(typed, bar.Text);
        Assert.Equal("folder:shared-folder field:shared-field folder:shared-other field:typed words", bar.FormText());
        bar.IsFilterOpen = false;
        bar.IsFilterOpen = true;
        Assert.Equal("folder:shared-folder field:shared-field folder:shared-other field:typed words", bar.FormText());
    }

    private static void AddFilters(string path, string name)
    {
        using var vault = ClaimedVault.Open(path, TempVault.Password);
        foreach (var (folder, field) in new[] { ("-folder", "-field"), ("-other", "-other") })
        {
            vault.AddEntry(new VaultEntry { GroupPath = name + folder, Title = "entry", Password = "made-up" });
            Assert.True(vault.SetFields(new EntryName(name + folder, "entry"), [new FieldWrite(name + field, "v", Protect: false)]));
        }

        vault.Save();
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
        Assert.NotNull(bar.FormFolder);
        Assert.NotNull(bar.FormField);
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

    /// <summary>
    /// With the vault in view locked, a search of All vaults lists what its suggestions show, from the open vaults only, whether it ran
    /// before the lock or after, and the person chose All vaults or it stands in for This vault; clearing it brings the unlock form back.
    /// </summary>
    [Theory]
    [InlineData(false, false, false)]
    [InlineData(false, true, true)]
    [InlineData(true, false, true)]
    [InlineData(true, true, false)]
    public async Task A_search_lists_the_open_vaults_while_the_vault_in_view_is_locked(bool standsIn, bool before, bool third)
    {
        using var shell = AcmeInView(standsIn, third);
        var bar = shell.SearchBar;

        if (before)
        {
            bar.Run("example");
            Assert.Contains("example-acme", Found(shell));
        }

        Leave(shell, close: false);

        if (!before)
        {
            Assert.IsType<LockedVaultViewModel>(shell.Content);

            // The form hides the search, which every other screen shows.
            shell.Current = Destinations.Of(DestinationKind.AgentActivity);
            Assert.True(shell.ShowsVaultActions);
            bar.IsFocused = true;
            bar.Text = "example";
            Assert.Contains(bar.Suggestions, row => row.Text == "example-two");
            await bar.ReturnAsync(command: false);
        }

        var personal = Path.GetFileNameWithoutExtension(_fixture.Path_);
        List<(string, string)> open = [("example-two", personal), .. third ? [("example-third", "third")] : Array.Empty<(string, string)>()];
        Assert.Equal(open, Items(shell).Rows.Where(row => row.Title != "example").Select(row => (row.Title, row.VaultName)).OrderByDescending(row => row.Title, StringComparer.Ordinal));
        Assert.All(Items(shell).Rows, row => Assert.NotEmpty(row.VaultName));
        Assert.Equal(("example", true), (bar.Query, shell.ShowsVaultActions));
        Assert.DoesNotContain("acme", Items(shell).Detail?.Title ?? string.Empty, StringComparison.Ordinal);

        bar.Clear();
        Assert.Equal((_acme.Session, false), (Assert.IsType<LockedVaultViewModel>(shell.Content).Vault.Session, bar.IsSearching));

        Unlock(_acme, "acme");
        Tick();
        Assert.Equal(["example-acme"], Found(shell));
    }

    /// <summary>A search left behind for another screen ends as the vault in view locks, so that vault's form shows, there or once Items is opened; what is typed and not yet run stays.</summary>
    [Theory]
    [InlineData(DestinationKind.Trash, false)]
    [InlineData(DestinationKind.EnvSets, false)]
    [InlineData(DestinationKind.AgentActivity, false)]
    [InlineData(DestinationKind.AgentActivity, true)]
    public void A_search_left_behind_ends_as_the_vault_in_view_locks(object screen, bool typing)
    {
        using var shell = AcmeInView(standsIn: false, third: true);
        var bar = shell.SearchBar;
        bar.Run("example");
        shell.Current = Destinations.Of((DestinationKind)screen);
        Assert.True(bar.IsSearching);

        if (typing)
        {
            bar.IsFocused = true;
            bar.Text = "exa";
        }

        Leave(shell, close: false);
        Assert.Equal((false, typing ? "exa" : string.Empty), (bar.IsSearching, bar.Text));
        shell.Current = Destinations.Of(DestinationKind.Entries);
        Assert.Equal(_acme.Session, Assert.IsType<LockedVaultViewModel>(shell.Content).Vault.Session);
    }

    /// <summary>Results that outlasted the lock are still there after a visit to another screen, whatever other vault opens meanwhile.</summary>
    [Fact]
    public void Results_kept_through_the_lock_outlast_a_visit_elsewhere()
    {
        using var shell = AcmeInView(standsIn: false, third: false);
        shell.SearchBar.Run("example");
        Leave(shell, close: false);
        shell.Current = Destinations.Of(DestinationKind.AgentActivity);
        Unlock(_third, "third");
        Tick();
        shell.Current = Destinations.Of(DestinationKind.Entries);
        Assert.Contains("example-third", Found(shell));
    }

    /// <summary>Asking for a locked vault, from the vault menu or for a request that waits on it, shows its form though a search was in force.</summary>
    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void A_locked_vault_asked_for_shows_its_form_over_a_search(bool inView, bool request)
    {
        using var shell = AcmeInView(standsIn: false, third: true);
        var bar = shell.SearchBar;

        if (!inView)
        {
            shell.ShowVaultFromMenuCommand.Execute(shell.VaultMenuRows.Single(row => row.Title == "third"));
            bar.ChooseScopeCommand.Execute(SearchScope.ThisVault);
        }

        bar.Run("example");
        Leave(shell, close: false);
        Assert.IsType<EntriesViewModel>(shell.Content);

        if (request)
        {
            Assert.NotNull(shell.ShowLocked(_acme.Session));
        }
        else
        {
            shell.ShowVaultFromMenuCommand.Execute(shell.VaultMenuRows.Single(row => row.Title == "acme"));
        }

        Assert.Equal(_acme.Session, Assert.IsType<LockedVaultViewModel>(shell.Content).Vault.Session);
        Assert.False(bar.IsSearching);
    }

    /// <summary>With no vault open there is nothing to list, so the form shows whatever the search is, and the results come back with an open vault.</summary>
    [Fact]
    public void The_form_shows_over_a_search_once_no_vault_is_open()
    {
        using var shell = AcmeInView(standsIn: false, third: false);
        shell.SearchBar.Run("example");
        _vaults.LockAlone(_acme);
        Tick();
        Assert.IsType<EntriesViewModel>(shell.Content);
        _vaults.LockAlone(_personal);
        shell.CountWhenAVaultChanged();
        Assert.IsType<LockedVaultViewModel>(shell.Content);

        Unlock(_third, "third");
        shell.CountWhenAVaultChanged();
        Assert.Equal(["example-third"], Found(shell));
    }

    /// <summary>acme in view beside the other open vaults, its search over This vault or All vaults.</summary>
    private ShellViewModel AcmeInView(bool standsIn, bool third)
    {
        var shell = Shell(favorites: false, third, two: true);
        shell.ShowVaultFromMenuCommand.Execute(shell.VaultMenuRows.Single(row => row.Title == "acme"));
        shell.SearchBar.ChooseScopeCommand.Execute(standsIn ? SearchScope.ThisVault : SearchScope.AllVaults);
        return shell;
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

    private ShellViewModel Shell(bool favorites, bool third, IAppClipboard? clipboard = null, bool two = false)
    {
        Unlock(_personal, Path.GetFileNameWithoutExtension(_fixture.Path_));
        Unlock(_acme, "acme");

        if (two)
        {
            Edit(_personal, "example-two");
        }

        if (third)
        {
            Unlock(_third, "third");
        }

        Assert.Equal(WriteOutcome.Saved, _personal.Session.Write(vault => vault.ReadEntries().All(entry => vault.AddTag(EntryName.Of(entry), Favorites.Tag)), added => added).Outcome);
        var shell = new ShellViewModel(_personal.Session, _fixture.Home, authority: null, clipboard: clipboard, clock: _clock) { Vaults = _vaults, Tools = () => new FakeTools(Path.Combine(_fixture.Home, "computer")).Connector() };
        shell.SelectedSidebarRow = shell.Place(favorites ? ItemPlace.Favorites : ItemPlace.All);
        shell.SearchBar.ScopeChoices.Single(choice => choice.Scope == SearchScope.AllVaults).Command.Execute(SearchScope.AllVaults);
        return shell;
    }

    private static IReadOnlyList<string> Found(ShellViewModel shell) => [.. Items(shell).Rows.Select(row => row.Title)];

    private static EntriesViewModel Items(ShellViewModel shell) => Assert.IsType<EntriesViewModel>(shell.Content);
}
