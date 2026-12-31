using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Keypaste.Core.Approval;
using Keypaste.Desktop.Prompts;
using Keypaste.Desktop.Theme.Tokens;
using Keypaste.Desktop.ViewModels.Cards;
using Keypaste.Desktop.Views.Cards;

namespace Keypaste.AppDriver;

/// <summary>
/// The app's own prompt window on a headless display drawn by Skia, answered as a person answers it:
/// by a click the display routes to a button through hit-testing, or by closing the window.
/// </summary>
/// <remarks>
/// What it prints is read from the drawn window's text, never from the view model behind it, so a
/// gate reading these lines sees what the window shows.
/// </remarks>
internal sealed class PromptScreen : IDisposable
{
    private static readonly TimeSpan _armingWait = TimeSpan.FromSeconds(10);

    // One per process, never disposed: Avalonia 12.1's StartNew can return a session whose Dispose throws.
    private static readonly HeadlessUnitTestSession _display = HeadlessUnitTestSession.StartNew(typeof(PromptScreen));

    private readonly TaskCompletionSource _closing = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly Task _running;
    private Window? _open;

    // The display runs its dispatcher only inside a dispatch, so one stays open for the screen's
    // life: that is the main loop the app's own posts, from the threads a request arrives on, run in.
    // Waits for it, since a request has no UI thread to reach until then, and a failed setup would otherwise go unseen.
    internal PromptScreen()
    {
        var setUp = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        _running = _display.Dispatch(
            async () =>
            {
                setUp.SetResult();
                await _closing.Task.ConfigureAwait(true);
                return true;
            },
            CancellationToken.None);

        if (Task.WaitAny(setUp.Task, _running) == 1)
        {
            _running.GetAwaiter().GetResult();
        }
    }

