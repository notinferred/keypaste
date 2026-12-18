using Keypaste.Desktop.Navigation;
using Keypaste.Desktop.ViewModels.Items;
using Xunit;

namespace Keypaste.Desktop.Tests.Rendering;

/// <summary>
/// The text written beside each drawn frame: what the window shows, a hidden value as its dots and never its characters, since the
/// file sits beside the frame wherever the frame goes.
/// </summary>
[Trait("Level", "UI")]
public sealed class ShownTextTests
{
    [Fact]
    public Task A_frames_text_holds_its_names_and_dots_but_no_hidden_value() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-shown-text-");
        var entries = shell.Show<EntriesViewModel>(DestinationKind.Entries);
        entries.Selected = entries.Rows.Single(row => row.Title == "github");
        RenderedShell.Drain();
        shell.Frame();

        var runs = ShownText.Runs(shell.Window);

        Assert.Contains("API_TOKEN", runs);
        Assert.Contains(runs, run => run.Length > 0 && run.All(character => character == '•'));
        Assert.DoesNotContain(runs, run => RenderedShell.Secrets.Where(secret => secret != RenderedShell.PlainFieldValue).Any(secret => run.Contains(secret, StringComparison.Ordinal)));
    });
}
