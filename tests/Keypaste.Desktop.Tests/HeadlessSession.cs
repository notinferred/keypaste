using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Keypaste.Core.Tests;
using Keypaste.Desktop.Controls;
using Keypaste.Desktop.Platform;
using Keypaste.Desktop.Theme.Tokens;
using Keypaste.Desktop.Views.Shell;
using Xunit;

namespace Keypaste.Desktop.Tests;

/// <summary>The one headless Avalonia session this assembly is allowed to have.</summary>
/// <remarks>
/// <para>
/// <b>One per process, and that is not a style choice.</b> A second
/// <see cref="HeadlessUnitTestSession"/> throws <c>InvalidOperationException: A URI scheme name
/// 'avares' already has a registered custom parser</c> — Avalonia registers that parser globally
/// during setup and nothing unregisters it. Two test classes each starting their own session fail
/// in a way that reads like a threading bug rather than what it is, so every UI test in this
/// assembly goes through this one.
/// </para>
/// <para>
/// <b><c>Avalonia.Headless.XUnit</c> is deliberately not referenced.</b> It supplies an
/// <c>[AvaloniaFact]</c> attribute over this same mechanism, and a spike showed the session drives
/// xunit.v3 directly under this repository's Microsoft.Testing.Platform runner. One fewer package
/// on a repository that counts them (SECURITY.md law 9).
/// </para>
/// <para>
/// Most of this assembly's tests need none of this. <c>AppVaultSession</c> and the settings and
/// recent-vault stores name no Avalonia type, so they are ordinary facts against a
/// <see cref="TimeProvider"/> — which is faster, deterministic, and where the security assertions
/// live. This session is for the handful of claims that are only true of a real visual tree.
/// </para>
/// </remarks>
internal static class HeadlessSession
{
    [ThreadStatic]
    private static bool _isUIThread;

    internal static HeadlessUnitTestSession Instance { get; } =
        HeadlessUnitTestSession.StartNew(typeof(HeadlessSession));

    /// <summary>The app drawn by Skia, so a test can read what a frame actually shows.</summary>
    /// <remarks>
    /// Motion is held still and the unlock's cross-fade is off, as a drawn frame's clock does not finish them; a test of either turns it on.
    /// </remarks>
    public static AppBuilder BuildAvaloniaApp()
    {
        ReducedMotion.Pretended = true;
        Keypaste.Desktop.Views.Shell.MainWindow.CrossFadesUnlock = false;
        return AppBuilder.Configure(() => new App { KeyDerivation = CheapKeyDerivation.Policy })
            .UseSkia()
            .WithBundledFonts()
            .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false });
    }

    /// <summary>Runs <paramref name="body"/> on the session's UI thread.</summary>
    /// <remarks>
    /// Each dispatch gets the application afresh, so each starts on a dark system (<see cref="PlatformTheme"/>),
    /// as the app's screens were drawn before its theme followed the system; a test that needs light says so.
    /// </remarks>
    internal static Task On(Action body) =>
        Instance.Dispatch(
            () =>
            {
                _isUIThread = true;
                IsolatedHome.StartAfresh();
                using var windows = new MainWindows();
                PlatformTheme.Set(Avalonia.Platform.PlatformThemeVariant.Dark);
                Keypaste.Desktop.Platform.InterfaceZoom.Set(Core.Settings.WindowLayout.ActualSizePercent);

                try
                {
                    body();
                    AssertNothingLeftShown();
                }
                finally
                {
                    RevealedValue.HideShown();
                }
            },
            CancellationToken.None);

    /// <summary>Runs an asynchronous <paramref name="body"/> on the session's UI thread.</summary>
    /// <remarks>
    /// <para>
    /// <b>Without this overload an <c>async</c> lambda binds to <see cref="On(Action)"/> as
    /// <c>async void</c>.</b> The returned task then completes at the body's first <c>await</c>, so
    /// every assertion after it runs outside the lifetime xunit observes and a failure surfaces as
    /// an unobserved exception rather than a red test. Four tests in
    /// <c>MaskedInputAutomationTests</c> were written that way, two of them length-only differentials.
    /// </para>
    /// <para>
    /// <see cref="HeadlessUnitTestSession"/> offers <c>Dispatch(Action)</c>,
    /// <c>Dispatch&lt;T&gt;(Func&lt;T&gt;)</c> and <c>Dispatch&lt;T&gt;(Func&lt;Task&lt;T&gt;&gt;)</c>
    /// and no non-generic <c>Func&lt;Task&gt;</c>, which is why this returns a value nobody wants.
    /// </para>
    /// </remarks>
    internal static Task On(Func<Task> body) =>
        Instance.Dispatch(
            async () =>
            {
                ArgumentNullException.ThrowIfNull(body);
                _isUIThread = true;
                IsolatedHome.StartAfresh();
                using var windows = new MainWindows();
                PlatformTheme.Set(Avalonia.Platform.PlatformThemeVariant.Dark);
                Keypaste.Desktop.Platform.InterfaceZoom.Set(Core.Settings.WindowLayout.ActualSizePercent);

                try
                {
                    await body().ConfigureAwait(true);
                    AssertNothingLeftShown();
                }
                finally
                {
                    RevealedValue.HideShown();
                }

                return true;
            },
            CancellationToken.None);

    /// <summary>Fails a test that runs the window's queued work outside <see cref="On(Action)"/>: a job run on another thread is taken from the test it belongs to, and lost.</summary>
    internal static void AssertOnUIThread() =>
        Assert.True(_isUIThread, "only a test inside HeadlessSession.On can run the window's queued work");

    // A first-close prompt or a tray can keep a window and all its static event handlers alive across tests.
    private sealed class MainWindows : IDisposable
    {
        private readonly HashSet<MainWindow> _windows = [];
        private readonly IDisposable _created;
        private readonly IDisposable _closed;

        internal MainWindows()
        {
            // MainWindow builds its content and subscribes to zoom even when a test never shows it.
            _created = ContentControl.ContentProperty.Changed.AddClassHandler<MainWindow>((window, _) => _windows.Add(window));
            _closed = Window.WindowClosedEvent.AddClassHandler<MainWindow>((window, _) => _windows.Remove(window));
        }

        public void Dispose()
        {
            _created.Dispose();
            _closed.Dispose();

            // Release the headless platform window after the test, without asking the app to close a second time.
            foreach (var window in _windows)
            {
                window.PlatformImpl?.Dispose();
            }
        }
    }

    // RevealedValue.Shown is static and the session one, so what a test leaves there the next test finds.
    private static void AssertNothingLeftShown() =>
        Assert.True(RevealedValue.Shown is null, "the test ended with a value still shown");
}
