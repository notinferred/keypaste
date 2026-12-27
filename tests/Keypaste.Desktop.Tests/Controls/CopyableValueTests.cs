using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using CommunityToolkit.Mvvm.Input;
using Keypaste.Core;
using Keypaste.Core.Tests;
using Keypaste.Desktop.Clipboard;
using Keypaste.Desktop.Controls;
using Keypaste.Desktop.Navigation;
using Keypaste.Desktop.Presentation;
using Keypaste.Desktop.Tests.Clipboard;
using Keypaste.Desktop.Tests.Rendering;
using Keypaste.Desktop.ViewModels.Items;
using Keypaste.Desktop.ViewModels.Search;
using Xunit;

namespace Keypaste.Desktop.Tests.Controls;

/// <summary>
/// A field's value copies by its copy icon, by Tab and a key as by a pointer, through the existing clipboard path; the icon
/// confirms for about a second, the icons are faint at rest and full on hover and keyboard focus, and nothing they say names the value. A click on
/// the value itself copies nothing: it selects, as in any text view.
/// </summary>
[Trait("Level", "UI")]
public sealed class CopyableValueTests
{
    private static CopyableValue Open(RenderedShell shell, ManualClock clock, string name)
    {
        shell.Window.SetValue(CopyableValue.ClockProperty, clock);
        var entries = shell.Show<EntriesViewModel>(DestinationKind.Entries);
        entries.Selected = entries.Rows.Single(row => row.Title == "github");
        RenderedShell.Drain();
        shell.Frame();
        return shell.Named<CopyableValue>(name);
    }


    private static Control Icons(CopyableValue value) => value.GetVisualDescendants().OfType<Control>().Single(control => control.Name == "Slot");

    private static RenderedShell WithAnotherItem() => new("keypaste-copy-reused-", vault =>
        vault.AddEntry(new VaultEntry { Title = "other", Username = "other", Password = RenderedShell.FieldValue }));

    private static CopyableValue SwitchItem(RenderedShell shell, CopyableValue before)
    {
        var entries = Assert.IsType<EntriesViewModel>(shell.Shell.Content);
        entries.Selected = entries.Rows.Single(row => row.Title == "other");
        shell.Settle();
        var after = shell.Named<CopyableValue>("CopyPasswordValue");
        Assert.Same(before, after);
        Assert.Same(entries.Detail!.CopyPasswordCommand, after.Command);
        return after;
    }

