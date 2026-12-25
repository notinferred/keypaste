using Keypaste.Core.Clients;
using Keypaste.Desktop.ViewModels.Shell;
using Xunit;

namespace Keypaste.Desktop.Tests.Rendering;

/// <summary>What drawn states share about agents. <see cref="AgentScreensExport"/> draws Agents itself, from what a vault holds.</summary>
internal static partial class ScreenDrawing
{
    /// <summary>Whether a state's list is Agents'.</summary>
    private static bool IsAgents(DrawnSample? sample) => SelectedPlace(sample) == Keypaste.Desktop.Resources.Strings.Agents;

    // The place the sidebar marks, by its words.
    private static string? SelectedPlace(DrawnSample? sample) => sample?.Sidebar?.FirstOrDefault(place => place.Selected)?.Place;

    // An AI tool keypaste knows, by the name the list draws.
    private static McpClient? Tool(string name) => McpClientCatalog.All.FirstOrDefault(client => client.DisplayName == name);

    // Waits for work the window's thread finishes, running that thread meanwhile.
    private static void Settle(Task work)
    {
        var until = DateTime.UtcNow.AddSeconds(10);

        while (!work.IsCompleted && DateTime.UtcNow < until)
        {
            WindowInput.Drain();
            Thread.Sleep(10);
        }

        Assert.True(work.IsCompletedSuccessfully, work.Exception?.InnerException?.Message ?? "the work never finished");
    }

    // The access strip's sentence, as the drawing words it.
    private static void ShowStrip(ShellViewModel shell, DrawnSample sample)
    {
        if (sample.Strip is { } sentence)
        {
            SetDrawnState(shell.AccessStrip, nameof(AccessStripViewModel.Sentence), sentence);
            SetDrawnState(shell.AccessStrip, nameof(AccessStripViewModel.OffersEnd), true);
            SetDrawnState(shell.AccessStrip, nameof(AccessStripViewModel.IsShown), true);
        }
    }
}