    /// <summary>The display: the app, drawn by Skia with its own font, as the app's tests draw it.</summary>
    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<Desktop.App>()
            .UseSkia()
            .WithBundledFonts()
            .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false });

    /// <summary>Writes an exception the app would report as a crash to standard error, where a test's failure can quote it.</summary>
    // Touches none of this type's static fields, so a hold that reports with it never starts this screen's display.
    internal static void Unexpected(Exception exception, string site) =>
        Console.Error.WriteLine($"unexpected at {site}: {exception}");

    /// <summary>The prompt on screen that each unlock's channel shows on and the hold's authority brings forward, as launch shares one.</summary>
    internal SharedPromptScreen Shared { get; } = new(TimeProvider.System);

    /// <summary>The channel launch composes for each unlock, watched by this screen.</summary>
    internal IApprovalChannel Open()
    {
        var channel = new WindowApprovalChannel(TimeProvider.System, ApprovalLimits.Default.Window, Unexpected, screen: Shared);
        channel.Shown += OnShown;
        return channel;
    }

    /// <summary>
    /// Answers the prompt on screen: <c>once</c>, <c>always</c> (Always allow, then what it starts with),
    /// <c>allow</c> (a change's confirmation, or a fill's Fill), <c>yes</c> or <c>no</c> (whether a tool is still the person's), <c>deny</c> or <c>close</c>.
    /// </summary>
    internal Task AnswerAsync(string answer) =>
        Dispatcher.UIThread.InvokeAsync(
            async () =>
            {
                var window = _open ?? throw new DriverException("no prompt is on screen");

                switch (answer)
                {
                    case "once" or "allow":
                        await AllowAsync(window, answer == "once" ? "AllowOnce" : "Allow").ConfigureAwait(true);
                        break;

                    case "always":
                        await AllowAsync(window, "Always").ConfigureAwait(true);
                        await AllowAsync(window, "Keep").ConfigureAwait(true);
                        break;

                    case "yes" or "no":
                        await AllowAsync(window, answer == "yes" ? "Yes" : "No").ConfigureAwait(true);
                        break;

                    case "deny":
                        Click(window, Button(window, "Deny"));
                        break;

                    default:
                        window.Close();
                        break;
                }
            });

    // An allow can be clicked once the prompt has been in front a moment, and a picker's once an item is picked.
    private static async Task AllowAsync(Window window, string name)
    {
        var allow = Button(window, name);
        var armedBy = DateTime.UtcNow + _armingWait;

        while (!allow.IsEffectivelyEnabled || window is PromptWindow { HasBeenInFront: false })
        {
            if (DateTime.UtcNow > armedBy)
            {
                throw new DriverException($"{name} never became pressable");
            }

            await Task.Delay(50).ConfigureAwait(true);
        }

        Click(window, allow);
    }

    /// <summary>Types <paramref name="typed"/> into the card on screen one keystroke at a time, as its masked field forwards them.</summary>
    internal Task TypeAsync(string typed) =>
        Dispatcher.UIThread.InvokeAsync(() =>
        {
            var value = (_open?.DataContext as AgentCardViewModel)?.Value ?? throw new DriverException("no card that takes a value is on screen");

            foreach (var key in typed)
            {
                value.Type(key);
            }

            Console.Out.WriteLine($"typed {value.MaskedLength}");
        }).GetTask();

    /// <summary>Saves the prompt on screen as a PNG at <paramref name="path"/>, drawn as the window shows it once its transitions end.</summary>
    internal Task SaveFrameAsync(string path) =>
        Dispatcher.UIThread.InvokeAsync(() =>
        {
            var window = _open ?? throw new DriverException("no prompt is on screen");

            // Enough render ticks for every 120-200ms transition to finish, so no frame is mid-fade.
            AvaloniaHeadlessPlatform.ForceRenderTimerTick(30);
            using var frame = window.CaptureRenderedFrame() ?? throw new DriverException("the prompt drew no frame");
            frame.Save(path, PngBitmapEncoderOptions.Default);
            Console.Out.WriteLine($"frame {path}");
        }).GetTask();

    /// <summary>
    /// Waits until the prompt on screen is armed, then presses Show the prompt on Agents through
    /// <paramref name="press"/> on this display's thread, and says whether the prompt is then armed for keys and which
    /// of its buttons holds focus: <c>prompt raised armed=false focus=none</c> is what a bring-forward must do.
    /// </summary>
    internal Task<string> RaiseAsync(Action press) =>
        Dispatcher.UIThread.InvokeAsync(
            async () =>
            {
                var window = _open ?? throw new DriverException("no prompt is on screen");
                var prompt = window.DataContext as PromptViewModel ?? throw new DriverException("the window on screen is not a prompt");
                var armedBy = DateTime.UtcNow + _armingWait;

                while (!prompt.IsArmed)
                {
                    if (DateTime.UtcNow > armedBy)
                    {
                        throw new DriverException("the prompt never armed");
                    }

                    await Task.Delay(50).ConfigureAwait(true);
                }

                press();
                Dispatcher.UIThread.RunJobs();
                var focus = new[] { "Deny", "AllowOnce", "Always", "Allow" }.FirstOrDefault(name => window.FindControl<Button>(name)?.IsFocused == true)
                    ?? (window.FocusManager?.GetFocusedElement() is null or Window ? "none" : "elsewhere");
                return $"prompt raised armed={(prompt.IsArmed ? "true" : "false")} focus={focus}";
            });

    private void OnShown(object? sender, Window window)
    {
        window.CaptureRenderedFrame();
        _open = window;

        Console.Out.WriteLine(window switch
        {
            AgentCardWindow =>
                $"agent-card client={((window.DataContext as AgentCardViewModel)?.RequesterAgent)} question={Text(window, "Question")} " +
                $"says={Line(window, "FirstLine")}; {Line(window, "SecondLine")} always={window.FindControl<Button>("Always")?.IsEffectivelyVisible == true} " +
                $"maker={(window.DataContext as AgentCardViewModel)?.Maker} reason={Line(window, "ReasonText")}",
            ToolQuestionWindow =>
                $"tool-question title={Text(window, "Question")} about={Text(window, "About")} yes={Text(window, "YesWords")}",
            TerminalEditWindow =>
                $"edit-prompt command={Text(window, "CommandText")} title={Text(window, "TitleText")} " +
                $"warning={Text(window, "WarningText")} changes={string.Join("; ", Changes(window))}",
            PairingWindow =>
                $"pair-prompt identity={Text(window, "IdentityText")} code={Text(window, "CodeText")} name={window.FindControl<TextBox>("NameBox")?.Text}",
            FrameTrustWindow =>
                $"frame-prompt pairing={Text(window, "PairingText")} top={Text(window, "TopText")} frame={Text(window, "FrameText")}",
            _ => $"prompt {window.GetType().Name}",
        });

        var kind = window switch
        {
            TerminalEditWindow => "edit-prompt",
            PairingWindow => "pair-prompt",
            FrameTrustWindow => "frame-prompt",
            AgentCardWindow => "agent-card",
            ToolQuestionWindow => "tool-question",
            _ => "prompt",
        };

        // A terminal's or a browser's card whose asker gave up or whose time ran out stays up saying so until the person dismisses it.
        if (window.DataContext is PromptViewModel prompt)
        {
            prompt.PropertyChanged += (_, changed) =>
            {
                if (changed.PropertyName == nameof(PromptViewModel.IsExpired) && prompt.IsExpired)
                {
                    Console.Out.WriteLine($"{kind} expired text={Footed(window, "ExpiredText")}");
                }
            };
        }

        window.Closed += (_, _) =>
        {
            if (ReferenceEquals(_open, window))
            {
                _open = null;
            }

            Console.Out.WriteLine($"{kind} withdrawn");
        };
    }

    private static string? Text(Window window, string name) => window.FindControl<TextBlock>(name)?.Text;

    // A line of an agent's card is made of runs, and one its request doesn't need is not shown.
    private static string? Line(Window window, string name) =>
        window.FindControl<TextBlock>(name) is { IsEffectivelyVisible: true } block ? block.Inlines is { Count: > 0 } runs ? runs.Text : block.Text : null;

    // The card's foot is a control of its own, whose names the window's name scope does not hold.
    private static string? Footed(Window window, string name) =>
        window.GetVisualDescendants().OfType<TextBlock>().FirstOrDefault(block => block.Name == name)?.Text;

    private static IEnumerable<string?> Changes(Window window) =>
        window.FindControl<ItemsControl>("ChangesList")?.GetVisualDescendants().OfType<TextBlock>()
            .Where(block => block.Classes.Contains("change")).Select(block => block.Text) ?? [];

    private static Button Button(Window window, string name) =>
        window.FindControl<Button>(name) ?? throw new DriverException($"the prompt has no {name} button");

    // Touches none of this type's static fields, so a launch that presses with it never starts this screen's display.
    internal static void Click(Window window, Button button)
    {
        window.CaptureRenderedFrame();

        var centre = button.TranslatePoint(new Point(button.Bounds.Width / 2, button.Bounds.Height / 2), window)
            ?? throw new DriverException("the button is not in the prompt window");

        window.MouseDown(centre, MouseButton.Left);
        window.MouseUp(centre, MouseButton.Left);
        Dispatcher.UIThread.RunJobs();
    }

    public void Dispose()
    {
        _closing.TrySetResult();
        _running.Wait(TimeSpan.FromSeconds(5));
    }
}