    [Fact]
    public Task Holding_Return_copies_a_password_once_and_the_next_item_needs_its_own_two_presses() => HeadlessSession.On(() =>
    {
        using var shell = WithAnotherItem();
        var before = Open(shell, new ManualClock(), "CopyPasswordValue");
        var entries = Assert.IsType<EntriesViewModel>(shell.Shell.Content);
        var row = before.FindAncestorOfType<FieldRow>()!;
        Assert.True(row.Focus(NavigationMethod.Tab));
        shell.Window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
        RenderedShell.Drain();
        Assert.Equal(1, shell.Clipboard.SetCount);
        Assert.True(shell.Clipboard.Content == RenderedShell.Current);
        WindowInput.Enter(shell.Window);
        Assert.False(entries.Detail!.IsEditing);
        Assert.Equal(1, shell.Clipboard.SetCount);

        SwitchItem(shell, before);
        Assert.True(row.IsFocused);
        WindowInput.Enter(shell.Window);
        Assert.False(entries.Detail!.IsEditing);
        Assert.Equal(2, shell.Clipboard.SetCount);
        Assert.True(shell.Clipboard.Content == RenderedShell.FieldValue);
        Assert.True(shell.Clipboard.ContentWasSetAsASecret);
        WindowInput.Enter(shell.Window);
        Assert.True(entries.Detail.IsEditing);
        Assert.Equal(2, shell.Clipboard.SetCount);
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task Neither_a_queued_nor_a_visible_check_follows_the_password_cell_to_another_item(bool visible) => HeadlessSession.On(() =>
    {
        var clock = new ManualClock();
        using var shell = WithAnotherItem();
        var before = Open(shell, clock, "CopyPasswordValue");
        before.Copy();
        Assert.True(shell.Clipboard.Content == RenderedShell.Current);
        if (visible)
        {
            RenderedShell.Drain();
        }

        Assert.Equal(visible, before.ShowsCheck);
        var after = SwitchItem(shell, before);
        Assert.False(after.ShowsCheck);
        Assert.DoesNotContain(":copied", after.Classes);
        Assert.True(shell.Clipboard.Content == RenderedShell.Current);
        Assert.True(shell.Shell.Clipboard.IsCounting);

        after.Copy();
        RenderedShell.Drain();
        Assert.True(shell.Clipboard.Content == RenderedShell.FieldValue);
        Assert.True(after.ShowsCheck);

        // The previous timer can expire while the next check is waiting for the UI thread.
        after.Copy();
        clock.Advance(CopyableValue.CheckShownFor);
        RenderedShell.Drain();
        Assert.True(after.ShowsCheck);
        clock.Advance(CopyableValue.CheckShownFor);
        RenderedShell.Drain();
        Assert.False(after.ShowsCheck);
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task A_delayed_or_queued_copy_cannot_check_a_new_field_with_the_same_label(bool secret) => HeadlessSession.On(async () =>
    {
        var clock = new ManualClock();
        var held = new HeldClipboard { HoldWrites = true };
        using var clipboard = new ClipboardCountdown(held, clock);
        using var shell = WithAnotherItem();
        var before = Open(shell, clock, "CopyPasswordValue");
        CopyableValue.SetClipboard(before, clipboard);
        var label = before.Subject!;
        var delayed = Copy(before);
        var queued = Copy(before);
        Assert.Equal(1, held.WritesInFlight);

        var after = SwitchItem(shell, before);
        Assert.Equal(label, after.Subject);
        held.HoldWrites = false;
        held.ReleaseWrites();
        await Task.WhenAll(delayed, queued).ConfigureAwait(true);
        RenderedShell.Drain();
        Assert.Equal(2, held.SetCount);
        Assert.False(after.ShowsCheck);

        // A copy outside the control, such as a menu action, still checks the current field.
        await Copy(after).ConfigureAwait(true);
        RenderedShell.Drain();
        Assert.Equal(3, held.SetCount);
        Assert.True(after.ShowsCheck);
        Assert.Equal(secret, clipboard.IsCounting);

        Task Copy(CopyableValue row)
        {
            var source = Assert.IsAssignableFrom<ICountsCopies>(row.DataContext).CopySource;
            Assert.NotNull(source);
            return secret ? clipboard.CopyAsync(RenderedShell.Current, label, source) : clipboard.CopyPlainAsync("typed text", label, source);
        }
    });

    [Fact]
    public Task A_row_without_an_item_marker_still_ignores_copies_queued_before_it_changed() => HeadlessSession.On(async () =>
    {
        var held = new HeldClipboard { HoldWrites = true };
        using var clipboard = new ClipboardCountdown(held, new ManualClock());
        const string label = "Variable";
        var row = new CopyableValue { Subject = label };
        CopyableValue.SetClipboard(row, clipboard);
        var window = new Window { Content = row };
        try
        {
            window.Show();
            var delayed = clipboard.CopyAsync(RenderedShell.Current, label);
            var queued = clipboard.CopyPlainAsync("typed text", label);
            row.DataContext = new object();
            held.HoldWrites = false;
            held.ReleaseWrites();
            await Task.WhenAll(delayed, queued).ConfigureAwait(true);
            RenderedShell.Drain();
            Assert.Equal(2, held.SetCount);
            Assert.False(row.ShowsCheck);

            await clipboard.CopyAsync(RenderedShell.Current, label).ConfigureAwait(true);
            RenderedShell.Drain();
            Assert.True(row.ShowsCheck);
        }
        finally
        {
            window.Close();
        }
    });

    [Fact]
    public Task The_copy_icon_copies_the_secret_through_the_clearing_clipboard_and_turns_to_a_check() => HeadlessSession.On(() =>
    {
        var clock = new ManualClock();
        using var shell = new RenderedShell("keypaste-copy-icon-");
        var value = Open(shell, clock, "CopyPasswordValue");

        Assert.DoesNotContain(":copied", value.Classes);
        shell.Hover(value);
        shell.Tap(value.CopyButton!);
        RenderedShell.Drain();
        shell.Frame();

        Assert.True(shell.Shell.Clipboard.IsCounting, "the copy did not go through the clearing clipboard");
        Assert.Equal(RenderedShell.Current, shell.Clipboard.Content);
        Assert.True(shell.Clipboard.ContentWasSetAsASecret);
        Assert.Contains(":copied", value.Classes);
        Assert.True(shell.Shell.Clipboard.IsVisible, "the clipboard's toast did not show beside the check");
        Assert.Equal(TimeSpan.FromSeconds(1.2), CopyableValue.CheckShownFor);

        clock.Advance(CopyableValue.CheckShownFor);
        RenderedShell.Drain();

        Assert.DoesNotContain(":copied", value.Classes);
    });

    [Fact]
    public Task A_copy_that_does_not_reach_the_clipboard_shows_no_check() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-copy-failed-");
        var value = Open(shell, new ManualClock(), "CopyPasswordValue");
        shell.Clipboard.SetFails = true;

        shell.Hover(value);
        shell.Tap(value.CopyButton!);
        RenderedShell.Drain();

        Assert.NotNull(shell.Shell.Clipboard.Failure);
        Assert.DoesNotContain(":copied", value.Classes);
        Assert.True(shell.Shell.Clipboard.IsVisible, "a failed copy must still say so in the toast");
    });

    [Fact]
    public Task A_click_on_the_masked_value_copies_nothing_and_shows_nothing() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-copy-masked-click-");
        var value = Open(shell, new ManualClock(), "CopyPasswordValue");
        var cell = shell.Named<RevealedValue>("CurrentPassword");
        shell.Window.Activate();

        shell.Tap(cell);
        RenderedShell.Drain();

        Assert.Null(shell.Clipboard.Content);
        Assert.False(cell.IsRevealed, "a click on the dots showed the password");
        Assert.Empty(value.GetVisualDescendants().OfType<SelectableTextBlock>());
    });

