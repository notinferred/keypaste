using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using Keypaste.Core;
using Keypaste.Core.Tests;
using Keypaste.Desktop.Controls;
using Keypaste.Desktop.Navigation;
using Keypaste.Desktop.Tests.Rendering;
using Keypaste.Desktop.ViewModels.Items;
using Keypaste.Desktop.ViewModels.Search;
using Xunit;

namespace Keypaste.Desktop.Tests.Views.Items;

/// <summary>Copying the chosen item's password, username and one-time code from the keyboard, from the search, the list or the pane, through the clipboard that clears itself.</summary>
[Trait("Level", "UI")]
public sealed class CopyByKeyTests
{
    private const string _password = "SENTINEL-KEYBOARD-COPY-PASSWORD-2c7f";

    private static readonly RawInputModifiers _command =
        OperatingSystem.IsMacOS() ? RawInputModifiers.Meta : RawInputModifiers.Control;

    private static void Seed(Vault vault)
    {
        vault.AddEntry(new VaultEntry { Title = "box", Username = "ops", Password = _password });
        Assert.True(vault.SetTotp(new EntryName(string.Empty, "box"), "GEZDGNBVGY3TQOJQGEZDGNBVGY3TQOJQ"));
        vault.AddEntry(new VaultEntry { Title = "bare", Password = "SENTINEL-BARE-PASSWORD-81d3" });
    }

    private static void Chord(RenderedShell shell, PhysicalKey key, RawInputModifiers modifiers)
    {
        shell.Window.KeyPressQwerty(key, modifiers);
        shell.Window.KeyReleaseQwerty(key, modifiers);
        RenderedShell.Drain();
    }

    private static void SearchAndChoose(RenderedShell shell, string query)
    {
        Chord(shell, PhysicalKey.F, _command);
        WindowInput.Type(shell.Window, query);
        RenderedShell.Drain();
        Chord(shell, PhysicalKey.Enter, RawInputModifiers.None);
    }

    private static void Copied(RenderedShell shell, int before, string message) =>
        Eventually.Holds(() => { RenderedShell.Drain(); return shell.Clipboard.SetCount > before; }, TimeSpan.FromSeconds(10), message);

    [Fact]
    public Task Copy_in_the_search_copies_the_chosen_items_password_unless_the_searchs_text_is_selected() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-copy-search-", Seed);
        var entries = shell.Show<EntriesViewModel>(DestinationKind.Entries);
        var search = shell.Named<TextBox>("TitleSearch");

        SearchAndChoose(shell, "box");
        Assert.Equal("box", entries.Selected?.Title);
        Assert.True(search.IsFocused);

        Chord(shell, PhysicalKey.C, _command);
        Copied(shell, 0, "Copy in the search copied nothing");
        Assert.Equal(_password, shell.Clipboard.Content);
        Assert.True(shell.Clipboard.ContentWasSetAsASecret);
        Assert.True(shell.Shell.Clipboard.IsCounting, "the copied password is not counting down");

