using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Keypaste.Core;
using Keypaste.Core.Approval;
using Keypaste.Core.Ownership;
using Keypaste.Core.Tests;
using Keypaste.Desktop.Clipboard;
using Keypaste.Desktop.Navigation;
using Keypaste.Desktop.Platform;
using Keypaste.Desktop.Preferences;
using Keypaste.Desktop.Prompts;
using Keypaste.Desktop.Session;
using Keypaste.Desktop.ViewModels.Agents;
using Keypaste.Desktop.ViewModels.Shell;
using Keypaste.Desktop.Views.Agents;
using Keypaste.Desktop.Views.Cards;
using Keypaste.Messages.Ipc;

namespace Keypaste.AppDriver;

/// <summary>
/// The app's Agents screen, cards, waiting list and saved notices on a headless display, composed as launch composes them but on a clock the
/// test moves, with a person's clicks and keystrokes as lines of standard input.
/// </summary>
/// <remarks>
/// Each line is answered by exactly one: a JSON string of what is drawn, one line of text for each block, or <c>refused</c> and why. What is
/// answered comes from the drawn windows, never from the view models behind them.
/// </remarks>
internal sealed class AgentDesk : IDisposable
{
    private static readonly TimeSpan _wait = TimeSpan.FromSeconds(20);
    private static readonly TimeSpan _poll = TimeSpan.FromMilliseconds(25);

    // What a card needs to be ready for a press, well inside its own window.
    private static readonly TimeSpan _arming = TimeSpan.FromSeconds(2);

    private readonly PromptScreen _display = new();
    private readonly ManualClock _clock = new(DateTimeOffset.UtcNow);
    private readonly string _home;
    private readonly string _vault;
    private readonly string _password = Environment.GetEnvironmentVariable("KEYPASTE_DRIVER_PASSWORD") ?? string.Empty;
    private readonly DesktopPreferences _preferences;
    private readonly PromptTurns _turns = new();
    private readonly SharedPromptScreen _prompts;
    private readonly SaveNotices _saves;
    private readonly UnansweredRequests _unanswered;
    private readonly OpenVaults _vaults;
    private ShellViewModel? _shell;
    private Window? _window;

    private AgentDesk(string home, string vault)
    {
        (_home, _vault, _preferences) = (home, vault, new DesktopPreferences(home));
        _prompts = new SharedPromptScreen(_clock, _turns) { LeavesKeyboard = () => false };
        _saves = new SaveNotices(_clock, _prompts, () => { });
        _unanswered = new UnansweredRequests { BringForward = () => _ = _prompts.BringForward() };
        var waiting = new WaitingToUnlock(_clock, places: _turns);

#pragma warning disable CA2000 // The open vaults own the session, and the authority each composes owns its session.
        _vaults = new OpenVaults(
            NewSession(),
            NewSession,
            (vaults, session) => new AppAuthority(
                session,
                Environment.GetEnvironmentVariable(ApproverEndpoint.EnvironmentVariable),
                () => new WindowApprovalChannel(
                    _clock,
                    ApprovalLimits.Default.Window,
                    PromptScreen.Unexpected,
                    null,
                    () => NoClipboard.Instance,
                    _prompts,
                    () => OpenVaults.NameShown(session)),
                AppAuthority.RequestLock(session, UiThread.Post),
                PromptScreen.Unexpected,
                vaults.Turns,
                _prompts,
                () => vaults.KeysBesides(session),
                vaults.Pairings,
                line: waiting,
                unanswered: _unanswered,
                saveEnded: _saves.Tell),
            _preferences,
            _turns);
#pragma warning restore CA2000
    }

    private AppVaultSession NewSession() => new(KeyDerivationPolicy.Production, _clock, AppVaultSession.MaximumIdleTimeout, _home);

    /// <summary>Unlocks <paramref name="vault"/>, shows Agents and answers each line of standard input until it closes.</summary>
    internal static async Task<int> RunAsync(string home, string vault)
    {
        using var desk = new AgentDesk(home, vault);

        Say(await desk.UnlockAsync().ConfigureAwait(false));

        while (await Console.In.ReadLineAsync().ConfigureAwait(false) is { } line)
        {
            var (command, rest) = line.Split(' ', 2) is [var first, var second] ? (first, second) : (line, string.Empty);

            try
            {
                Say(await desk.DoAsync(command, rest).ConfigureAwait(false));
            }
            catch (DriverException ex)
            {
                Say($"refused {ex.Message}");
            }
        }

        return 0;
    }

