using System.Globalization;
using System.Text.RegularExpressions;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Media;
using Keypaste.Core.Approval;
using Keypaste.Core.Home;
using Keypaste.Core.Ownership;
using Keypaste.Core.Tests;
using Keypaste.Desktop.Session;
using Keypaste.Desktop.Tests.Session;
using Keypaste.Desktop.ViewModels.Cards;
using Keypaste.Desktop.ViewModels.Vaults;
using Keypaste.Desktop.Views.Cards;
using Xunit;

namespace Keypaste.Desktop.Tests.Rendering;

/// <summary>
/// The request cards a drawing shows over the desk, each drawn by the card window the app shows for its kind of request, from the
/// card's own sample: who asks and what, its headline and meta line's names, its reason, its place in the waiting line, how much of
/// its timer is left, whether it is armed and which answer holds focus. Each card's window stands where the drawing places the card,
/// on a frame of the drawing's size, so the gate compares the cards and takes the desk around them from the drawing.
/// </summary>
/// <remarks>
/// The kind of request is read from the card's head, "&lt;who&gt; wants &lt;what&gt;", the words each kind's card says; a card whose
/// kind the app shows no card for leaves its state missing, with the reason.
/// </remarks>
internal static partial class ScreenDrawing
{
    // How long a card waits for its answer, which the drawn timer shows a part of.
    private static readonly TimeSpan _cardLifetime = TimeSpan.FromSeconds(45);

    [GeneratedRegex(@"^(?<who>.+?) wants (?<what>.+)$")]
    private static partial Regex CardHead();

    [GeneratedRegex(@"^(?<count>\d+) secrets together$")]
    private static partial Regex LinkedSecrets();

    [GeneratedRegex(@"^(?<who>\S+) asked to (?<what>.+?)\.(?:\s|$)")]
    private static partial Regex AskedToUnlock();

    /// <summary>Whether a state draws request cards over the desk rather than a window.</summary>
    private static bool IsCards(DrawnSample? sample) => sample?.Cards is { Count: > 0 };

    /// <summary>Why the seeder can't draw a state's cards, or null when it can draw every one.</summary>
    private static string? CardsUnseeded(DrawnSample sample) =>
        sample.Cards!.Select(CardUnseeded).FirstOrDefault(reason => reason is not null);

    private static string? CardUnseeded(DrawnCard card) => Kind(card) switch
    {
        CardKind.None => $"no card of the app's says \"{card.Who}\"",
        CardKind.Agent => "an agent's card is drawn with the Agents page's screens (AgentScreensExport)",
        CardKind.Fill => "a browser's fill is a card the app doesn't show: a paired browser fills without a card",
        _ => null,
    };

    private enum CardKind
    {
        None,
        Unlock,
        Agent,
        TerminalEdit,
        Fill,
    }

    // The kind of request a card asks, by the words of its head.
    private static CardKind Kind(DrawnCard card)
    {
        if (card.Who.StartsWith("Unlock ", StringComparison.Ordinal))
        {
            return CardKind.Unlock;
        }

        if (CardHead().Match(card.Who) is not { Success: true } head)
        {
            return CardKind.None;
        }

        // The words after the middle dot name where the request came from.
        return head.Groups["what"].Value.Split(" \u00b7 ")[0] switch
        {
            "a secret" or "to run a command" or "to change an item" or "to save a value" or "a value keypaste lacks" or "a value for a stage" => CardKind.Agent,
            var what when LinkedSecrets().IsMatch(what) => CardKind.Agent,
            "to change a value" => CardKind.TerminalEdit,
            "to fill a login" => CardKind.Fill,
            _ => CardKind.None,
        };
    }

