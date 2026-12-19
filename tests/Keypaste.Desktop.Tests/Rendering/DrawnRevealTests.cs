using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using Keypaste.Core.Tests;
using Keypaste.Desktop.Controls;
using Keypaste.Desktop.Navigation;
using Keypaste.Desktop.Tests.Controls;
using Keypaste.Desktop.ViewModels.Items;
using Keypaste.Desktop.ViewModels.Projects;
using Keypaste.Desktop.ViewModels.Settings;
using Xunit;

namespace Keypaste.Desktop.Tests.Rendering;

/// <summary>
/// Each surface that reveals a secret, read from the frames Skia drew for it.
/// </summary>
/// <remarks>
/// <para>
/// The reveal is a mouse click on the window that the platform hit-tests to the drawn cell, and every
/// claim that a value is or is not on screen is read from a captured frame by
/// <see cref="DrawnFrame"/>, never from <see cref="RevealedValue.Rendered"/>. A negative is always
/// made in a frame beside the positive it would have had to miss.
/// </para>
/// <para>
/// The automation half is the window differential, made for every surface: outside the toggle, whose name says
/// Hide once the value shows, the window's surface while a value is drawn equals the surface at rest, and neither
/// carries it.
/// </para>
/// </remarks>
[Trait("Level", "UI")]
public sealed class DrawnRevealTests
{
    // Beside the rail, the sidebar and the list, the detail at 1100 wide leaves too little for a 32-character value beside its label and Reveal.
    private const double _roomForValues = 1200;

    public static TheoryData<string> Surfaces => ["current", "revision", "env", "field", "plain-field"];

    [Theory]
    [MemberData(nameof(Surfaces))]
    public Task A_click_on_Reveal_draws_the_value_and_a_second_takes_it_off_the_frame(string surface) => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell();
        shell.Window.Width = _roomForValues;
        var (cell, value) = shell.Open(surface);
        var style = TextStyle.Of(cell);
        var dots = new string('•', RevealedValue.MaskDots);
        var toggle = shell.ToggleOf(cell);

        // The env cell sits in a panel with a tooltip, whose 400 ms show timer starts at the hover on the
        // wall clock: where frames drew slowly it opened before the press, the press closed it, and
        // Avalonia's popup layer, which it never removes, was in the revealed surface alone. The
        // cell shows no tooltip here, so the surfaces differ only by what the reveal does.
        ToolTip.SetServiceEnabled(cell, false);
        ToolTip.SetServiceEnabled(toggle, false);

        // At rest, with neither the pointer nor the keyboard in the row, the icons are hidden and the dots drawn whole to the row's end.
        Calm(shell);
        var calm = shell.Frame();
        Assert.True(calm.Shows(dots, style, calm.Of(cell, shell.Window)), "the cell's dots are not drawn at rest");

        // Then with focus on the eye and the pointer already over it, so the only difference the click
        // can make is the click: both change IsPointerOver or focus on every ancestor.
        toggle.Focus();
        shell.Hover(toggle);

        var atRest = shell.Frame();
        var surfaceAtRest = AutomationSurface.OutsideTheToggles(shell.Window);
        AssertNoSecretIn(atRest, style);

        shell.Toggle(toggle);
        var shown = shell.Frame();
        var surfaceWhileShown = AutomationSurface.OutsideTheToggles(shell.Window);
        Assert.True(shown.Shows(value, style, shown.Of(cell, shell.Window)), "the revealed value is not drawn in its cell");
        Assert.False(shown.Shows(dots, style, shown.Of(cell, shell.Window)), "the dots are still drawn while the value shows");
        foreach (var other in RenderedShell.Secrets.Where(secret => secret != value))
        {
            Assert.False(shown.Shows(other, style, shown.Everywhere), "a secret nobody revealed is drawn");
        }

        Assert.NotEmpty(surfaceWhileShown);
        Assert.Equal(surfaceAtRest, surfaceWhileShown);
        AssertNoSecretExposed(shell);