    private async Task<string> DoAsync(string command, string rest)
    {
        switch (command)
        {
            case "clock":
                await PassAsync(TimeSpan.FromSeconds(int.Parse(rest, System.Globalization.CultureInfo.InvariantCulture))).ConfigureAwait(false);
                return "moved";

            case "card":
                return await OnAsync(() => Drawn(_prompts.Showing?.Window)).ConfigureAwait(false);

            case "saved":
                return await OnAsync(() => Drawn(_saves.Shown)).ConfigureAwait(false);

            case "agents":
                return await OnAsync(() => string.Join('\n', Shown<ListBoxItem>(Agents).Where(row => IsIn(row, "AgentRows")).Select(RowText))).ConfigureAwait(false);

            case "waiting":
                return await OnAsync(() => string.Join('\n', Waiting().Select(RowText))).ConfigureAwait(false);

            case "open":
                return await OnAsync(() =>
                {
                    PromptScreen.Click(Agents, Waiting().FirstOrDefault(row => RowText(row).Contains(rest, StringComparison.Ordinal)) ?? throw new DriverException($"nothing that waits says '{rest}'"));
                    return "opened";
                }).ConfigureAwait(false);

            case "type":
                return await TypeAsync(rest).ConfigureAwait(false);

            case "pick":
                return await OnAsync(() =>
                {
                    var card = Card;
                    Click(card, Shown<ListBoxItem>(card).ElementAtOrDefault(int.Parse(rest, System.Globalization.CultureInfo.InvariantCulture) - 1) ?? throw new DriverException($"the card offers no option {rest}"));
                    return Drawn(card);
                }).ConfigureAwait(false);

            case "once":
                return await PressOnCardAsync("AllowOnce").ConfigureAwait(false);

            case "deny":
                return await PressOnCardAsync("Deny").ConfigureAwait(false);

            case "connect":
                return await ConnectAsync(rest).ConfigureAwait(false);

            case "set":
                return await SetAsync(rest).ConfigureAwait(false);

            case "disconnect":
                return await DisconnectAsync(rest).ConfigureAwait(false);

            case "lock":
                await _vaults.LockAllAsync(VaultLockReason.Manual).ConfigureAwait(false);
                await OnAsync(() =>
                {
                    // As the app's own lock leaves nothing of the unlock on screen.
                    _turns.DismissHeld();
                    _saves.Lock();
                    CloseAgents();
                    return string.Empty;
                }).ConfigureAwait(false);
                return "locked";

            case "unlock":
                return await UnlockAsync().ConfigureAwait(false);

            default:
                throw new DriverException($"there is no '{command}'");
        }
    }

    private Window Agents => _window ?? throw new DriverException("the vault is locked");

    private PromptWindow Card => _prompts.Showing?.Window ?? throw new DriverException("no card is on screen");

    private async Task<string> UnlockAsync()
    {
        var session = _vaults.InView.Session;
        var outcome = await Task.Run(() => session.TryUnlock(_vault, _password, asksBeforeUpgrade: false)).ConfigureAwait(false);

        if (outcome != UnlockOutcome.Opened)
        {
            throw new DriverException($"the vault didn't open: {outcome}");
        }

        Core.Settings.LocalAccount.Hold(_home, _vault);
        await OnAsync(() =>
        {
            _shell = new ShellViewModel(session, _home, _vaults.InView.Authority, NoClipboard.Instance, _clock, UiThread.Post, _preferences)
            {
                Tools = ClientConnector.ForThisProcess,
                Vaults = _vaults,
                Unanswered = _unanswered,
            };
            _shell.Current = Destinations.Of(DestinationKind.AgentActivity);
            _window = new Window { Width = 1100, Height = 800, Content = new AgentsView { DataContext = _shell.Content } };
            _window.Show();
            return string.Empty;
        }).ConfigureAwait(false);
        await _shell!.LookingForTools.ConfigureAwait(false);

        return _vaults.InView.Authority.Status is AuthorityStatus.Serving ? "serving" : throw new DriverException($"the vault isn't served: {_vaults.InView.Authority.Status}");
    }

    private void CloseAgents()
    {
        _window?.Close();
        _shell?.Dispose();
        (_window, _shell) = (null, null);
    }