    /// <summary>Draws a state's cards, each in its own window where the drawing places it, over a frame of the drawing's size.</summary>
    private static void DrawCardsSeeded(string id, DrawnSample sample, string output, double scaling, Action<Window, string>? check)
    {
        var desk = new Window
        {
            Width = _width,
            Height = _height,
            Background = Brushes.Black,
            Position = new PixelPoint(0, 0),
            WindowDecorations = Avalonia.Controls.WindowDecorations.None,
        };
        desk.Show();
        List<(PromptWindow Window, PromptViewModel? Card, ManualClock? UnlockClock)> cards = [];
        List<IDisposable> owned = [];

        try
        {
            if (scaling != 1)
            {
                desk.SetRenderScaling(scaling);
            }

            foreach (var drawn in sample.Cards!)
            {
                var (window, card) = CardWindow(drawn, owned, out var unlockClock);

                // Where the drawing places the card, on the desk's ground: a headless window's shadow band would otherwise be drawn on nothing.
                window.WindowStartupLocation = WindowStartupLocation.Manual;
                window.Background = desk.Background;
                if (card is not null)
                {
                    Hold(card, drawn);
                }

                window.Show();
                window.Position = new PixelPoint((int)((drawn.Box[0] - window.ShadowBand.Left) * scaling), (int)((drawn.Box[1] - window.ShadowBand.Top) * scaling));

                if (scaling != 1)
                {
                    window.SetRenderScaling(scaling);
                }

                Focus(window, drawn);
                cards.Add((window, card, unlockClock));
            }

            Save(desk, output, id, over: [.. cards.Select(card => (TopLevel)card.Window)]);

            // Where each card stands in the frame and how large it is drawn, which the gate scores beside the drawing's boxes.
            if (CutOff is null && output != NoExport)
            {
                File.WriteAllText(Path.Combine(output, id + ".boxes"), System.Text.Json.JsonSerializer.Serialize(cards.Select(card => CardBox(desk, card.Window, scaling))));
            }

            foreach (var (window, _, unlockClock) in cards)
            {
                CutOff?.AddRange(ReachableControls.Problems(window).Concat(LabelledFields.Problems(window)).Concat(RepeatedViews.Problems(window)).Concat(ButtonRoom.Problems(window)).Select(problem => $"{id}: {problem}"));

                if (check is not null)
                {
                    // The walk's keys go to the card in front, as a person's do.
                    window.Activate();
                    WindowInput.Drain();
                    if (window is UnlockCardWindow unlock)
                    {
                        // Activation restarts the safety delay. Walk the card only once it accepts keys.
                        Assert.False(unlock.IsArmed);
                        Assert.NotNull(unlockClock);
                        unlockClock.Advance(UnlockCardWindow.ArmingDelay);
                        WindowInput.Drain();
                        Assert.True(unlock.IsArmed);
                    }

                    check(window, id);
                }
            }
        }
        finally
        {
            foreach (var (window, card, _) in cards)
            {
                window.Close();
                (card as IDisposable)?.Dispose();
            }

            desk.Close();

            foreach (var thing in Enumerable.Reverse(owned))
            {
                thing.Dispose();
            }
        }
    }

    // The card inside its window's shadow band, in the frame's pixels: left, top, width and height.
    private static double[] CardBox(Window desk, PromptWindow card, double scaling)
    {
        var box = new Rect(OffsetIn(desk, card), card.Bounds.Size).Deflate(card.ShadowBand);
        return [.. new[] { box.X, box.Y, box.Width, box.Height }.Select(value => Math.Round(value * scaling))];
    }

    // Its place in the line, how much of its time is left, and whether it is armed or expired, as drawn.
    private static void Hold(PromptViewModel card, DrawnCard drawn)
    {
        if (drawn.Queue is { } queue && queue.Split(" of ") is [var place, var count])
        {
            card.InLine(int.Parse(place, CultureInfo.InvariantCulture), int.Parse(count, CultureInfo.InvariantCulture));
        }

        card.Tick(_cardLifetime);
        card.Tick(_cardLifetime * (drawn.Timer ?? 1));

        if (drawn.Body == PromptViewModel.ExpiredText)
        {
            card.Withdraw();
            card.Expire(drawn.Foot is [var asked, ..] ? asked : string.Empty);
        }

        // A card drawn with its timer full is the one just shown, which takes no answer yet (A53's arming); any other is armed.
        if (drawn.Timer is not >= 1)
        {
            card.Arm();
        }
    }

