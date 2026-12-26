using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Keypaste.Core;
using Keypaste.Core.Tests;
using Keypaste.Desktop.Navigation;
using Keypaste.Desktop.Tests.Rendering;
using Keypaste.Desktop.ViewModels.Items;
using Xunit;

namespace Keypaste.Desktop.Tests.Views.Items;

/// <summary>A vault file that turns read-only under an open Type turns its switch off, and the keyboard stays in the card.</summary>
[Trait("Level", "UI")]
public sealed class ReadOnlyTypeTests
{
    /// <summary>In a vault that is read-only already neither control is on, so the card itself holds the keyboard and Escape closes it.</summary>
    [Fact]
    public Task Opened_in_a_read_only_vault_the_card_holds_the_keyboard() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-type-opened-read-only-");
        using var mark = ReadOnlyMark.Put(ReadOnlyMark.File, shell.Session.VaultPath!);
        shell.Session.Changes.Look();
        var entries = shell.Show<EntriesViewModel>(DestinationKind.Entries);
        entries.Selected = entries.Rows.Single(row => row.Title == "github");
        shell.Settle();
        var row = ItemEditTests.FieldRowOf(shell, "API_TOKEN");
        Assert.True(row.Focus(NavigationMethod.Tab));
        Assert.IsType<EntryFieldRow>(row.DataContext).TypePopoverCommand.Execute(null);
        shell.Settle();

        Assert.False(shell.Named<Button>("TypePopoverType").IsEffectivelyEnabled);
        Assert.True(shell.Named<Border>("TypePopover").IsFocused, $"the keyboard is on {shell.Window.FocusManager!.GetFocusedElement()}");

        shell.Window.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
        shell.Window.KeyReleaseQwerty(PhysicalKey.Escape, RawInputModifiers.None);
        shell.Settle();
        Assert.Null(entries.Detail!.TypePopover);
        Assert.True(row.IsFocused, $"the keyboard is on {shell.Window.FocusManager!.GetFocusedElement()}");
    });

    [Fact]
    public Task The_keyboard_goes_from_the_switch_to_the_next_control_that_is_on() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-type-read-only-", vault =>
        {
            vault.AddEntry(new VaultEntry { Title = "box" });
            Assert.True(vault.SetFields(new EntryName(string.Empty, "box"), [new FieldWrite("Runbook", "a\nb", Protect: false, Type: FieldType.Note)]));
        });
        var entries = shell.Show<EntriesViewModel>(DestinationKind.Entries);
        entries.Selected = entries.Rows.Single(row => row.Title == "box");
        shell.Settle();
        var detail = entries.Detail!;
        var row = ItemEditTests.FieldRowOf(shell, "Runbook");
        Assert.True(row.Focus(NavigationMethod.Tab));
        Assert.IsType<EntryFieldRow>(row.DataContext).TypePopoverCommand.Execute(null);
        shell.Settle();
        var hidden = shell.Named<ToggleSwitch>("TypePopoverHidden");
        Assert.True(hidden.Focus(NavigationMethod.Tab));
        shell.Settle();

        using var mark = ReadOnlyMark.Put(ReadOnlyMark.File, shell.Session.VaultPath!);
        shell.Session.Changes.Look();
        shell.Settle();

        Assert.True(detail.IsReadOnlyVault);
        Assert.False(hidden.IsEffectivelyEnabled);
        Assert.NotNull(detail.TypePopover);
        var type = shell.Named<Button>("TypePopoverType");
        Assert.True(type.IsFocused, $"the keyboard is on {shell.Window.FocusManager!.GetFocusedElement()}");
        Assert.Contains(":focus-visible", type.Classes);

        shell.Window.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
        shell.Window.KeyReleaseQwerty(PhysicalKey.Escape, RawInputModifiers.None);
        shell.Settle();
        Assert.Null(detail.TypePopover);
        Assert.True(row.IsFocused, $"the keyboard is on {shell.Window.FocusManager!.GetFocusedElement()}");
        Assert.Contains(":focus-visible", row.Classes);
    });
}
