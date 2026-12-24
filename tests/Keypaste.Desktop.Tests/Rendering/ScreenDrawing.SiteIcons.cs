using Avalonia.Controls;
using Avalonia.VisualTree;
using Keypaste.Core.Web;
using Keypaste.Desktop.Controls;

namespace Keypaste.Desktop.Tests.Rendering;

/// <summary>The made-up sites' icons, answered by an icon library in memory for each row a drawing shows with its site's icon.</summary>
internal static partial class ScreenDrawing
{
    // Each made-up site's path as its drawing writes it: one shape on a 24-unit grid, its letter cut out by the way it is wound.
    private static readonly Dictionary<string, string> _siteIcons = new(StringComparer.Ordinal)
    {
        ["northwind.dev"] = "M7 2h10a5 5 0 0 1 5 5v10a5 5 0 0 1-5 5H7a5 5 0 0 1-5-5V7a5 5 0 0 1 5-5zm-1 5v10h2.4v-5.4l7.2 5.4H18V7h-2.4v5.4L8.4 7z",
        ["fabrikam.com"] = "M12 2a10 10 0 1 1 0 20 10 10 0 0 1 0-20zM8 7v10h2.5v-3.8h4.5v-2.300h-4.5V9.400H16V7z",
        ["dashboard.contoso.com"] = "M7 2h10a5 5 0 0 1 5 5v10a5 5 0 0 1-5 5H7a5 5 0 0 1-5-5V7a5 5 0 0 1 5-5zm5 4.5L6.5 17h11z",
    };

    // The icons by host: a listed login's site is its name, the open one's its Website.
    private static Dictionary<string, string> DrawnSites(DrawnSample sample)
    {
        Dictionary<string, string> sites = new(StringComparer.Ordinal);

        foreach (var row in (sample.List?.Rows ?? []).Where(row => row.Stored && _siteIcons.ContainsKey(row.Name)))
        {
            var website = row.Selected ? sample.Fields?.FirstOrDefault(field => field.Name == "Website")?.Value : null;
            sites[IconSite.Of(website ?? string.Empty)?.Host ?? row.Name] = _siteIcons[row.Name];
        }

        return sites;
    }

    private static string? IconsOf(Dictionary<string, string> sites, string site) =>
        string.Concat(sites.Where(icon => icon.Key == site || icon.Key.EndsWith("." + site, StringComparison.Ordinal)).Select(icon => $"{icon.Key} {icon.Value}\n")) is { Length: > 0 } answer ? answer : null;

    // The tiles on screen ask once they have stayed there, and each drawn with its site's icon gets it.
    private static void ShowSiteIcons(Window window, FakeIconLibrary library, Dictionary<string, string> sites)
    {
        Until(() =>
        {
            library.Clock.Advance(SiteIcons.Settled);
            WindowInput.Drain();
            return window.GetVisualDescendants().OfType<IconTile>().Where(tile => tile.IsEffectivelyVisible && IconSite.Of(tile.Website ?? string.Empty) is { } asked && sites.ContainsKey(asked.Host))
                .All(tile => tile.SiteIcon is not null);
        });
    }
}
