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

/// <summary>A vault file that turns read-only under an open Type and rules turns its switch off, and the keyboard stays in the card.</summary>
[Trait("Level", "UI")]
public sealed class ReadOnlyRulesTests
{
    [Fact]
    public Task The_keyboard_goes_from_the_switch_to_the_next_control_that_is_on() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-rules-read-only-", vault =>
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
        Assert.IsType<EntryFieldRow>(row.DataContext).TypeAndRulesCommand.Execute(null);
        shell.Settle();
        var hidden = shell.Named<ToggleSwitch>("TypeAndRulesHidden");
        Assert.True(hidden.Focus(NavigationMethod.Tab));
        shell.Settle();

        using var mark = ReadOnlyMark.Put(ReadOnlyMark.File, shell.Session.VaultPath!);
        shell.Session.Changes.Look();
        shell.Settle();

        Assert.True(detail.IsReadOnlyVault);
        Assert.False(hidden.IsEffectivelyEnabled);
        Assert.NotNull(detail.TypeAndRules);
        var link = shell.Named<Button>("TypeAndRulesLimits");
        Assert.True(link.IsFocused, $"the keyboard is on {shell.Window.FocusManager!.GetFocusedElement()}");
        Assert.Contains(":focus-visible", link.Classes);

        shell.Window.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
        shell.Window.KeyReleaseQwerty(PhysicalKey.Escape, RawInputModifiers.None);
        shell.Settle();
        Assert.Null(detail.TypeAndRules);
        Assert.True(row.IsFocused, $"the keyboard is on {shell.Window.FocusManager!.GetFocusedElement()}");
        Assert.Contains(":focus-visible", row.Classes);
    });
}
