using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.VisualTree;
using Keypaste.Desktop.Navigation;
using Keypaste.Desktop.ViewModels;
using Xunit;

namespace Keypaste.Desktop.Tests.Rendering;

/// <summary>
/// An item's title in its header is drawn in the monospace at the title size, 500, as the design draws every item's header; in the list a title that
/// reads as words stays in the interface face. A field's label takes the label face whatever it names, so the face never tells protected from plain.
/// </summary>
/// <remarks>
/// Read from the frame: each claim that a text is drawn in one face sits beside the claim that the
/// same text in the other face is not, in the same place.
/// </remarks>
[Trait("Level", "UI")]
public sealed class TitleTypographyTests
{
    [Fact]
    public Task A_login_is_titled_in_mono_in_its_header_in_sans_in_the_list_and_its_field_labels_share_one_face() => HeadlessSession.On(() =>
    {
        using var shell = Open("github");
        var frame = shell.Frame();
        var title = frame.Of(shell.Named<TextBlock>("EntryTitle"), shell.Window);

        Assert.True(frame.Shows("github", Heading(Mono), title), "the header's title is not drawn in mono");
        Assert.False(frame.Shows("github", Heading(Sans), title), "the header's title is drawn in sans");

        var row = frame.Of(RowTitle(shell, "github"), shell.Window);
        Assert.True(frame.Shows("github", Row(Sans), row), "the list row's title is not drawn in sans");
        Assert.False(frame.Shows("github", Row(Mono), row), "the list row's title is drawn in mono");

        var label = shell.Window.GetVisualDescendants().OfType<TextBlock>().Single(block => block is { Name: "Label", Text: "API_TOKEN" });
        Assert.Equal(Sans, label.FontFamily);
        Assert.False(frame.Shows("API_TOKEN", new TextStyle(new Typeface(Mono), 12), frame.Everywhere), "a field's label is drawn in mono");
    });

    [Fact]
    public Task The_sidebar_heads_the_vault_by_its_title_in_sans_and_the_title_bar_locks_by_its_icon() => HeadlessSession.On(() =>
    {
        using var shell = Open("github", secondVault: "acme");
        var frame = shell.Frame();
        var vault = shell.Named<TextBlock>("VaultTitle");
        var heading = frame.Of(vault, shell.Window);

        // The sidebar's heading: the vault's name in the label size, sans, regular.
        Assert.Equal("vault", vault.Text);
        Assert.True(frame.Shows("vault", new TextStyle(new Typeface(Sans), 11.5), heading), "the vault's title is not drawn in sans");
        Assert.False(frame.Shows("vault", new TextStyle(new Typeface(Mono), 11.5), heading), "the vault's title is drawn in mono");
        Assert.Equal(Keypaste.Desktop.Resources.Strings.LockNow, Avalonia.Automation.AutomationProperties.GetName(shell.Named<Button>("LockButton")));
    });

    private static FontFamily Sans => (FontFamily)Avalonia.Application.Current!.FindResource("KpSans")!;

    private static FontFamily Mono => (FontFamily)Avalonia.Application.Current!.FindResource("KpMono")!;

    private static TextStyle Heading(FontFamily family) => new(new Typeface(family, weight: FontWeight.Medium), 20);

    private static TextStyle Row(FontFamily family) => new(new Typeface(family, weight: FontWeight.SemiBold), 13);

    private static RenderedShell Open(string title, string? secondVault = null)
    {
        var shell = new RenderedShell("keypaste-typography-", secondVault: secondVault);
        var entries = shell.Show<EntriesViewModel>(DestinationKind.Entries);
        entries.Selected = entries.Rows.Single(row => row.Title == title);
        RenderedShell.Drain();
        return shell;
    }

    private static TextBlock RowTitle(RenderedShell shell, string title) =>
        shell.Window.GetVisualDescendants()
            .OfType<ListBoxItem>()
            .Single(item => item.DataContext is EntryRow row && row.Title == title)
            .GetVisualDescendants()
            .OfType<TextBlock>()
            .First(block => block.Text == title);
}