    [Theory]
    [InlineData(PhysicalKey.Enter)]
    [InlineData(PhysicalKey.Space)]
    public Task Tab_reaches_the_copy_icon_and_a_key_presses_it(PhysicalKey key) => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-copy-key-");
        var value = Open(shell, new ManualClock(), "CopyUsername");
        var copy = value.CopyButton!;

        Assert.True(copy.Focusable && copy.IsTabStop, "the copy icon takes no Tab");
        copy.Focus(NavigationMethod.Tab);
        RenderedShell.Drain();
        Assert.Equal(1, Icons(value).Opacity);
        shell.Window.KeyPressQwerty(key, RawInputModifiers.None);
        shell.Window.KeyReleaseQwerty(key, RawInputModifiers.None);
        RenderedShell.Drain();

        Assert.Equal("me", shell.Clipboard.Content);
    });

    [Fact]
    public Task An_item_rows_hover_buttons_show_only_while_the_row_is_pointed_at() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-copy-hover-");
        var value = Open(shell, new ManualClock(), "CopyPasswordValue");

        // DESIGN, Hover buttons: Reveal and Copy, each with its word, on hover or keyboard focus only; still in place to press.
        Assert.Equal(0, Icons(value).Opacity, 2);
        Assert.True(Icons(value).IsEffectivelyVisible && value.CopyButton.IsHitTestVisible, "the buttons at rest are not there to press");
        Assert.Contains(value.CopyButton.GetVisualDescendants().OfType<TextBlock>(), word => word.Text == Resources.Strings.Copy);
        shell.Hover(value.FindAncestorOfType<FieldRow>()!);
        Assert.Equal(1, Icons(value).Opacity);

        WindowInput.Leave(shell.Window);
        Assert.Equal(0, Icons(value).Opacity, 2);
    });

    [Fact]
    public Task The_icons_are_named_by_their_action_and_the_fields_label_never_the_value() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-copy-name-");
        var password = Open(shell, new ManualClock(), "CopyPasswordValue");
        var field = shell.Window.GetVisualDescendants().OfType<CopyableValue>().Single(value => value.DataContext is EntryFieldRow { Name: "API_TOKEN" });

        Assert.Equal("Copy Password", AutomationProperties.GetName(password.CopyButton!));
        Assert.Equal("Reveal Password", AutomationProperties.GetName(password.RevealToggle!));
        Assert.Equal("Copy API_TOKEN", AutomationProperties.GetName(field.CopyButton!));
        Assert.Equal("Reveal API_TOKEN", AutomationProperties.GetName(field.RevealToggle!));

        shell.Hover(password);
        shell.Tap(password.RevealToggle!);
        Assert.Equal("Hide Password", AutomationProperties.GetName(password.RevealToggle!));
        Assert.All(RenderedShell.Secrets, secret => AutomationSurface.AssertNothingExposes(shell.Window, secret));
    });

    /// <summary>One value shows at a time: a field's eye hides the password its own eye showed.</summary>
    [Fact]
    public Task One_value_shows_at_a_time_across_the_password_and_a_field() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-copy-one-");
        var password = Open(shell, new ManualClock(), "CopyPasswordValue");
        var field = shell.Window.GetVisualDescendants().OfType<CopyableValue>().Single(value => value.DataContext is EntryFieldRow { Name: "API_TOKEN" });
        var passwordCell = shell.Named<RevealedValue>("CurrentPassword");
        var fieldCell = field.GetVisualDescendants().OfType<RevealedValue>().Single();
        shell.Window.Activate();

        shell.Hover(password);
        shell.Tap(password.RevealToggle!);
        Assert.True(passwordCell.IsRevealed);

        shell.Hover(field);
        shell.Tap(field.RevealToggle!);
        Assert.True(fieldCell.IsRevealed, "the field's eye did not show it");
        Assert.False(passwordCell.IsRevealed, "the password stayed shown beside the field");
        Assert.Same(fieldCell, RevealedValue.Shown);
        Assert.Equal("Reveal Password", AutomationProperties.GetName(password.RevealToggle!));
        AutomationSurface.AssertNothingExposes(shell.Window, RenderedShell.Current);
        AutomationSurface.AssertNothingExposes(shell.Window, RenderedShell.FieldValue);
    });

    [Fact]
    public Task A_plain_value_has_no_eye_and_a_masked_one_has_one() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-copy-eye-");
        var username = Open(shell, new ManualClock(), "CopyUsername");
        var password = shell.Named<CopyableValue>("CopyPasswordValue");

        Assert.False(username.RevealToggle!.IsVisible, "a plain value offers to reveal");
        Assert.True(password.RevealToggle!.IsVisible, "a masked value offers no reveal");
    });

    /// <summary>A row's buttons stand 4 apart, words or icons alone, and the room for the value's first line ends before the first of them however many there are.</summary>
    [Theory]
    [InlineData(1280, 800)]
    [InlineData(720, 520)]
    public Task A_rows_buttons_stand_4_apart_and_a_shown_value_ends_before_them(double width, double height) => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-copy-gap-");
        var value = Open(shell, new ManualClock(), "CopyPasswordValue");
        (shell.Window.Width, shell.Window.Height) = (width, height);
        shell.Settle();
        double Left(Control control) => control.TranslatePoint(default, shell.Window)!.Value.X;
        double Right(Control control) => control.TranslatePoint(new Point(control.Bounds.Width, 0), shell.Window)!.Value.X;
        var end = Right(value);

        foreach (var opens in new[] { false, true })
        {
            value.CommandClick = opens ? new RelayCommand(() => { }) : null;
            foreach (var shown in new[] { true, false })
            {
                value.RevealToggle.Toggle();
                shell.Hover(value);
                shell.Frame();
                Button[] buttons = opens ? [value.RevealToggle, value.OpenButton, value.CopyButton, (Button)value.More!] : [value.RevealToggle, value.CopyButton, (Button)value.More!];
                Assert.All(buttons.Zip(buttons.Skip(1)), pair => Assert.Equal(4, Left(pair.Second) - Right(pair.First), 0.5));
                Assert.Equal(end, Right(buttons[^1]), 0.5);

                // With its word gone, a button holds its icon in the middle.
                Assert.All(buttons.Where(button => !button.GetVisualDescendants().OfType<TextBlock>().Any(word => word.IsEffectivelyVisible)), button =>
                {
                    var icon = button.GetVisualDescendants().OfType<KpIcon>().Single(part => part.IsEffectivelyVisible);
                    Assert.Equal(Left(icon) - Left(button), Right(button) - Right(icon), 0.5);
                });
                Assert.True(width > 1000 || buttons.All(button => button.Bounds.Width == 26), "the words fit in the smallest window, so no icon stood alone");
                var secret = shell.Named<RevealedValue>("CurrentPassword");
                var first = Right(secret) - FieldCell.GetBesideFirstLine(secret);
                Assert.True(first <= Left(buttons[0]), $"{(shown ? "shown" : "masked")}, the first line ends at {first}, over the buttons at {Left(buttons[0])}");
            }
        }
    });

    [Fact]
    public Task Every_value_starts_at_one_place_at_rest_and_the_icons_shift_nothing() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-copy-edges-");
        Open(shell, new ManualClock(), "CopyPasswordValue");
        double Left(Control control) => control.TranslatePoint(default, shell.Window)!.Value.X;
        var values = new Dictionary<string, Control>
        {
            ["plain with icons"] = shell.Named<Control>("UsernameText"),
            ["masked with icons"] = shell.Named<Control>("CurrentPassword"),
            ["website with icons"] = shell.Named<Control>("UrlText"),
        };

        // Every value starts 220 after its row's name, where the name column ends and a value's cell sets its words in.
        var atRest = values.ToDictionary(pair => pair.Key, pair => Left(pair.Value));
        var row = shell.Named<FieldRow>("UsernameRow");
        var edge = row.TranslatePoint(default, shell.Window)!.Value.X + 220;
        Assert.All(atRest, pair => Assert.True(Math.Abs(pair.Value - edge) <= 0.5, $"{pair.Key} starts at {pair.Value}, not where every value starts, {edge}"));

        var password = shell.Named<CopyableValue>("CopyPasswordValue");
        shell.Hover(password);
        shell.Frame();
        Assert.Equal(1, Icons(password).Opacity);
        Assert.All(values, pair => Assert.True(Math.Abs(Left(pair.Value) - atRest[pair.Key]) <= 0.5, $"{pair.Key} moved when the icons appeared"));
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task A_search_suggestions_copy_checks_the_password_only_if_that_item_is_shown(bool sameItem) => HeadlessSession.On(() =>
    {
        using var shell = WithAnotherItem();
        var shown = Open(shell, new ManualClock(), "CopyPasswordValue");
        var command = OperatingSystem.IsMacOS() ? RawInputModifiers.Meta : RawInputModifiers.Control;
        shell.Window.KeyPressQwerty(PhysicalKey.F, command);
        shell.Window.KeyReleaseQwerty(PhysicalKey.F, command);
        WindowInput.Type(shell.Window, sameItem ? "github" : "other");
        shell.Settle();
        var search = shell.Shell.SearchBar;

        for (var tries = 0; tries < search.Suggestions.Count && search.Suggestions.SingleOrDefault(row => row.IsActive)?.Item is null; tries++)
        {
            shell.Window.KeyPressQwerty(PhysicalKey.ArrowDown, RawInputModifiers.None);
            shell.Window.KeyReleaseQwerty(PhysicalKey.ArrowDown, RawInputModifiers.None);
        }

        shell.Window.KeyPressQwerty(PhysicalKey.Enter, command);
        shell.Window.KeyReleaseQwerty(PhysicalKey.Enter, command);
        shell.Settle();

        Assert.True(shell.Clipboard.Content == (sameItem ? RenderedShell.Current : RenderedShell.FieldValue));
        Assert.True(shell.Clipboard.ContentWasSetAsASecret);
        Assert.Equal("github", Assert.IsType<EntriesViewModel>(shell.Shell.Content).Selected!.Title);
        Assert.True(shown.IsEffectivelyVisible);
        Assert.Equal(sameItem, shown.ShowsCheck);
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task Equal_item_names_never_share_search_copy_feedback(bool twoVaults) => HeadlessSession.On(async () =>
    {
        using var shell = new RenderedShell("keypaste-copy-names-", vault =>
        {
            vault.AddEntry(new VaultEntry { Title = "example", Username = "shown", Password = RenderedShell.Current });
            if (!twoVaults)
            {
                vault.AddEntry(new VaultEntry { Title = "example", Username = "ops", Password = RenderedShell.FieldValue });
            }
        }, secondVault: twoVaults ? "work" : null);
        var entries = shell.Show<EntriesViewModel>(DestinationKind.Entries);
        entries.Selected = entries.Rows.Single(row => row.Username == "shown");
        shell.Settle();
        var shown = shell.Named<CopyableValue>("CopyPasswordValue");
        var search = (ISearchBarHost)shell.Shell;
        var results = search.Find("example", twoVaults ? SearchScope.AllVaults : SearchScope.ThisVault);
        var target = results.Single(row => row.Username == "ops");
        var current = results.Single(row => row.Username == "shown");
        Assert.Equal(current.Name, target.Name);
        Assert.Equal(twoVaults, !ReferenceEquals(current.Vault, target.Vault));

        Assert.True(await search.CopyAsync(target, SearchCopy.Password).ConfigureAwait(true));
        shell.Settle();
        Assert.True(shell.Clipboard.ContentWasSetAsASecret);
        Assert.True(shell.Clipboard.Content is { Length: > 0 } && shell.Clipboard.Content != RenderedShell.Current);
        Assert.False(shown.ShowsCheck);

        Assert.True(await search.CopyAsync(current, SearchCopy.Password).ConfigureAwait(true));
        shell.Settle();
        Assert.True(shell.Clipboard.Content == RenderedShell.Current);
        Assert.True(shown.ShowsCheck);

        Assert.True(await search.CopyAsync(target, SearchCopy.Password).ConfigureAwait(true));
        shell.Settle();
        Assert.False(shown.ShowsCheck);

        var username = shell.Named<CopyableValue>("CopyUsername");
        Assert.True(await search.CopyAsync(target, SearchCopy.Username).ConfigureAwait(true));
        shell.Settle();
        Assert.True(shell.Clipboard.Content == target.Username);
        Assert.False(shell.Clipboard.ContentWasSetAsASecret);
        Assert.False(username.ShowsCheck);

        Assert.True(await search.CopyAsync(current, SearchCopy.Username).ConfigureAwait(true));
        shell.Settle();
        Assert.True(shell.Clipboard.Content == current.Username);
        Assert.True(username.ShowsCheck);
    });

    [Fact]
    public Task Selecting_part_of_a_value_still_checks_its_own_field() => HeadlessSession.On(() =>
    {
        using var shell = WithAnotherItem();
        var shown = Open(shell, new ManualClock(), "CopyUsername");
        var username = shell.Named<SelectableTextBlock>("UsernameText");
        username.SelectionStart = 0;
        username.SelectionEnd = 1;
        username.Copy();
        RenderedShell.Drain();

        Assert.True(shell.Clipboard.Content == "m");
        Assert.True(shell.Clipboard.ContentWasSetAsASecret);
        Assert.True(shown.ShowsCheck);
        Assert.False(shell.Named<CopyableValue>("CopyPasswordValue").ShowsCheck);
    });
}