        // With its own text selected, Copy is the field's.
        search.SelectAll();
        var sets = shell.Clipboard.SetCount;
        Assert.Null(shell.Commands.ForChord(Key.C, OperatingSystem.IsMacOS() ? KeyModifiers.Meta : KeyModifiers.Control));
        Chord(shell, PhysicalKey.C, _command);
        Assert.Equal(sets, shell.Clipboard.SetCount);
    });

    /// <summary>
    /// With the search's suggestions open, each copy key and its menu item copies from the item highlighted there, never from the one open in the
    /// pane; with a tag highlighted, or nothing, they copy nothing. Text selected in the search is still the field's to copy.
    /// </summary>
    [Theory]
    [InlineData(PhysicalKey.C, RawInputModifiers.None, "Copy", "^SENTINEL-OTHER-PASSWORD-5e0a$")]
    [InlineData(PhysicalKey.C, RawInputModifiers.Shift, "Copy username", "^other-user$")]
    [InlineData(PhysicalKey.T, RawInputModifiers.None, "Copy the one-time code", "^[0-9]{8}$")]
    [InlineData(null, RawInputModifiers.None, "Copy password", "^SENTINEL-OTHER-PASSWORD-5e0a$")]
    public Task Over_open_suggestions_copy_takes_the_item_highlighted_there(PhysicalKey? key, RawInputModifiers modifiers, string menu, string copied) => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-copy-suggested-", vault =>
        {
            Seed(vault);
            var other = new EntryName(string.Empty, "other");
            vault.AddEntry(new VaultEntry { Title = "other", Username = "other-user", Password = "SENTINEL-OTHER-PASSWORD-5e0a" });
            // Eight digits, where the other item's code has six.
            Assert.True(vault.SetTotp(other, "otpauth://totp/other?secret=JBSWY3DPEHPK3PXPJBSWY3DPEHPK3PXP&digits=8"));
            Assert.True(vault.AddTag(other, "othertag"));
        });
        var entries = shell.Show<EntriesViewModel>(DestinationKind.Entries);
        entries.Selected = entries.Rows.OfType<EntryRow>().Single(row => row.Title == "box");
        shell.Settle();
        Chord(shell, PhysicalKey.F, _command);
        WindowInput.Type(shell.Window, "other");
        RenderedShell.Drain();
        var bar = shell.Shell.SearchBar;
        var command = shell.Commands.Menus.SelectMany(group => group.Entries).OfType<AppCommand>().Single(each => each.Header == menu);

        // Nothing highlighted, then the tag: the item open in the pane is not copied for want of one.
        Assert.True(bar.IsDropdownOpen);
        CopiesNothing();
        Highlight(SuggestionKind.Tag);
        CopiesNothing();

        Highlight(SuggestionKind.Item);
        Assert.Equal("box", entries.Detail?.Title);
        Assert.True(command.CanRun(), menu + " is off over a highlighted item");

        foreach (var press in key is null ? new Action[] { command.Run } : [Press, command.Run])
        {
            shell.Clipboard.Plant("someone else's");
            var before = shell.Clipboard.SetCount;
            press();
            Copied(shell, before, menu + " copied nothing");
            Assert.Matches(copied, shell.Clipboard.Content);
        }

        if (menu == "Copy")
        {
            shell.Named<TextBox>("TitleSearch").SelectAll();
            Assert.True(bar.IsDropdownOpen);
            var sets = shell.Clipboard.SetCount;
            Assert.Null(shell.Commands.ForChord(Key.C, OperatingSystem.IsMacOS() ? KeyModifiers.Meta : KeyModifiers.Control));
            Press();
            Assert.Equal(sets, shell.Clipboard.SetCount);
        }

        void Highlight(SuggestionKind kind)
        {
            for (var tries = 0; tries < 12 && bar.Suggestions.FirstOrDefault(row => row.IsActive)?.Kind != kind; tries++)
            {
                Chord(shell, PhysicalKey.ArrowDown, RawInputModifiers.None);
            }

            Assert.Equal(kind, bar.Suggestions.Single(row => row.IsActive).Kind);
        }

        void Press() => Chord(shell, key!.Value, _command | modifiers);

        void CopiesNothing()
        {
            Assert.False(command.CanRun(), menu + " is on with no item highlighted");

            if (key is not null)
            {
                Press();
            }

            command.Run();
            RenderedShell.Drain();
            Assert.Equal(0, shell.Clipboard.SetCount);
        }
    });

    /// <summary>Return on the chosen row copies its password once however long it is held, and says so on the row only while the row has the keyboard.</summary>
    [Fact]
    public Task Return_on_the_chosen_row_copies_its_password_once() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-copy-row-", Seed);
        var entries = shell.Show<EntriesViewModel>(DestinationKind.Entries);
        var list = shell.Named<ListBox>("Rows");
        entries.Selected = entries.Rows.OfType<EntryRow>().Single(row => row.Title == "box");
        shell.Settle();
        Assert.False(Hinted(), "a row without the keyboard says Return copies");

        list.ContainerFromItem(entries.Selected!)!.Focus(NavigationMethod.Directional);
        shell.Settle();
        Assert.True(Hinted(), "the row with the keyboard does not say Return copies");

        shell.Window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
        Copied(shell, 0, "Return on the row copied nothing");
        shell.Window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
        RenderedShell.Drain();
        Assert.Equal(1, shell.Clipboard.SetCount);
        shell.Window.KeyReleaseQwerty(PhysicalKey.Enter, RawInputModifiers.None);
        Assert.Equal(_password, shell.Clipboard.Content);
        Assert.True(shell.Clipboard.ContentWasSetAsASecret);
        Assert.True(shell.Shell.Clipboard.IsCounting, "the copied password is not counting down");

        bool Hinted() => shell.Window.GetVisualDescendants().OfType<StackPanel>().Any(hint => hint.Name == "ReturnCopies" && hint.IsEffectivelyVisible);
    });

    /// <summary>Return still held when a row gets the keyboard, by an arrow from the row it copied or from the search, copies nothing until it is pressed again.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public Task Return_held_since_before_the_row_had_the_keyboard_copies_nothing(bool fromAnotherRow) => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-copy-row-held-", Seed);
        var entries = shell.Show<EntriesViewModel>(DestinationKind.Entries);
        var list = shell.Named<ListBox>("Rows");
        entries.Selected = entries.Rows.OfType<EntryRow>().Single(row => row.Title == "box");
        shell.Settle();

        if (fromAnotherRow)
        {
            list.ContainerFromItem(entries.Selected!)!.Focus(NavigationMethod.Directional);
            shell.Window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
            Copied(shell, 0, "Return on the row copied nothing");
            Chord(shell, PhysicalKey.ArrowUp, RawInputModifiers.None);
            Assert.Equal("bare", entries.Selected?.Title);
        }
        else
        {
            shell.Named<TextBox>("TitleSearch").Focus();
            shell.Window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
            RenderedShell.Drain();
            list.ContainerFromItem(entries.Selected!)!.Focus(NavigationMethod.Tab);
        }

        shell.Settle();
        var sets = shell.Clipboard.SetCount;
        shell.Window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
        shell.Settle();
        Assert.Equal(sets, shell.Clipboard.SetCount);

        shell.Window.KeyReleaseQwerty(PhysicalKey.Enter, RawInputModifiers.None);
        Chord(shell, PhysicalKey.Enter, RawInputModifiers.None);
        Copied(shell, sets, "Return pressed anew copied nothing");
    });

    /// <summary>Return held with several items chosen, which leaves only its own row chosen, copies nothing until it is pressed again.</summary>
    [Fact]
    public Task Return_held_with_several_items_chosen_copies_nothing() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-copy-row-several-", Seed);
        var entries = shell.Show<EntriesViewModel>(DestinationKind.Entries);
        var list = shell.Named<ListBox>("Rows");
        WindowInput.Tap(shell.Window, Row("box"));
        shell.Settle();
        var bare = Row("bare");
        var at = new Rect(bare.Bounds.Size).TransformToAABB(bare.TransformToVisual(shell.Window)!.Value).Center;
        shell.Window.MouseDown(at, MouseButton.Left, RawInputModifiers.Shift);
        shell.Window.MouseUp(at, MouseButton.Left, RawInputModifiers.Shift);
        shell.Settle();
        Assert.Equal(2, entries.Chosen.Count);

        for (var press = 0; press < 3; press++)
        {
            shell.Window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
            shell.Settle();
        }

        Assert.Equal(0, shell.Clipboard.SetCount);

        Control Row(string title) => list.ContainerFromItem(entries.Rows.OfType<EntryRow>().Single(row => row.Title == title))!;
    });

    /// <summary>With the search typed as fast as the keys come, letters added and taken back, Copy in the search and Return on the row it chose copy the password of the item the pane shows, never another's.</summary>
    [Fact]
    public Task Fast_typing_never_copies_another_items_password() => HeadlessSession.On(() =>
    {
        string[] titles = ["alpha", "alphabet", "alpine", "alto", "beta", "betamax", "alp backup", "malpractice"];
        using var shell = new RenderedShell("keypaste-copy-fast-", vault =>
        {
            foreach (var title in titles)
            {
                vault.AddEntry(new VaultEntry { Title = title, Username = "alp user", Password = Password(title) });
            }
        });
        var entries = shell.Show<EntriesViewModel>(DestinationKind.Entries);
        var search = shell.Named<TextBox>("TitleSearch");
        var list = shell.Named<ListBox>("Rows");
        entries.Selected = entries.Rows.Single(row => row.Title == "beta");
        Chord(shell, PhysicalKey.F, _command);

        foreach (var (typed, found) in new[] { ("alphab", "alphabet"), ("alpi", "alpine"), ("beta", "beta"), ("betam", "betamax"), ("malp", "malpractice"), ("alto", "alto"), ("alp b", "alp backup") })
        {
            search.SelectAll();

            // Sent as the system sends them; the test window's own key methods run all its waiting work around each key, so nothing would be left to catch up.
            foreach (var letter in typed)
            {
                Type(letter.ToString());
            }

            Press(Key.Back, PhysicalKey.Backspace);
            Type(typed[^1].ToString());
            Press(Key.Enter, PhysicalKey.Enter);
            var before = shell.Clipboard.SetCount;
            Press(Key.C, PhysicalKey.C, _command);
            Copied(shell, before, $"Copy after typing {typed} copied nothing");
            Assert.Equal((found, found, Password(found)), (entries.Selected?.Title, entries.Detail?.Title, shell.Clipboard.Content));

            // The row drawn as chosen is that item's, and Return on it copies the same one.
            shell.Settle();
            var row = Assert.IsType<ListBoxItem>(list.ContainerFromItem(entries.Selected!));
            Assert.Equal((true, found), (row.IsSelected, row.GetVisualDescendants().OfType<MatchText>().First().Whole));
            row.Focus(NavigationMethod.Directional);
            before = shell.Clipboard.SetCount;
            Chord(shell, PhysicalKey.Enter, RawInputModifiers.None);
            Copied(shell, before, $"Return after typing {typed} copied nothing");
            Assert.Equal(Password(found), shell.Clipboard.Content);
            search.Focus();
        }

        void Type(string text) => Send("TextInput", text);

        void Press(Key key, PhysicalKey physical, RawInputModifiers modifiers = RawInputModifiers.None)
        {
            Send("KeyPress", key, modifiers, physical, null);
            Send("KeyRelease", key, modifiers, physical, null);
        }

        void Send(string method, params object?[] arguments)
        {
            var window = typeof(TopLevel).GetProperty("PlatformImpl")!.GetValue(shell.Window)!;
            window.GetType().GetInterface("IHeadlessWindow")!.GetMethod(method)!.Invoke(window, arguments);
        }

        static string Password(string title) => "SENTINEL-FAST-" + title;
    });

    /// <summary>Return copies nothing from a row while Edit is open, with a modifier, or for an item with no password.</summary>
    [Fact]
    public Task Return_on_a_row_copies_nothing_it_should_not() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-copy-row-none-", vault =>
        {
            Seed(vault);
            vault.AddEntry(new VaultEntry { Title = "empty", Username = "ops" });
        });
        var entries = shell.Show<EntriesViewModel>(DestinationKind.Entries);

        Choose("empty");
        Chord(shell, PhysicalKey.Enter, RawInputModifiers.None);
        Assert.False(entries.OffersRowCopy);
        Assert.DoesNotContain(shell.Named<ListBox>("Rows").GetVisualDescendants().OfType<Control>(), part => part.Name == "ReturnCopies");

        Choose("box");
        Assert.True(shell.Named<Control>("ReturnCopies").IsEffectivelyVisible);
        Chord(shell, PhysicalKey.Enter, RawInputModifiers.Shift);

        entries.Detail!.EditCommand.Press();
        shell.Settle();
        Assert.False(entries.OffersRowCopy);
        shell.Named<ListBox>("Rows").ContainerFromItem(entries.Selected!)!.Focus(NavigationMethod.Directional);
        Chord(shell, PhysicalKey.Enter, RawInputModifiers.None);

        Assert.Equal(0, shell.Clipboard.SetCount);

        void Choose(string title)
        {
            entries.Selected = entries.Rows.OfType<EntryRow>().Single(row => row.Title == title);
            shell.Settle();
            shell.Named<ListBox>("Rows").ContainerFromItem(entries.Selected!)!.Focus(NavigationMethod.Directional);
            shell.Settle();
        }
    });

    [Fact]
    public Task Shift_Copy_copies_the_username_and_T_the_one_time_code_from_the_search_the_list_and_the_pane() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-copy-chords-", Seed);
        var entries = shell.Show<EntriesViewModel>(DestinationKind.Entries);

        SearchAndChoose(shell, "box");

        Chord(shell, PhysicalKey.C, _command | RawInputModifiers.Shift);
        Copied(shell, 0, "Shift Copy in the search copied nothing");
        Assert.Equal("ops", shell.Clipboard.Content);

        var list = shell.Named<ListBox>("Rows");
        list.ContainerFromItem(entries.Selected!)!.Focus(NavigationMethod.Directional);
        Chord(shell, PhysicalKey.T, _command);
        Copied(shell, 1, "the one-time code's chord from the list copied nothing");
        Assert.Matches("^[0-9]{6}$", shell.Clipboard.Content);
        Assert.True(shell.Clipboard.ContentWasSetAsASecret);
        Assert.True(shell.Shell.Clipboard.IsCounting, "the copied code is not counting down");

        shell.Named<Keypaste.Desktop.Controls.CopyableValue>("CopyPasswordValue").CopyButton!.Focus();
        Chord(shell, PhysicalKey.C, _command | RawInputModifiers.Shift);
        Copied(shell, 2, "Shift Copy from the pane copied nothing");
        Assert.Equal("ops", shell.Clipboard.Content);
    });

    [Fact]
    public Task Copy_username_and_the_one_time_code_are_off_for_an_item_without_them() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-copy-empty-", Seed);
        var entries = shell.Show<EntriesViewModel>(DestinationKind.Entries);

        SearchAndChoose(shell, "bare");
        Assert.Equal("bare", entries.Selected?.Title);

        var item = shell.Commands.Menus.Single(menu => menu.Header == "Item").Entries.OfType<AppCommand>().ToList();
        Assert.False(item.Single(command => command.Header == "Copy username").CanRun());
        Assert.False(item.Single(command => command.Header == "Copy the one-time code").CanRun());

        Chord(shell, PhysicalKey.C, _command | RawInputModifiers.Shift);
        Chord(shell, PhysicalKey.T, _command);
        Assert.Equal(0, shell.Clipboard.SetCount);
    });
}