    // The answer the drawing shows holding focus, reached as a person reaches it: Tab from a card that opened with nothing focused.
    private static void Focus(Window window, DrawnCard drawn)
    {
        if (drawn.Answers?.FirstOrDefault(answer => answer.Focus) is not { } focused)
        {
            return;
        }

        window.Activate();
        WindowInput.Drain();

        for (var stop = 0; stop < 20 && (window.FocusManager?.GetFocusedElement() as Button)?.Content as string != focused.Text; stop++)
        {
            window.KeyPressQwerty(PhysicalKey.Tab, RawInputModifiers.None);
            window.KeyReleaseQwerty(PhysicalKey.Tab, RawInputModifiers.None);
            WindowInput.Drain();
        }

        Assert.Equal(focused.Text, (window.FocusManager?.GetFocusedElement() as Button)?.Content as string);
    }

    private static string? Fact(DrawnCard card, string name) => card.Facts?.FirstOrDefault(fact => fact is [var key, _] && key == name)?[1];

    // The unlock card over a locked vault Touch ID can open, holding the request the drawing's words name, "Chrome asked to fill a login on
    // northwind.dev", waiting for the vault: its requester and what it asked.
    private static UnlockCardWindow UnlockCard(DrawnCard card, List<IDisposable> owned, ManualClock clock)
    {
        if (AskedToUnlock().Match(card.Body ?? string.Empty) is not { Success: true } asked)
        {
            throw new UnseededException($"its words \"{card.Body}\" don't say who asked to do what");
        }

        var demo = new DemoVault();
        owned.Add(demo);
        // The card names the vault by its file.
        var path = Path.Combine(demo.Home, card.Who["Unlock ".Length..] + ".kdbx");
        File.Copy(demo.Path, path);
        Core.Recent.RecentVaults.Save(KeypasteHome.RecentPath(demo.Home), [new Core.Recent.RecentVault(path, AppClock.Start)]);
        var session = new AppVaultSession(CheapKeyDerivation.Policy, clock, home: demo.Home, quickUnlock: new FakeQuickUnlockKeys(MachineQuickUnlock.TouchIdName));
        owned.Add(session);
        session.TurnedOnEarlier(path);

        using (var master = TempVault.Secret(_master))
        {
            Assert.Equal(UnlockOutcome.Opened, session.TryUnlock(path, master.Value));
        }

        Assert.True(session.CanResume(session.VaultPath));
        session.Lock(VaultLockReason.Manual);
        var unlock = new UnlockViewModel(session, demo.Home, new FakeVaultFilePicker(), () => { }, lockedBy: VaultLockReason.Manual);
        owned.Add(unlock);
        var waiting = new WaitingToUnlock(clock);
        var kind = asked.Groups["who"].Value is "Chrome" or "Firefox" or "Safari" or "Edge" ? UnlockWaitKind.Browser : UnlockWaitKind.Agent;
        waiting.TryAdd(kind, asked.Groups["who"].Value, VaultIdentity.Of(demo.Home, path), asked.Groups["what"].Value, out _);
        unlock.ShowWaiting(waiting.Waiting, clock.GetUtcNow());
        return new UnlockCardWindow(unlock, clock);
    }

    // The card window the app shows for the drawn card's kind of request, with the drawing's names and words.
    private static (PromptWindow Window, PromptViewModel? Card) CardWindow(DrawnCard card, List<IDisposable> owned, out ManualClock? unlockClock)
    {
        unlockClock = null;

        switch (Kind(card))
        {
            case CardKind.Unlock:
                unlockClock = new ManualClock(AppClock.Start);
                return (UnlockCard(card, owned, unlockClock), null);

            case CardKind.TerminalEdit:
                {
                    var model = new TerminalEditViewModel(new TerminalEditPrompt { Command = Fact(card, "Command") ?? "keypaste set", Item = card.What!, Changes = card.Diff?.Select(line => line.Text).ToList() ?? [] });
                    return (new TerminalEditWindow(model), model);
                }

            default:
                throw new UnseededException(CardUnseeded(card) ?? "its card isn't one the seeder draws");
        }
    }
}
