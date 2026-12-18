using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using Keypaste.Core.Tests;
using Keypaste.Desktop.Controls;
using Keypaste.Desktop.Navigation;
using Keypaste.Desktop.Tests.Rendering;
using Keypaste.Desktop.ViewModels;
using Keypaste.Desktop.ViewModels.Items;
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
}
