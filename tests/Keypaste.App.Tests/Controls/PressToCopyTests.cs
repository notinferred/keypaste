using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using Keypaste.App.Controls;
using Keypaste.App.Navigation;
using Keypaste.App.Tests.Rendering;
using Keypaste.App.ViewModels;
using Keypaste.Core.Tests;
using Xunit;

namespace Keypaste.App.Tests.Controls;

/// <summary>Pressing a value copies it through the existing clipboard path, by Tab and a key as by a pointer, confirms it where it was pressed for about a second, and never names the value.</summary>
[Trait("Level", "UI")]
public sealed class PressToCopyTests
{
    private static PressToCopy Open(RenderedShell shell, ManualClock clock, string name)
    {
        shell.Window.SetValue(PressToCopy.ClockProperty, clock);
        var entries = shell.Show<EntriesViewModel>(DestinationKind.Entries);
        entries.Selected = entries.Rows.Single(row => row.Title == "github");
        RenderedShell.Drain();
        shell.Frame();
        return shell.Named<PressToCopy>(name);
    }

    [Fact]
    public Task A_press_copies_the_secret_through_the_clearing_clipboard_and_says_Copied_where_it_was_pressed() => HeadlessSession.On(() =>
    {
        var clock = new ManualClock();
        using var shell = new RenderedShell("keypaste-press-copy-");
        var value = Open(shell, clock, "CopyPasswordValue");
        Control Mark() => value.GetVisualDescendants().OfType<Control>().Single(control => control.Name == "CopiedMark");

        Assert.DoesNotContain(":copied", value.Classes);
        Assert.False(Mark().IsEffectivelyVisible, "Copied is in the row before any copy");
        shell.Tap(value);
        RenderedShell.Drain();
        shell.Frame();

        Assert.True(shell.Shell.Clipboard.IsCounting, "the copy did not go through the clearing clipboard");
        Assert.Equal(RenderedShell.Current, shell.Clipboard.Content);
        Assert.True(shell.Clipboard.ContentWasSetAsASecret);
        Assert.Contains(":copied", value.Classes);

        // Confirmed in place, and the clipboard's countdown toast shows beside it.
        Assert.True(shell.Shell.Clipboard.IsVisible);
        Assert.Equal(15, shell.Shell.Clipboard.SecondsLeft);
        Assert.True(Mark().IsEffectivelyVisible);
        var copied = value.Bounds;
        Assert.Equal(TimeSpan.FromSeconds(1.2), PressToCopy.CheckShownFor);

        clock.Advance(PressToCopy.CheckShownFor);
        RenderedShell.Drain();
        shell.Frame();

        Assert.DoesNotContain(":copied", value.Classes);
        Assert.Equal(copied, value.Bounds);

        // Once its fade back has run, Copied leaves the row again.
        clock.Advance(TimeSpan.FromMilliseconds(250));
        RenderedShell.Drain();
        Assert.False(Mark().IsEffectivelyVisible, "Copied stays in the row after its fade");
    });

    [Fact]
    public Task A_copy_with_no_place_clicked_still_shows_the_toast() => HeadlessSession.On(async () =>
    {
        using var shell = new RenderedShell("keypaste-press-toast-");
        _ = Open(shell, new ManualClock(), "CopyPasswordValue");

        await shell.Shell.Clipboard.CopyAsync("SENTINEL-MENU-COPY-5d1e", "Password");

        Assert.True(shell.Shell.Clipboard.IsVisible);
        Assert.Equal(15, shell.Shell.Clipboard.SecondsLeft);
    });

    [Fact]
    public Task A_copy_that_does_not_reach_the_clipboard_shows_no_check() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-press-failed-");
        var value = Open(shell, new ManualClock(), "CopyPasswordValue");
        shell.Clipboard.SetFails = true;

        shell.Tap(value);
        RenderedShell.Drain();

        Assert.NotNull(shell.Shell.Clipboard.Failure);
        Assert.DoesNotContain(":copied", value.Classes);
        Assert.True(shell.Shell.Clipboard.IsVisible, "a failed copy must still say so in the toast");
    });

    [Theory]
    [InlineData(PhysicalKey.Enter)]
    [InlineData(PhysicalKey.Space)]
    public Task Tab_reaches_it_and_a_key_presses_it(PhysicalKey key) => HeadlessSession.On(() =>
    {
        var clock = new ManualClock();
        using var shell = new RenderedShell("keypaste-press-key-");
        var value = Open(shell, clock, "CopyUsername");

        Assert.True(value.Focusable && value.IsTabStop);
        value.Focus(NavigationMethod.Tab);
        RenderedShell.Drain();
        shell.Window.KeyPressQwerty(key, RawInputModifiers.None);
        shell.Window.KeyReleaseQwerty(key, RawInputModifiers.None);
        RenderedShell.Drain();

        Assert.Equal("me", shell.Clipboard.Content);
    });

    [Fact]
    public Task Its_accessible_name_is_fixed_words_never_the_value() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-press-name-");
        var value = Open(shell, new ManualClock(), "CopyPasswordValue");

        Assert.Equal("Copy the password", AutomationProperties.GetName(value));
        Assert.All(RenderedShell.Secrets, secret => AutomationSurface.AssertNothingExposes(shell.Window, secret));
    });
}
