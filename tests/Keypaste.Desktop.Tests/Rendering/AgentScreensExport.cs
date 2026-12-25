using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Media;
using Avalonia.VisualTree;
using Keypaste.Desktop.Controls;
using Keypaste.Desktop.Tests.Views.Cards;
using Keypaste.Desktop.ViewModels.Cards;
using Keypaste.Desktop.Views.Cards;
using Xunit;

namespace Keypaste.Desktop.Tests.Rendering;

/// <summary>
/// Draws the screens for AI agents to files, a picture for each state of the drawings and with the drawing's sample, when
/// <c>KEYPASTE_AGENT_SCREENS_OUT</c> names a folder. A state that can't be drawn doesn't stop the rest.
/// </summary>
[Collection(nameof(ScreenDrawing))]
[Trait("Level", "UI")]
public sealed class AgentScreensExport
{
    private const string _variable = "KEYPASTE_AGENT_SCREENS_OUT";
    private const double _scale = 2;

    private static readonly double[] _columns = [40, 450, 860];

    private readonly List<string> _failures = [];
    private string _output = string.Empty;

    [Fact]
    public Task The_request_cards_are_drawn_to_files() => Draws(() =>
    {
        Cards("AA4-cards-use", on => [("Development", on.Card(on.Migrate())), ("Then, after Always allow", Step(on.Card(on.Migrate()))), ("Production", on.Card(on.Deploy()))]);
        Cards(
            "AA4-cards-always-allow-use",
            on => [("Choosing what it covers", Step(on.Card(on.Migrate()))), ("This key only", Step(on.Card(on.Migrate()), 0)), ("Everything it can see", Step(on.Card(on.Migrate()), 4))],
            menuOf: 0);
        Cards("AA4-cards-first-time", on => [("Reading a value", on.Card(on.ReadSite())), ("A private key", on.Card(on.Sign())), ("Changing an item", on.Card(on.Rename()))]);
        Cards("AA4-cards-other", on => [("A web request", on.Card(on.Send())), ("A key that isn’t saved", Typed(on.Card(on.AddWebhook()))), ("Something outside its projects", on.Card(on.Pick()))]);
        Cards("AA4-cards-after", on => [("A key the agent hands over", on.Card(on.Save())), ("An edit that would give it more", on.Card(on.MoveIn())), ("Nobody answered yet", Waiting(on.Card(on.Seed())))]);
        Cards("AA7-add-and-change-cards", on => [("Making a secret", on.Card(on.Make())), ("Then, after Always allow", Step(on.Card(on.Make()))), ("A key a service issues", Typed(on.Card(on.AddStripe())))]);
        Cards("AA7-add-and-change-cards-saving", on => [("keypaste makes it", on.Card(on.Make())), ("You type it", Typed(on.Card(on.AddCron()))), ("The agent sends it", on.Card(on.Save()))]);
        Cards("AA7-add-and-change-cards-more", on => [("Replacing a secret", on.Card(on.Switch())), ("Always allow, after a rename", Step(on.Card(on.Rename()))), ("A key that isn’t saved", on.Card(on.AddCronAlsoInDev(), () => "made up"))]);
        Cards("details", on => [("Details", Detailed(on.Card(on.Deploy()))), ("Picked", Chosen(on.Card(on.Pick()))), ("Wide yes", Step(on.Card(on.Deploy()), 3))]);
    });

    private static AgentCardViewModel Step(AgentCardViewModel card, int? size = null)
    {
        card.IsInFront = true;
        card.ChooseCommand.Execute(null);

        if (size is { } chosen)
        {
            card.Rows[0].Choices[chosen].Command.Execute(null);
        }

        return card;
    }

    private static AgentCardViewModel Typed(AgentCardViewModel card)
    {
        card.Value!.Replace("made up it");
        return card;
    }

    private static AgentCardViewModel Waiting(AgentCardViewModel card)
    {
        card.InLine(1, 2);
        card.Wait();
        return card;
    }

    private static AgentCardViewModel Detailed(AgentCardViewModel card)
    {
        card.DetailsOpen = true;
        return card;
    }

    private static AgentCardViewModel Chosen(AgentCardViewModel card)
    {
        card.Picked = card.Options[0];
        return card;
    }

    private Task Draws(Action draw) => HeadlessSession.On(() =>
    {
        var output = Environment.GetEnvironmentVariable(_variable);
        Assert.SkipWhen(string.IsNullOrEmpty(output), $"{_variable} is not set");
        _output = Directory.CreateDirectory(output!).FullName;
        InterfaceZoom.Set(100);
        PlatformTheme.Set(Avalonia.Platform.PlatformThemeVariant.Dark);
        draw();
        Assert.True(_failures.Count == 0, string.Join("\n\n", _failures));
    });

    // Each card's own window stands where the drawing places the card, over a frame of the drawing's size.
    private void Cards(string name, Func<AgentCardSample, (string Caption, AgentCardViewModel Card)[]> cards, int? menuOf = null)
    {
        using AgentCardSample on = new();
        Canvas captions = new();
        Window desk = new() { Width = 1280, Height = 800, Background = new SolidColorBrush(Color.Parse("#0e0e12")), Content = captions, WindowDecorations = WindowDecorations.None };
        List<TopLevel> windows = [];
        desk.Show();
        desk.SetRenderScaling(_scale);

        try
        {
            foreach (var (index, (caption, card)) in cards(on).Index())
            {
                TextBlock heading = new() { Text = caption, FontSize = 13, FontWeight = FontWeight.SemiBold };
                Canvas.SetLeft(heading, _columns[index] + 2);
                Canvas.SetTop(heading, 52);
                captions.Children.Add(heading);
                card.Tick(AgentCardSample.Time * 0.7);

                AgentCardWindow window = new(card) { WindowStartupLocation = WindowStartupLocation.Manual, Background = desk.Background };
                windows.Add(window);
                window.Show();
                window.SetRenderScaling(_scale);
                window.Position = new PixelPoint((int)((_columns[index] - window.ShadowBand.Left) * _scale), (int)((79 - window.ShadowBand.Top) * _scale));
                WindowInput.Drain();

                if (menuOf == index)
                {
                    var button = window.GetVisualDescendants().OfType<Button>().First(row => row.Classes.Contains("may-row") && row.IsEffectivelyVisible);
                    var (_, menu) = Menus.Open(button);
                    Menus.WaitOutTheEntrance();

                    if (menu != window)
                    {
                        windows.Add(menu);
                    }
                }
            }

            ScreenDrawing.Save(desk, _output, name, over: windows);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            _failures.Add($"{name}: {exception}");
        }
        finally
        {
            foreach (var window in windows.OfType<Window>())
            {
                window.Close();
            }

            desk.Close();
        }
    }
}
