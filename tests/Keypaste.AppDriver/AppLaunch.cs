using System.Globalization;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Headless;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Keypaste.Core;
using Keypaste.Core.Home;
using Keypaste.Core.Install;
using Keypaste.Core.Linking;
using Keypaste.Core.Online;
using Keypaste.Core.Ownership;
using Keypaste.Core.Updates;
using Keypaste.Desktop;
using Keypaste.Desktop.Clipboard;
using Keypaste.Desktop.Notifications;
using Keypaste.Desktop.Preferences;
using Keypaste.Desktop.Theme.Tokens;
using Keypaste.Desktop.ViewModels.Items;
using Keypaste.Desktop.ViewModels.Shell;
using Keypaste.Desktop.ViewModels.Vaults;
using Keypaste.Desktop.Views.Cards;
using Keypaste.Desktop.Views.Shell;
using Keypaste.Desktop.Views.Vaults;

namespace Keypaste.AppDriver;

/// <summary>
/// Starts the app through <c>keypaste-app</c>'s own <c>Program.Run</c>, crash reports composed as its start composes them,
/// on a headless display in place of the platform's, so <c>SessionLifecycleTests</c> can count the app's
/// processes in a home and watch its window and <c>CrashReportTests</c> can crash it.
/// </summary>
/// <remarks>
/// <para>
/// A start that runs the app prints <c>running as process &lt;pid&gt; on &lt;endpoint&gt;</c>, then
/// <c>window shown</c> or <c>window hidden</c> for the main window as it is and each time that changes, and
/// <c>screen unlock</c> or <c>screen shell</c> for what the window holds and each time that
/// changes; it quits as the app quits once standard input closes, printing <c>shut down with exit code &lt;n&gt;</c>.
/// A start the running app took prints nothing.
/// While the app is locked, each agent's or terminal's request that joins Waiting to unlock prints <c>waiting row</c> with its
/// requester and what it asked; the line <c>press unlock</c> prints whether the asleep password field holds the keyboard and
/// presses the asleep screen's Unlock, by a click the display routes to the button.
/// </para>
/// <para>
/// The line <c>reports on</c> turns crash reports on and agrees to the terms, as Settings' switch and its Agree do, printing
/// <c>reports on</c>;
/// <c>unlock &lt;vault&gt;</c> types <c>KEYPASTE_DRIVER_PASSWORD</c> on the unlock screen and presses Unlock;
/// <c>unlock-card</c> does the same on the unlock card, whose form is its own.
/// <c>close window</c> closes the main window as the person would.
/// <c>copy &lt;title&gt;</c> copies that item's password from Items; <c>lock</c> locks; <c>crash &lt;text&gt;</c>
/// throws on the UI thread an exception whose message and inner exception's message hold the text; and
/// <c>unobserved &lt;text&gt;</c> drops a task that failed with that text and collects it, printing <c>collected</c>.
/// <c>online</c> prints <c>online crash-sender=running|stopped update-schedule=on|off updater=yes|no</c>, and <c>check now</c>
/// presses Settings' Check now, printing <c>checked</c>; <c>launch --online</c> gives the app Core's own updater and
/// the icon library, as the shipped program does, and starts only where <c>HTTPS_PROXY</c> names a listener on this computer.
/// Nothing in the shipped app can do the last two. <c>ping</c> prints <c>pong</c> from the UI thread at background
/// priority, so every line the work already queued there at normal priority prints comes first. The clipboard prints
/// <c>clipboard set</c> and <c>clipboard cleared</c> as the app writes and clears a secret on it.
/// </para>
/// </remarks>
internal static class AppLaunch
{
    private static readonly TimeSpan _armingWait = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan _screenWait = TimeSpan.FromSeconds(30);

