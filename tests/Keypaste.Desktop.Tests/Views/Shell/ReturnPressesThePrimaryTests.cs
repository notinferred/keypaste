using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using Keypaste.Desktop.Navigation;
using Keypaste.Desktop.Tests.Rendering;
using Keypaste.Desktop.ViewModels.Items;
using Keypaste.Desktop.ViewModels.Settings;
using Xunit;

namespace Keypaste.Desktop.Tests.Views.Shell;

/// <summary>Return in a form's field presses the form's primary action, as it does in every Mac and Windows form.</summary>
[Trait("Level", "UI")]
public sealed class ReturnPressesThePrimaryTests
{
    [Fact]
    public Task Return_in_change_access_reviews_the_change_and_Escape_closes_it() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-return-access-");
        var current = shell.OpenField("CurrentPassword");
        var access = Assert.IsType<SettingsViewModel>(shell.Shell.Content).Access;
        WindowInput.Click(shell.Window, current);
        WindowInput.Type(shell.Window, RenderedShell.Master);
        WindowInput.Click(shell.Window, shell.Named<Keypaste.Desktop.Controls.MaskedInput>("AccessNewPassword"));
        WindowInput.Type(shell.Window, "a new master password");
        WindowInput.Click(shell.Window, shell.Named<Keypaste.Desktop.Controls.MaskedInput>("AccessConfirmPassword"));
        WindowInput.Type(shell.Window, "a new master password");

        Press(shell, PhysicalKey.Enter);

        Assert.True(access.IsConfirming);
        access.CancelCommand.Execute(null);
        RenderedShell.Drain();
        WindowInput.Click(shell.Window, current);

        Press(shell, PhysicalKey.Escape);

        Assert.False(access.IsFormOpen);
    });

    [Fact]
    public Task Return_in_an_items_tag_box_adds_the_tag() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-return-tag-");
        var entries = shell.Show<EntriesViewModel>(DestinationKind.Entries);
        entries.Selected = entries.Rows.Single(row => row.Title == "github");
        RenderedShell.Drain();
        entries.Detail!.EditCommand.Press(NewItemField.Tags);
        RenderedShell.Drain();
        shell.Named<AutoCompleteBox>("EditTag").GetVisualDescendants().OfType<TextBox>().First().Focus(NavigationMethod.Tab);
        RenderedShell.Drain();
        WindowInput.Type(shell.Window, "work");

        Press(shell, PhysicalKey.Enter);

        // The tag box's Return is its own Add tag, so the tags stay in their edit for the next keep to write them.
        Assert.Contains("work", entries.Detail!.DraftTags.Select(chip => chip.Tag));
        Assert.True(entries.Detail.IsEditing);
    });

    private static void Press(RenderedShell shell, PhysicalKey key)
    {
        shell.Window.KeyPressQwerty(key, RawInputModifiers.None);
        shell.Window.KeyReleaseQwerty(key, RawInputModifiers.None);
        RenderedShell.Drain();
    }
}
