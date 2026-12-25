using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.VisualTree;
using Keypaste.Desktop.Navigation;
using Keypaste.Desktop.ViewModels.Items;
using Xunit;

namespace Keypaste.Desktop.Tests.Rendering;

/// <summary>
/// An item's title in its header reads as the list reads it: words in the interface face at the title size, semibold, a machine name in the
/// monospace (DX-022). A field's label takes its face from its name's shape alone, a machine name such as <c>API_TOKEN</c> in the monospace and
/// words in the interface face, so the face never tells protected from plain.
/// </summary>
/// <remarks>
/// Read from the frame: each claim that a text is drawn in one face sits beside the claim that the
/// same text in the other face is not, in the same place.
/// </remarks>
[Trait("Level", "UI")]
public sealed class TitleTypographyTests
{
    [Fact]
    public Task A_login_is_titled_in_words_in_its_header_and_its_list_row_and_its_labels_take_their_names_shape() => HeadlessSession.On(() =>
    {
        using var shell = Open("github");
        var frame = shell.Frame();
        var title = frame.Of(shell.Named<TextBlock>("EntryTitle"), shell.Window);

        Assert.True(frame.Shows("github", Heading(Sans), title), "the header's title is not drawn in sans");
        Assert.False(frame.Shows("github", Heading(Mono), title), "the header's title is drawn in mono");

        var row = frame.Of(RowTitle(shell, "github"), shell.Window);
        Assert.True(frame.Shows("github", Row(Sans), row), "the list row's title is not drawn in sans");
        Assert.False(frame.Shows("github", Row(Mono), row), "the list row's title is drawn in mono");

        // A protected field and a plain one: each label's face follows its name, never its protection.
        var token = shell.Window.GetVisualDescendants().OfType<TextBlock>().Single(block => block is { Name: "Label", Text: "API_TOKEN" });
        var region = shell.Window.GetVisualDescendants().OfType<TextBlock>().Single(block => block is { Name: "Label", Text: "Region" });
        Assert.Equal(Mono, token.FontFamily);
        Assert.Equal(Sans, region.FontFamily);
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

    // The header's title as the design sets each face: words semibold at -0.01em, a machine name medium at -0.02em.
    private static TextStyle Heading(FontFamily family) =>
        family == Mono ? new(new Typeface(family, FontStyle.Normal, FontWeight.Medium), 20, -0.4) : new(new Typeface(family, FontStyle.Normal, FontWeight.SemiBold), 20, -0.2);

    private static TextStyle Row(FontFamily family) => new(new Typeface(family), 13);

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