        shell.Toggle(toggle);
        AssertNoSecretIn(shell.Frame(), style);
        Calm(shell);
        var hidden = shell.Frame();
        Assert.True(hidden.Shows(dots, style, hidden.Of(cell, shell.Window)), "the dots are not drawn after the second click");
        AssertNoSecretIn(hidden, style);
        AssertNoSecretExposed(shell);
    });

    /// <summary>Takes the pointer off the window and the keyboard off every control, so no row shows its icons.</summary>
    private static void Calm(RenderedShell shell)
    {
        WindowInput.Leave(shell.Window);
        shell.Window.GetVisualDescendants().OfType<Button>()
            .First(button => button.IsEffectivelyVisible && button.IsEffectivelyEnabled && button.FindAncestorOfType<CopyableValue>() is null && button.FindAncestorOfType<FieldRow>() is null)
            .Focus();
        RenderedShell.Drain();
    }

    [Theory]
    [MemberData(nameof(Surfaces))]
    public Task Locking_while_shown_takes_the_value_off_the_next_frame(string surface) => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell();
        shell.Window.Width = _roomForValues;
        var (cell, value) = shell.Open(surface);
        var style = TextStyle.Of(cell);

        shell.Toggle(shell.ToggleOf(cell));
        var shown = shell.Frame();
        Assert.True(shown.Shows(value, style, shown.Everywhere), "the value is not drawn before the lock");

        shell.PressLock();

        Assert.True(shell.IsLocked);
        Assert.Null(shell.Session.Unlocked);

        var locked = shell.Frame();
        var label = shell.Named<TextBlock>("PasswordLabel");
        Assert.True(
            locked.Shows(label.Text!, TextStyle.Of(label), locked.Of(label, shell.Window)),
            "the unlock screen is not what the next frame draws");
        AssertNoSecretIn(locked, style);
        AssertNoSecretExposed(shell);
    });

    /// <summary>An env value shows by Space on its eye, as an item's password does, until Space again; the eye keeps the keyboard.</summary>
    [Fact]
    public Task Space_on_an_env_values_eye_draws_it_until_Space_again() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell();
        var (cell, value) = shell.Open("env");
        var style = TextStyle.Of(cell);
        var eye = shell.ToggleOf(cell);
        eye.Focus(NavigationMethod.Tab);
        RenderedShell.Drain();

        TapSpace(shell);
        var shown = shell.Frame();
        Assert.True(shown.Shows(value, style, shown.Of(cell, shell.Window)), "Space on the value's eye does not draw the value");
        Assert.True(eye.IsFocused, "the eye lost focus");

        TapSpace(shell);
        AssertNoSecretIn(shell.Frame(), style);
        Calm(shell);
        var hidden = shell.Frame();
        Assert.True(hidden.Shows(new string('•', RevealedValue.MaskDots), style, hidden.Of(cell, shell.Window)), "the dots are not drawn after the second Space");
        AssertNoSecretIn(hidden, style);
        AssertNoSecretExposed(shell);
    });

    /// <summary>
    /// A click on a value's dots reveals and copies nothing: on the open item it edits the field in place, its value drawn only in the editor that
    /// holds the keyboard and never published; where nothing is edited, as on a revision or Env, the dots stay.
    /// </summary>
    [Theory]
    [MemberData(nameof(Surfaces))]
    public Task A_click_on_a_masked_cell_reveals_and_copies_nothing(string surface) => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell();
        shell.Window.Width = _roomForValues;
        var (cell, _) = shell.Open(surface);
        var style = TextStyle.Of(cell);

        shell.Tap(cell);
        WindowInput.Leave(shell.Window);
        RenderedShell.Drain();

        if (surface is "current" or "field" or "plain-field")
        {
            var editor = Assert.Single(shell.Window.GetVisualDescendants().OfType<SecretEditor>(), each => each.IsEffectivelyVisible);
            Assert.True(editor.IsFocused, "the click edited nothing in place");
            Assert.False(cell.IsRevealed);
            Assert.Null(RevealedValue.Shown);
            Assert.Null(shell.Clipboard.Content);
            AssertNoSecretExposed(shell);
            return;
        }

        var frame = shell.Frame();
        Assert.False(cell.IsRevealed);
        Assert.Null(RevealedValue.Shown);
        Assert.Null(shell.Clipboard.Content);
        Assert.True(frame.Shows(new string('•', RevealedValue.MaskDots), style, frame.Of(cell, shell.Window)), "the cell's dots are not drawn after a click on it");
        AssertNoSecretIn(frame, style);
    });

    /// <summary>Another stage's segment chooses that stage, and reveals nothing.</summary>
    [Fact]
    public Task A_click_on_another_stages_segment_selects_it_and_reveals_nothing() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell(seed: vault => ProjectVariables.Set(vault, "billing", "staging", "STRIPE_KEY", "SENTINEL-STAGING-VALUE-c41d"));
        var project = shell.OpenProject();
        project.SelectedProfile = "dev";
        RenderedShell.Drain();
        var other = shell.Window.GetVisualDescendants().OfType<ChoiceSegment>()
            .Single(segment => segment.DataContext is EnvProfileColumn { Name: "staging" });

        shell.Tap(other);

        Assert.Equal("staging", project.SelectedProfile);
        Assert.Null(RevealedValue.Shown);
    });

    /// <summary>
    /// The keyboard's way to a value on Env: Tab reaches its eye, named by its key and never by its value, Space shows it, Tab on to
    /// its copy icon keeps it shown, and Space on the eye again hides it.
    /// </summary>
    [Fact]
    public Task On_Env_Tab_reaches_a_values_eye_Space_shows_it_until_Space_again() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell();
        var (cell, value) = shell.Open("env");
        var style = TextStyle.Of(cell);
        var eye = shell.ToggleOf(cell);

        for (var tab = 0; tab < 200 && !eye.IsFocused; tab++)
        {
            shell.Window.KeyPressQwerty(PhysicalKey.Tab, RawInputModifiers.None);
            shell.Window.KeyReleaseQwerty(PhysicalKey.Tab, RawInputModifiers.None);
            RenderedShell.Drain();
        }

        Assert.True(eye.IsFocused, "Tab does not reach the value's eye");
        Assert.Equal("Reveal STRIPE_KEY", AutomationProperties.GetName(eye));

        TapSpace(shell);
        var shown = shell.Frame();
        Assert.True(shown.Shows(value, style, shown.Of(cell, shell.Window)), "Space on the eye does not draw the value");

        shell.Window.KeyPressQwerty(PhysicalKey.Tab, RawInputModifiers.None);
        shell.Window.KeyReleaseQwerty(PhysicalKey.Tab, RawInputModifiers.None);
        RenderedShell.Drain();
        Assert.False(eye.IsFocused);
        Assert.True(cell.IsRevealed, "moving the keyboard to the copy icon hid the value");

        eye.Focus(NavigationMethod.Tab);
        TapSpace(shell);
        Assert.False(cell.IsRevealed);
        AssertNoSecretIn(shell.Frame(), style);
    });

    /// <summary>A long value shown at the window's narrowest stays inside its row, cut short rather than drawn past the card's edge.</summary>
    [Fact]
    public Task A_long_value_on_Env_stays_inside_its_row() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell(seed: vault => ProjectVariables.Set(vault, "billing", "LONG_KEY", new string('x', 400)));
        shell.Window.Width = 720;
        shell.OpenProject();
        RenderedShell.Drain();
        var cell = shell.Window.GetVisualDescendants().OfType<RevealedValue>().Single(value => value.DataContext is EnvVariableRow { Key: "LONG_KEY" });
        var row = cell.GetVisualAncestors().OfType<FieldRow>().First(field => field.Classes.Contains("variable-row"));

        cell.BeginReveal();
        RenderedShell.Drain();

        Assert.True(cell.IsRevealed);
        var valueEnds = cell.TranslatePoint(new Point(cell.ShownRoom, 0), shell.Window)!.Value.X;
        var rowEnds = row.TranslatePoint(new Point(row.Bounds.Width, 0), shell.Window)!.Value.X;
        Assert.True(valueEnds <= rowEnds, $"the value ends at {valueEnds} and its row at {rowEnds}");
        cell.EndReveal();
    });

    [Fact]
    public Task A_click_on_Reveal_draws_the_value_where_the_detail_replaces_the_list() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell();
        // Under 860 wide the list and the item pane stack, an opened item taking the list's place.
        shell.Window.Width = 820;
        var (cell, value) = shell.Open("current");
        var style = TextStyle.Of(cell);
        var toggle = shell.ToggleOf(cell);

        Assert.True(shell.Window.GetVisualDescendants().OfType<ListDetail>().Single().ShowsBack, "the detail does not stand in the list's place");
        ToolTip.SetServiceEnabled(toggle, false);

        shell.Toggle(toggle);
        var shown = shell.Frame();
        Assert.True(shown.Shows(value, style, shown.Of(cell, shell.Window)), "the revealed value is not drawn in its cell");

        shell.Toggle(toggle);
        var hidden = shell.Frame();
        Assert.False(hidden.Shows(value, style, hidden.Everywhere), "the value is still drawn after the second click");
    });

    /// <summary>A value longer than its cell is cut on its one line, so the cell keeps its width and height, and its tooltip draws it whole without publishing it.</summary>
    [Fact]
    public Task A_long_revealed_value_is_cut_within_its_cell_and_drawn_whole_in_its_tooltip() => HeadlessSession.On(() =>
    {
        var longValue = new string('x', 150);
        using var shell = new RenderedShell(seed: vault => vault.AddEntry(new Core.VaultEntry { Title = "long", Username = "me", Password = longValue }));
        var entries = shell.Show<EntriesViewModel>(DestinationKind.Entries);
        entries.Selected = entries.Rows.Single(row => row.Title == "long");
        RenderedShell.Drain();
        var cell = shell.Named<RevealedValue>("CurrentPassword");
        shell.Frame();
        var atRest = cell.Bounds;

        cell.BeginReveal();
        shell.Frame();

        Assert.Equal(longValue, cell.Rendered);
        Assert.Equal(atRest.Size, cell.Bounds.Size);
        Assert.True(cell.IsCut, "a value longer than its cell was not cut");
        var tip = Assert.IsAssignableFrom<Avalonia.Controls.Control>(Avalonia.Controls.ToolTip.GetTip(cell));
        Assert.Null(Avalonia.Automation.AutomationProperties.GetName(tip));
        AutomationSurface.AssertNothingExposes(shell.Window, longValue);
        cell.EndReveal();
        Assert.Null(Avalonia.Controls.ToolTip.GetTip(cell));
    });

    public static TheoryData<string, string> WaysOut()
    {
        var data = new TheoryData<string, string>();

        foreach (var surface in Surfaces.Select(row => (string)row.Data))
        {
            foreach (var way in new[] { "window focus", "minimize", "another place" })
            {
                data.Add(surface, way);
            }
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(WaysOut))]
    public Task Each_way_out_takes_the_value_off_the_frame_and_the_toggle_says_Reveal_again(string surface, string way) => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell();
        shell.Window.Width = _roomForValues;
        var (cell, value) = shell.Open(surface);
        var style = TextStyle.Of(cell);

        cell.BeginReveal();
        RenderedShell.Drain();
        var shown = shell.Frame();
        Assert.True(shown.Shows(value, style, shown.Everywhere), "the value is not drawn before leaving");

        switch (way)
        {
            case "window focus":
                WindowInput.Deactivate(shell.Window);
                break;
            case "minimize":
                shell.Window.WindowState = WindowState.Minimized;
                RenderedShell.Drain();
                shell.Window.WindowState = WindowState.Normal;
                break;
            default:
                shell.Show<SettingsViewModel>(DestinationKind.Settings);
                break;
        }

        RenderedShell.Drain();
        Assert.Null(RevealedValue.Shown);
        AssertNoSecretIn(shell.Frame(), style);
        AssertNoSecretExposed(shell);
        Assert.DoesNotContain(shell.Window.GetVisualDescendants().OfType<RevealButton>(), button => (AutomationProperties.GetName(button) ?? string.Empty).StartsWith("Hide", StringComparison.Ordinal));
    });

    /// <summary>A search that hides the selected item closes the pane, and a group that does not hold it, and neither leaves its value behind.</summary>
    [Theory]
    [InlineData("search")]
    [InlineData("another item")]
    public Task Leaving_the_item_takes_its_value_off_the_frame(string how) => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell(seed: vault => vault.AddEntry(new Core.VaultEntry { GroupPath = "work", Title = "gitlab", Username = "me", Password = "other-password-of-gitlab" }));
        shell.Window.Width = _roomForValues;
        var (cell, value) = shell.Open("current");
        var style = TextStyle.Of(cell);
        var entries = Assert.IsType<EntriesViewModel>(shell.Shell.Content);
        cell.BeginReveal();
        RenderedShell.Drain();
        var shown = shell.Frame();
        Assert.True(shown.Shows(value, style, shown.Everywhere), "the value is not drawn before leaving");

        switch (how)
        {
            case "search":
                entries.Search = "no item is called this";
                break;
            default:
                entries.Selected = entries.Rows.Single(row => row.Title == "gitlab");
                break;
        }

        RenderedShell.Drain();
        Assert.False(cell.IsRevealed);
        Assert.Null(RevealedValue.Shown);
        AssertNoSecretIn(shell.Frame(), style);
    });

    /// <summary>Editing the password in place puts its editor where the revealed cell was and leaves the cell attached; Esc must find dots.</summary>
    [Fact]
    public Task Editing_the_password_ends_its_reveal_and_restoring_finds_dots() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell();
        var (cell, _) = shell.Open("current");
        var detail = Assert.IsType<EntriesViewModel>(shell.Shell.Content).Detail!;
        cell.BeginReveal();

        detail.EditPartCommand.Press(ItemParts.Password);
        RenderedShell.Drain();
        shell.Frame();
        Assert.False(cell.IsRevealed);

        detail.RestoreCommand.Execute(null);
        RenderedShell.Drain();
        Assert.False(cell.IsRevealed);
    });

    /// <summary>A value saved elsewhere while the pane stays open must not stay drawn as it was.</summary>
    [Fact]
    public Task A_saved_change_is_what_the_shown_cell_draws() => HeadlessSession.On(() =>
    {
        const string next = "SENTINEL-NEXT-CURRENT-b71e";
        using var shell = new RenderedShell();
        var (cell, _) = shell.Open("current");
        cell.BeginReveal();

        shell.Session.Unlocked!.UpdateEntry(new Core.VaultEntry { Title = "github", Username = "me", Password = next });
        Assert.IsType<EntriesViewModel>(shell.Shell.Content).Detail!.Reload();
        RenderedShell.Drain();

        Assert.Equal(next, cell.Rendered);
    });

    /// <summary>Idle lock is the same lock with another reason, and takes the same way off the screen.</summary>
    [Fact]
    public Task An_idle_lock_takes_the_value_off_the_next_frame() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell();
        shell.Window.Width = _roomForValues;
        var (cell, value) = shell.Open("current");
        var style = TextStyle.Of(cell);
        cell.BeginReveal();
        RenderedShell.Drain();
        var shown = shell.Frame();
        Assert.True(shown.Shows(value, style, shown.Everywhere), "the value is not drawn before the lock");

        ((ManualClock)shell.Session.Clock).Advance(shell.Session.IdleTimeout + TimeSpan.FromSeconds(1));
        shell.UntilLocked();

        Assert.False(cell.IsRevealed);
        Assert.Null(RevealedValue.Shown);
        AssertNoSecretIn(shell.Frame(), style);
    });

    private static void TapSpace(RenderedShell shell)
    {
        shell.Window.KeyPressQwerty(PhysicalKey.Space, RawInputModifiers.None);
        shell.Window.KeyReleaseQwerty(PhysicalKey.Space, RawInputModifiers.None);
        RenderedShell.Drain();
    }

    private static void AssertNoSecretIn(DrawnFrame frame, TextStyle style)
    {
        foreach (var secret in RenderedShell.Secrets)
        {
            Assert.False(frame.Shows(secret, style, frame.Everywhere), $"a {secret.Length}-character secret is drawn");
        }
    }

    private static void AssertNoSecretExposed(RenderedShell shell)
    {
        foreach (var secret in RenderedShell.Secrets)
        {
            AutomationSurface.AssertNothingExposes(shell.Window, secret);
        }
    }
}