    internal static int Run(string home, string[] args, bool online = false) =>
        Desktop.Program.Run(
            args,
            home,
            CliLinks.ForThisProcess(),
            claim =>
            {
                var preferences = new DesktopPreferences(Environment.GetEnvironmentVariable(KeypasteHome.EnvironmentVariable));
                int code;

                if (online && !(Uri.TryCreate(Environment.GetEnvironmentVariable("HTTPS_PROXY"), UriKind.Absolute, out var proxy) && proxy.IsLoopback))
                {
                    throw new DriverException("launch --online reaches the internet unless HTTPS_PROXY names a listener on this computer");
                }

                // Ended before the line, so a run marker the run removes is gone once the line says it shut down.
                using (var crashes = Desktop.Program.StartCrashReports(preferences))
                {
                    code = Headless(claim, preferences, crashes, online).StartWithClassicDesktopLifetime(args);
                }

                Console.Out.WriteLine(string.Create(CultureInfo.InvariantCulture, $"shut down with exit code {code}"));
                return code;
            },
            Console.Error,
            Desktop.Program.ReopenWait);

    private static AppBuilder Headless(AppClaim claim, DesktopPreferences preferences, CrashReporting crashes, bool online) =>
        AppBuilder.Configure(() => new Desktop.App
        {
            Claim = claim,
            Preferences = preferences,
            Crashes = crashes,
            UpdaterFor = online ? RealUpdater : null,
            SiteIconsFor = online ? Desktop.SiteIcons.FromLibrary : null,
            Notifications = new NoSystemNotifications(),
            Clipboards = window => new WatchedClipboard(new AvaloniaClipboard(window)),
        })
            .UseSkia()
            .WithBundledFonts()
            .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
            .AfterSetup(builder => Dispatcher.UIThread.Post(() =>
            {
                Watch((Desktop.App)builder.Instance!);

                if (online)
                {
                    // A headless window draws only when told, and an item's website is asked for once its row is laid out.
                    DispatcherTimer.Run(
                        () =>
                        {
                            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
                            return true;
                        },
                        TimeSpan.FromMilliseconds(50));
                }
            }));

    private static void Watch(Desktop.App app)
    {
        var window = app.Main ?? throw new DriverException("launch composed no main window");
        var root = window.FindControl<ContentControl>("Root") ?? throw new DriverException("the main window has no root");
        var lifetime = (IClassicDesktopStyleApplicationLifetime)app.ApplicationLifetime!;

        Console.Out.WriteLine(string.Create(
            CultureInfo.InvariantCulture,
            $"running as process {Environment.ProcessId} on {app.Claim?.Endpoint ?? "no endpoint"}"));
        Visibility(window);
        window.PropertyChanged += (_, e) =>
        {
            if (e.Property == Visual.IsVisibleProperty)
            {
                Visibility(window);
            }
        };

        Screen(root);
        root.PropertyChanged += (_, e) =>
        {
            if (e.Property == ContentControl.ContentProperty)
            {
                Screen(root);
            }
        };

        // The unlock card is a window of its own, so its opening is reported apart from the main window's visibility.
        Window.WindowOpenedEvent.AddClassHandler<UnlockCardWindow>((_, _) => Console.Out.WriteLine("card shown"));
        Window.WindowClosedEvent.AddClassHandler<UnlockCardWindow>((_, _) => Console.Out.WriteLine("card closed"));

        if (app.WaitingList is { } waiting)
        {
            waiting.Joined += (_, request) => Console.Out.WriteLine($"waiting row requester={request.Requester} asked={request.Asked}");
        }

        var input = new Thread(() =>
        {
            while (Console.In.ReadLine() is { } line)
            {
                switch (line.Split(' ', 2))
                {
                    case ["ping"]:
                        Dispatcher.UIThread.Invoke(() => Console.Out.WriteLine("pong"), DispatcherPriority.Background);
                        break;
                    case ["close", "window"]:
                        Dispatcher.UIThread.Invoke(() => window.Close());
                        break;
                    case ["press", "unlock"]:
                        Act(() => PressUnlockAsync(app));
                        break;
                    case ["online"]:
                        Dispatcher.UIThread.Invoke(() => Console.Out.WriteLine(Online(app)));
                        break;
                    case ["check", "now"]:
                        Act(() => app.Updates?.CheckNowCommand.ExecuteAsync(null) ?? throw new DriverException("launch made no updater"));
                        Console.Out.WriteLine("checked");
                        break;
                    case ["reports", "on"]:
                        Act(() => ReportsOnAsync(app));
                        break;
                    case ["unlock", var vault]:
                        Act(() => UnlockAsync(root, vault));
                        break;
                    case ["unlock-card"]:
                        Act(() => UnlockCardAsync(app, root));
                        break;
                    case ["copy", var title]:
                        Act(() => CopyAsync(root, title));
                        break;
                    case ["lock"]:
                        Act(() => LockAsync(root));
                        break;
                    case ["crash", var text]:
                        Console.Out.WriteLine("crashing");
                        Dispatcher.UIThread.Post(() => throw new InvalidOperationException(text, new IOException(text)));
                        break;
                    case ["unobserved", var text]:
                        DropFailedTask(text);
                        Collect();
                        Console.Out.WriteLine("collected");
                        break;
                    default:
                        Console.Error.WriteLine($"driver could not arrange the act: no act is called '{line}'");
                        break;
                }
            }

            Dispatcher.UIThread.Post(() => _ = lifetime.TryShutdown());
        })
        {
            IsBackground = true,
        };
        input.Start();
    }