    // A second at a time, with what each made due drawn before the next, as time passes for the app.
    private async Task PassAsync(TimeSpan time)
    {
        for (var left = time; left > TimeSpan.Zero; left -= TimeSpan.FromSeconds(1))
        {
            _clock.Advance(left < TimeSpan.FromSeconds(1) ? left : TimeSpan.FromSeconds(1));
            await OnAsync(static () => string.Empty).ConfigureAwait(false);
        }
    }

    /// <summary>Types into the card's field through the display, as the keyboard reaches the window with focus.</summary>
    private Task<string> TypeAsync(string typed) => OnAsync(() =>
    {
        var card = Card;
        var field = card.GetVisualDescendants().OfType<Control>().FirstOrDefault(control => control is { Name: "ValueInput", IsEffectivelyVisible: true }) ?? throw new DriverException("the card takes no value");

        // A second click on it would select what is typed, as a double click does.
        if (!field.IsKeyboardFocusWithin)
        {
            Click(card, field);
        }

        foreach (var key in typed)
        {
            card.KeyTextInput(key.ToString());
        }

        return Drawn(card);
    });

    /// <summary>Presses one of the card's buttons once the card takes a press, moving the clock only as far as arming needs, and answers what the card said as it was pressed.</summary>
    private async Task<string> PressOnCardAsync(string name)
    {
        var moved = TimeSpan.Zero;

        return await WhenReadyAsync(
            () =>
            {
                var card = Card;

                // One in front already would be made to arm again.
                if (!card.IsActive)
                {
                    card.Activate();
                }

                var button = Button(card, name);

                if (!button.IsEffectivelyEnabled || (name != "Deny" && !card.HasBeenInFront))
                {
                    return null;
                }

                var said = Drawn(card);
                PromptScreen.Click(card, button);
                return said;
            },
            () =>
            {
                if (moved < _arming)
                {
                    moved += TimeSpan.FromMilliseconds(250);
                    _clock.Advance(TimeSpan.FromMilliseconds(250));
                }
            },
            $"{name} never became pressable").ConfigureAwait(false);
    }

    /// <summary>Connects an AI tool through Agents: the button, the tool's tile, what connecting changes, and the button that does it.</summary>
    private async Task<string> ConnectAsync(string tool)
    {
        await _shell!.LookingForTools.ConfigureAwait(false);
        await OnAsync(() =>
        {
            PromptScreen.Click(Agents, Shown<Button>(Agents).FirstOrDefault(button => button.Name is "ConnectFromEmpty") ?? Button(Agents, "AddAnAgent"));
            Click(Agents, Shown<RadioButton>(Agents).FirstOrDefault(tile => RowText(tile).Contains(tool, StringComparison.Ordinal)) ?? throw new DriverException($"no tile says '{tool}'"));
            PromptScreen.Click(Agents, Button(Agents, "Continue"));
            return string.Empty;
        }).ConfigureAwait(false);

        return await PressOnSheetAsync("Connect", "ConnectTitle").ConfigureAwait(false);
    }

    /// <summary>Chooses an answer on a row of the one agent's Access page, each named as the page names it.</summary>
    private async Task<string> SetAsync(string change)
    {
        var (name, answer) = change.Split('=') is [var first, var second] ? (first, second) : throw new DriverException("set takes a row and its answer");
        var screen = (AgentsViewModel)_shell!.Content!;
        await OnAsync(() =>
        {
            screen.OpenAgent(screen.Agents.Single().Agent.Name);
            screen.Page!.Tabs.Chosen = AgentTab.Access;
            return string.Empty;
        }).ConfigureAwait(false);

        var said = await WhenReadyAsync(
            () =>
            {
                var access = screen.Page!.Access;

                // An environment's row shows once its project's is open.
                foreach (var closed in access.Projects.Where(each => each is { Turns: true, IsOpen: false } && name.StartsWith($"{each.FullName} ", StringComparison.Ordinal)).ToList())
                {
                    closed.TurnCommand.Execute(null);
                }

                // An answer it can't be given yet has no command.
                if (access.Everything.Concat(access.Projects).FirstOrDefault(each => each.FullName == name) is not { } row
                    || row.Choices.Single(each => each.Label == answer).Command is not { } choose)
                {
                    return null;
                }

                choose.Execute(null);
                return row.Spoken;
            },
            () => { },
            $"the agent's page doesn't offer {answer} for {name}").ConfigureAwait(false);

        return said;
    }

