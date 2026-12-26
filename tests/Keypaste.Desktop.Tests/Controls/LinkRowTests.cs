using Avalonia.Automation;
using Avalonia.Controls;
using Keypaste.Desktop.Controls;
using Xunit;

namespace Keypaste.Desktop.Tests.Controls;

/// <summary>A row of links draws one dot between each two that show, whichever those are, and a screen reader meets only the links.</summary>
[Trait("Level", "UI")]
public sealed class LinkRowTests
{
    [Fact]
    public Task Whichever_links_show_one_dot_stands_between_each_two_and_none_at_an_end() => HeadlessSession.On(() =>
    {
        string[] names = ["a", "b", "c", "d"];
        var links = names.Select(name => new Button { Content = name }).ToArray();
        var row = new LinkRow();
        row.Children.AddRange(links);
        new Window { Content = row }.Show();

        // Down and up again, so every set is reached by links leaving and by links coming.
        foreach (var shown in Enumerable.Range(0, 1 << links.Length).Reverse().Concat(Enumerable.Range(0, 1 << links.Length)))
        {
            for (var at = 0; at < links.Length; at++)
            {
                links[at].IsVisible = (shown & (1 << at)) != 0;
            }

            var drawn = string.Concat(row.Children.Where(part => part.IsVisible).Select(part => part is Button link ? link.Content as string : ((TextBlock)part).Text));
            Assert.Equal(string.Join(" · ", names.Where((_, at) => (shown & (1 << at)) != 0)), drawn);
        }

        Assert.Equal(links.Length - 1, row.Children.OfType<TextBlock>().Count());
        Assert.All(row.Children.OfType<TextBlock>(), dot => Assert.Equal(AccessibilityView.Raw, AutomationProperties.GetAccessibilityView(dot)));
    });
}