    /// <summary>Core's own updater, over its own transport to dl.keypaste.com, as an installed AppImage's would be; only Update now, or a quit 48 hours after a check found a release, installs, and no test does either.</summary>
    private static CoreUpdater? RealUpdater(string home, InternetAccess internet)
    {
        if (!Infrastructure.SemanticVersion.TryParse(CoreInfo.Version, out var running) || Environment.ProcessPath is not { } program)
        {
            return null;
        }

#pragma warning disable CA2000 // The app's updates own the updater, which owns its transport, and dispose both at quit.
        var transport = UpdateClient.CreateTransport(internet);
        var client = new UpdateClient(transport, UpdateClient.Origin, running.ToString());
        return new CoreUpdater(new Updater(client, running, new UpdateTarget(UpdateKind.LinuxAppImage, RuntimeInformation.ProcessArchitecture, program), Path.Combine(home, Updater.StagingDirectoryName), new LinuxAppImageUpdate(new DetachedLauncher()), transport));
#pragma warning restore CA2000
    }

    /// <summary>Which of the app's own timed requests are running: the crash sender and the scheduled update check.</summary>
    private static string Online(Desktop.App app) => string.Create(
        CultureInfo.InvariantCulture,
        $"online crash-sender={(app.Crashes?.HasSender == true ? "running" : "stopped")} update-schedule={(app.Updates?.ChecksAutomatically == true ? "on" : "off")} updater={(app.Updates?.CanUpdateItself == true ? "yes" : "no")}");

    private static void Visibility(Window window) =>
        Console.Out.WriteLine(window.IsVisible ? "window shown" : "window hidden");

    private static void Screen(ContentControl root)
    {
        Console.Out.WriteLine(root.Content switch
        {
            UnlockView => "screen unlock",
            ShellView => "screen shell",
            _ => "screen none",
        });
    }

    // Not inlined, so nothing in the caller keeps the failed task reachable when the collector looks.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void DropFailedTask(string text)
    {
        var failed = Task.Run(new Action(() => throw new InvalidOperationException(text)));
        ((IAsyncResult)failed).AsyncWaitHandle.WaitOne();
    }