    private async Task<string> DisconnectAsync(string agent)
    {
        await OnAsync(() =>
        {
            Click(Agents, Shown<ListBoxItem>(Agents).FirstOrDefault(row => IsIn(row, "AgentRows") && RowText(row).Contains(agent, StringComparison.Ordinal)) ?? throw new DriverException($"Agents lists no {agent}"));
            return string.Empty;
        }).ConfigureAwait(false);
        await PressOnSheetAsync("Disconnect", null).ConfigureAwait(false);
        return await PressOnSheetAsync("Remove", "DisconnectTitle").ConfigureAwait(false);
    }

    // Presses a button once it can be, then waits until the sheet titled so has gone; answers what the window said as it was pressed.
    private async Task<string> PressOnSheetAsync(string name, string? sheet)
    {
        var said = await WhenReadyAsync(
            () =>
            {
                if (Shown<Button>(Agents).FirstOrDefault(button => button.Name == name) is not { IsEffectivelyEnabled: true } button)
                {
                    return null;
                }

                var drawn = Drawn(Agents);
                PromptScreen.Click(Agents, button);
                return drawn;
            },
            () => { },
            $"{name} never became pressable").ConfigureAwait(false);

        if (sheet is not null)
        {
            await WhenReadyAsync(() => Shown<TextBlock>(Agents).Any(block => block.Name == sheet) ? null : "closed", () => { }, $"the sheet stayed after {name}").ConfigureAwait(false);
        }

        return said;
    }

    private async Task<string> WhenReadyAsync(Func<string?> act, Action meanwhile, string otherwise)
    {
        var by = DateTime.UtcNow + _wait;

        while (true)
        {
            if (await OnAsync(act).ConfigureAwait(false) is { } said)
            {
                return said;
            }

            if (DateTime.UtcNow > by)
            {
                throw new DriverException($"{otherwise}; the windows say: {await OnAsync(() => Drawn(_prompts.Showing?.Window) + " / " + Drawn(_window)).ConfigureAwait(false)}");
            }

            meanwhile();
            await Task.Delay(_poll).ConfigureAwait(false);
        }
    }

    private static async Task<T> OnAsync<T>(Func<T> act) => await Dispatcher.UIThread.InvokeAsync(
        () =>
        {
            Dispatcher.UIThread.RunJobs();
            var done = act();
            Dispatcher.UIThread.RunJobs();
            return done;
        });

    private IEnumerable<Button> Waiting() => Shown<Button>(Agents).Where(button => button.Name == "WaitingRequest");

    private static bool IsIn(Visual row, string list) => row.GetVisualAncestors().OfType<Control>().Any(control => control.Name == list);

    private static IEnumerable<T> Shown<T>(Window window)
        where T : Control
    {
        window.CaptureRenderedFrame();
        return window.GetVisualDescendants().OfType<T>().Where(control => control.IsEffectivelyVisible);
    }

    private static Button Button(Window window, string name) =>
        Shown<Button>(window).FirstOrDefault(button => button.Name == name) ?? throw new DriverException($"the window shows no {name} button");

    private static void Click(Window window, Control control)
    {
        var centre = control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), window) ?? throw new DriverException("the control is not in the window");
        window.MouseDown(centre, MouseButton.Left);
        window.MouseUp(centre, MouseButton.Left);
        Dispatcher.UIThread.RunJobs();
    }

    /// <summary>Every text a window shows, in the order it is laid out, without what only a screen reader hears.</summary>
    private static string Drawn(Window? window) =>
        window is null ? string.Empty : string.Join('\n', Shown<TextBlock>(window).Where(block => !block.Classes.Contains("live")).Select(TextOf).Where(text => text.Length > 0));

    private static string RowText(Control row) =>
        string.Join(' ', row.GetVisualDescendants().OfType<TextBlock>().Where(block => block.IsEffectivelyVisible).Select(TextOf).Where(text => text.Length > 0));

    // What only keeps words on one line, a hard space or a joiner after a hyphen, is not read.
    private static string TextOf(TextBlock block) => ((block.Inlines is { Count: > 0 } runs ? runs.Text : block.Text) ?? string.Empty).Replace('\u00A0', ' ').Replace("\u2060", string.Empty, StringComparison.Ordinal);

    // Escaped to ASCII, so no console encoding changes what the test reads.
    private static void Say(string said) => Console.Out.WriteLine($"\"{JsonEncodedText.Encode(said)}\"");

    public void Dispose()
    {
        OnAsync(() =>
        {
            CloseAgents();
            return string.Empty;
        }).GetAwaiter().GetResult();
        _vaults.Dispose();
        _display.Dispose();
    }
}
