using System.Globalization;
using System.Text.RegularExpressions;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Media;
using Keypaste.Core;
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
        CardKind.ItemEdit => "an agent's edit of an item's values, drawn as a diff, is a card the app doesn't show: it asks for a change to an item's expiry or its deletion",
        CardKind.Fill => "a browser's fill is a card the app doesn't show: a paired browser fills without a card",
        _ => null,
    };

    private enum CardKind
    {
        None,
        Unlock,
        Secret,
        Pick,
        Clash,
        Linked,
        Run,
        ItemEdit,
        Supplied,
        Missing,
        Shell,
        TerminalEdit,
        Folder,
        Stage,
        Values,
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
            "a secret" when card.Options is { Count: > 0 } && card.Meta?.Contains("hold different values", StringComparison.Ordinal) == true => CardKind.Clash,
            "a secret" when card.Options is { Count: > 0 } => CardKind.Pick,
            "a secret" => CardKind.Secret,
            var what when LinkedSecrets().IsMatch(what) => CardKind.Linked,
            "to run a command" => CardKind.Run,
            "to change an item" => CardKind.ItemEdit,
            "to save a value" => CardKind.Supplied,
            "a value keypaste lacks" => CardKind.Missing,
            "to load variables into this shell" => CardKind.Shell,
            "to change a value" => CardKind.TerminalEdit,
            "to use a project in this folder" => CardKind.Folder,
            "a value for a stage" => CardKind.Stage,
            "a project's values" => CardKind.Values,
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

    // The requester's name, the words before "wants".
    private static string Requester(DrawnCard card) => CardHead().Match(card.Who).Groups["who"].Value;

    // The agent's name as its bridge gives it, the name it shows lower-cased and joined.
    private static string Client(DrawnCard card) => Requester(card).ToLowerInvariant().Replace(' ', '-');

    // The names the meta line sets in the monospace, as item, project or stage, by the words before each.
    private static string? NameAfter(DrawnCard card, string words) =>
        card.Meta is { } meta && card.MetaNames?.FirstOrDefault(name => meta.Contains(words + name, StringComparison.Ordinal)) is { } found ? found : null;

    private static string Project(DrawnCard card) =>
        NameAfter(card, "in project ") ?? NameAfter(card, "in ") ?? NameAfter(card, "of ") ?? (card.MetaNames is [.., var last] ? last : "keypaste-services");

    private static string? ItemOf(DrawnCard card) =>
        NameAfter(card, "from ") ?? (card.MetaNames is [var first, _, ..] && card.Meta!.StartsWith(first, StringComparison.Ordinal) ? first : null);

    [GeneratedRegex(@"^(?<first>\S+) and (?<more>\d+) more$")]
    private static partial Regex AndMore();

    // The variables a card's Variables fact names: the first by its name, and as many more as it counts, each named after it.
    private static List<string> Variables(DrawnCard card) =>
        (Fact(card, "Variables") ?? "DATABASE_URL") is var shown && AndMore().Match(shown) is { Success: true } more
            ? [more.Groups["first"].Value, .. Enumerable.Range(2, int.Parse(more.Groups["more"].Value, CultureInfo.InvariantCulture)).Select(index => $"VARIABLE_{index}")]
            : [shown.Split(' ')[0]];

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
        var identity = new RequesterIdentity(Requester(card), null);
        var reason = card.Why ?? string.Empty;
        var project = Project(card);

        switch (Kind(card))
        {
            case CardKind.Unlock:
                unlockClock = new ManualClock(AppClock.Start);
                return (UnlockCard(card, owned, unlockClock), null);

            case CardKind.Secret:
                {
                    var prompt = ApprovalPrompt.For(Client(card), new EntryName(project, ItemOf(card) ?? card.What!), card.What!, reason, Client(card)) with
                    {
                        Identity = identity,
                        OffersAlways = card.Answers?.Any(answer => answer.Text == "Always allow") == true,
                    };
                    var model = new ApprovalViewModel(prompt);
                    return (new ApprovalWindow(model), model);
                }

            case CardKind.Pick:
                {
                    var candidates = card.Options!.Select((option, index) => option.Text.Split(" › ") is [var group, var title]
                        ? new ItemCandidate { Name = new EntryName(group, title), Item = new string((char)('a' + index), 32), Title = title, Group = group, Username = string.Empty, Url = string.Empty }
                        : throw new UnseededException($"its choice \"{option.Text}\" isn't drawn as group › item")).ToList();
                    var prompt = ApprovalPrompt.For(Client(card), candidates[0].Name, card.What!, reason, Client(card)) with
                    {
                        Identity = identity,
                        OffersAlways = true,
                        Candidates = candidates,
                    };
                    var model = new ItemPickViewModel(prompt);
                    model.Picked = model.Rows[Math.Max(0, card.Options!.ToList().FindIndex(option => option.Selected))];
                    return (new ItemPickWindow(model), model);
                }

            case CardKind.Clash:
                {
                    // A row's quieter words are "ends <where its value ends> · <when its item changed>": the value is made to end there.
                    var options = card.Options!.Select((option, index) => (option.Small ?? string.Empty).Split(" \u00b7 ", 2) is [var ends, var changed] && ends.StartsWith("ends ", StringComparison.Ordinal)
                        ? new ClashOption(option.Text, string.Empty, changed, string.Empty, new RevealableValue("postgres://db.example.com" + ends[5..]), DateTimeOffset.UnixEpoch.AddDays(index))
                        : new ClashOption(option.Text, string.Empty, option.Small ?? string.Empty, string.Empty, new RevealableValue("drawn-" + index), DateTimeOffset.UnixEpoch.AddDays(index))).ToArray();
                    var prompt = ClashPrompt.For(ValueRequester.Agent, identity, project, "dev", card.What!, options, reason, string.Empty) with
                    {
                        Preselected = Math.Max(0, card.Options!.ToList().FindIndex(option => option.Selected)),
                    };
                    var model = new ClashPickerViewModel(prompt);
                    return (new ClashPickerWindow(model), model);
                }

            case CardKind.Linked:
                {
                    // Each drawn row is a name, then the item › field it comes from; the row that counts the rest isn't a field.
                    var fields = (card.Diff ?? []).Select(line => line.Text.Split(' ', 2)).Where(row => row is [var name, _] && name.All(character => char.IsUpper(character) || character == '_'))
                        .Select(row => (new EntryName(project, row[1].Split(" \u203A ")[0]), row[0])).ToList();
                    var model = new SetApprovalViewModel(SetPrompt.For(Client(card), Client(card), fields, reason) with { Identity = identity });
                    return (new SetApprovalWindow(model), model);
                }

            case CardKind.Run:
                {
                    var stage = NameAfter(card, "with ") ?? "dev";
                    var model = new RunApprovalViewModel(new RunPrompt
                    {
                        Client = Client(card),
                        Label = Client(card),
                        Identity = identity,
                        Reason = reason,
                        ReasonWasTruncated = false,
                        ReasonWasAltered = false,
                        Program = card.What!.Split(' ')[0],
                        Command = card.What!,
                        Directory = Fact(card, "Folder") ?? "~/code/" + project,
                        Project = project,
                        Profile = stage,
                        Variables = [.. Variables(card).Select(named => new RunPromptVariable(named, $"env/{project}/.env", named))],
                    });
                    return (new RunApprovalWindow(model), model);
                }

            case CardKind.Shell:
                {
                    var named = Variables(card);
                    var preview = new EnvPreview(project, named) { Sources = [.. named.Select(name => new EnvSource(name, new EntryName("env/" + project, ".env"), name))] };
                    var model = new ShellApprovalViewModel(ShellLoadPrompt.For(preview with { Profile = card.What?.Split(" · ") is [_, var stage] ? stage : "dev" }, Fact(card, "Folder") ?? "~/code/" + project, "zsh", "Terminal"));
                    return (new ShellApprovalWindow(model), model);
                }

            case CardKind.TerminalEdit:
                {
                    var model = new TerminalEditViewModel(new TerminalEditPrompt { Command = Fact(card, "Command") ?? "keypaste set", Item = card.What!, Changes = card.Diff?.Select(line => line.Text).ToList() ?? [] });
                    return (new TerminalEditWindow(model), model);
                }

            case CardKind.Folder:
                {
                    var prompt = FolderAllowPrompt.For(card.What!, project, "k7f3amnb", "dev", null, null) with { Identity = new RequesterIdentity(EnvReleasePrompt.RunnerName, "Terminal") };
                    var model = new FolderAllowViewModel(prompt);
                    return (new FolderAllowWindow(model), model);
                }

            case CardKind.Stage:
                {
                    // A terminal's run asks for a stage the variable has no value in; the drawn command is the run's, after its "--".
                    var command = (Fact(card, "Command") ?? "npm start").Replace("placeholder shape", string.Empty, StringComparison.Ordinal).Split(" -- ")[^1];
                    var stage = NameAfter(card, "for ") ?? throw new UnseededException("its card names no stage");
                    var asked = ValuePrompt.ForTerminal(ValueRequester.Run, new RequesterIdentity(EnvReleasePrompt.RunnerName, "Terminal"), project, stage, card.What!, command, "~/code/" + project);
                    var model = new StageReuseViewModel(StageReuseOffer.For(asked, "dev", project));
                    return (new StageReuseWindow(model), model);
                }

            case CardKind.Values:
                {
                    // Its lines are the command, a heading, the variables it can read, and its folder and stage.
                    if (card.Diff is not [_, _, var read, var place] || place.Text.Split(" \u00b7 ") is not [var folder, var stage])
                    {
                        throw new UnseededException("its card doesn't list the variables, the folder and the stage");
                    }

                    var named = read.Text.Split(' ');
                    var preview = new EnvPreview(project, named) { Profile = stage, Sources = [.. named.Select(name => new EnvSource(name, new EntryName("env/" + project, ".env"), name))] };
                    var model = new EnvApprovalViewModel(EnvReleasePrompt.For(preview, card.What!.Split(' '), folder) with { Identity = new RequesterIdentity(EnvReleasePrompt.RunnerName, "Terminal") });
                    return (new EnvApprovalWindow(model), model);
                }

            case CardKind.Supplied:
                {
                    var prompt = SuppliedValuePrompt.For(Client(card), Client(card), card.What!, project, "dev", reason, "drawn-" + card.What, [new SuppliedTarget(string.Empty, ItemOf(card) ?? project, project, Creates: true, Replaces: false)]) with { Identity = identity };
                    var model = new SuppliedValueViewModel(prompt);
                    return (new SuppliedValueWindow(model), model);
                }

            case CardKind.Missing:
                {
                    var prompt = ValuePrompt.ForAgent(Client(card), Client(card), project, "dev", card.What!, string.Empty, reason) with { Identity = identity };
#pragma warning disable CA2000 // The card's window disposes of the prompt's view model as it closes; DrawCardsSeeded disposes of it after.
                    var model = new ValuePromptViewModel(prompt, Keypaste.Desktop.Clipboard.NoClipboard.Instance, new ManualClock(AppClock.Start));
#pragma warning restore CA2000
                    return (new ValuePromptWindow(model), model);
                }

            default:
                throw new UnseededException(CardUnseeded(card) ?? "its card isn't one the seeder draws");
        }
    }
}