    // A failed task's exception is reported as unobserved from its finalizer, so collecting runs the runtime's hook.
    private static void Collect()
    {
        for (var i = 0; i < 3; i++)
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
        }
    }

    // Caught on the UI thread, since what escapes there is the app's crash, which only the crash line is to cause.
    private static void Act(Func<Task> act) =>
        Dispatcher.UIThread.InvokeAsync(async () =>
        {
            try
            {
                await act().ConfigureAwait(true);
            }
            catch (DriverException ex)
            {
                Console.Error.WriteLine($"driver could not arrange the act: {ex.Message}");
            }
        }).GetAwaiter().GetResult();

    private static Task PressUnlockAsync(Desktop.App app)
    {
        var window = app.Main ?? throw new DriverException("launch composed no main window");
        var wake = window.GetVisualDescendants().OfType<Button>().FirstOrDefault(button => button.Name == "Wake" && button.IsEffectivelyVisible)
            ?? throw new DriverException("the unlock screen is not asleep");
        Console.Out.WriteLine($"unlock asleep password-focused={window.GetVisualDescendants().OfType<Control>().Any(control => control.Name == "Password" && control.IsFocused)}");
        PromptScreen.Click(window, wake);
        return Task.CompletedTask;
    }

    private static Task ReportsOnAsync(Desktop.App app)
    {
        var crashes = app.Crashes ?? throw new DriverException("the app composed no crash reports");
        crashes.SetSending(true);
        Console.Out.WriteLine("reports on");
        return Task.CompletedTask;
    }

    private static async Task UnlockAsync(ContentControl root, string vault)
    {
        if (root.Content is not UnlockView { DataContext: UnlockViewModel unlock })
        {
            throw new DriverException("the unlock screen is not on screen");
        }

        if (!unlock.Offer(vault))
        {
            throw new DriverException($"the unlock screen did not take the vault: {unlock.Message}");
        }

        await TypeAndUnlockAsync(unlock, root).ConfigureAwait(true);
    }

    private static Task UnlockCardAsync(Desktop.App app, ContentControl root) =>
        app.UnlockCard is { DataContext: UnlockViewModel unlock }
            ? TypeAndUnlockAsync(unlock, root)
            : throw new DriverException("no unlock card is up");

    private static async Task TypeAndUnlockAsync(UnlockViewModel unlock, ContentControl root)
    {
        foreach (var c in Environment.GetEnvironmentVariable("KEYPASTE_DRIVER_PASSWORD") ?? string.Empty)
        {
            unlock.Type(c);
        }

        if (!unlock.UnlockCommand.CanExecute(null))
        {
            throw new DriverException("the Unlock button is disabled");
        }

        await unlock.UnlockCommand.ExecuteAsync(null).ConfigureAwait(true);
        await UntilAsync(() => root.Content is ShellView, "the shell never came up after Unlock").ConfigureAwait(true);
    }

    private static async Task CopyAsync(ContentControl root, string title)
    {
        var shell = Shell(root);
        var items = shell.Content as EntriesViewModel ?? throw new DriverException("Items is not the screen showing");
        items.Selected = items.Rows.FirstOrDefault(row => row.Title == title) ?? throw new DriverException($"Items lists no {title}");

        var detail = items.Detail ?? throw new DriverException($"{title}'s pane did not open");

        if (!detail.CopyPasswordCommand.CanExecute(null))
        {
            throw new DriverException($"{title}'s Copy password is disabled");
        }

        await detail.CopyPasswordCommand.ExecuteAsync(null).ConfigureAwait(true);
    }

    private static async Task LockAsync(ContentControl root)
    {
        await Shell(root).LockCommand.ExecuteAsync(null).ConfigureAwait(true);
        await UntilAsync(() => root.Content is UnlockView, "the unlock screen never came back after Lock").ConfigureAwait(true);
    }

    private static ShellViewModel Shell(ContentControl root) =>
        root.Content is ShellView { DataContext: ShellViewModel shell } ? shell : throw new DriverException("the shell is not on screen");

    private static async Task UntilAsync(Func<bool> done, string failure)
    {
        var by = DateTime.UtcNow + _screenWait;

        while (!done())
        {
            if (DateTime.UtcNow > by)
            {
                throw new DriverException(failure);
            }

            await Task.Delay(50).ConfigureAwait(true);
        }
    }

    /// <summary>The app's clipboard, saying when a secret lands on it and when it is cleared, and never what it holds.</summary>
    private sealed class WatchedClipboard(IAppClipboard inner) : IAppClipboard
    {
        public async Task<bool> TrySetSecretAsync(string secret)
        {
            var set = await inner.TrySetSecretAsync(secret).ConfigureAwait(true);

            if (set)
            {
                Console.Out.WriteLine("clipboard set");
            }

            return set;
        }

        public Task<bool> TrySetPlainAsync(string text) => inner.TrySetPlainAsync(text);

        public Task<bool?> IsStillOursAsync() => inner.IsStillOursAsync();

        public Task<PasteOutcome> TryPasteIntoAsync(SecretBuffer destination) => inner.TryPasteIntoAsync(destination);

        public Task<PasteOutcome> TryPasteLinesIntoAsync(SecretBuffer destination) => inner.TryPasteLinesIntoAsync(destination);

        public async Task<bool> TryClearAsync()
        {
            var cleared = await inner.TryClearAsync().ConfigureAwait(true);

            if (cleared)
            {
                Console.Out.WriteLine("clipboard cleared");
            }

            return cleared;
        }
    }
}
