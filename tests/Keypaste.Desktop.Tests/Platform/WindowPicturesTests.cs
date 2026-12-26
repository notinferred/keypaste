using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Media;
using Avalonia.Platform.Surfaces;
using Avalonia.Rendering.SceneGraph;
using Avalonia.VisualTree;
using Keypaste.Core.Tests;
using Keypaste.Desktop.Controls;
using Keypaste.Desktop.Platform;
using Keypaste.Desktop.Presentation;
using Keypaste.Desktop.Session;
using Keypaste.Desktop.Tests.Rendering;
using Keypaste.Desktop.ViewModels.Vaults;
using Keypaste.Desktop.Views.Cards;
using Xunit;

namespace Keypaste.Desktop.Tests.Platform;

/// <summary>Every window that shows is followed, and a minimized one asks for the icon exactly when its last picture could hold a value or its vault locked.</summary>
[Trait("Level", "UI")]
public sealed class WindowPicturesTests
{
    [Fact]
    public Task A_value_the_loss_of_focus_hid_just_before_still_asks_for_the_icon() => Followed((window, value, icons, clock, _) =>
    {
        value.BeginReveal();
        WindowInput.Deactivate(window);
        Assert.False(value.IsRevealed);

        Turn(window, WindowState.Minimized);

        Assert.Equal([true], icons);
    });

    [Fact]
    public Task A_value_hidden_well_before_does_not() => Followed((window, value, icons, clock, _) =>
    {
        value.BeginReveal();
        WindowInput.Deactivate(window);
        clock.Advance(TimeSpan.FromSeconds(2));

        Turn(window, WindowState.Minimized);

        Assert.Empty(icons);
    });

    [Fact]
    public Task A_lock_asks_for_the_icon_once_for_a_minimized_window_and_gives_the_picture_back_after_it_returns() => Followed((window, value, icons, clock, pictures) =>
    {
        Turn(window, WindowState.Minimized);
        Assert.Empty(icons);

        pictures.VaultLocked();
        pictures.VaultLocked();
        Draw();
        Assert.Equal([true], icons);

        Turn(window, WindowState.Normal);
        Assert.Equal([true], icons);
        Draw();
        Assert.Equal([true, false], icons);
    });

    [Fact]
    public Task A_window_minimized_right_after_a_lock_asks_for_the_icon() => Followed((window, value, icons, clock, pictures) =>
    {
        pictures.VaultLocked();

        Turn(window, WindowState.Minimized);

        Assert.Equal([true], icons);
    });

    [Fact]
    public Task A_window_that_returns_before_its_picture_is_replaced_goes_on_drawing() => Followed((window, value, icons, clock, pictures) =>
    {
        window.Hide();
        window.Show();
        Draw();

        value.BeginReveal();
        var before = Picture(window);
        Draw();

        Assert.NotEqual(before, Picture(window));
    });

    [Fact]
    public Task A_closed_window_is_let_go_and_a_lock_leaves_it_alone() => Followed((window, value, icons, clock, pictures) =>
    {
        window.Close();

        pictures.VaultLocked();
        Draw();

        Assert.Empty(icons);
    });

    [Fact]
    public Task A_hidden_window_is_covered_until_it_has_drawn_again_on_the_screen() => Covered((window, cover, clock) =>
    {
        window.Hide();
        Assert.True(cover.IsOn);
        Draw();
        Assert.True(cover.IsOn);

        window.Show();
        WindowInput.Drain();
        Assert.True(cover.IsOn);

        Draw();
        Assert.False(cover.IsOn);
    });

    [Fact]
    public Task Hiding_the_whole_app_covers_its_windows_the_same_way() => Covered((window, cover, clock) =>
    {
        cover.HideApp();
        Assert.True(cover.IsOn);
        Draw();
        Assert.True(cover.IsOn);

        cover.ReturnApp();
        Assert.True(cover.IsOn);
        Draw();
        Assert.False(cover.IsOn);
    });

    [Fact]
    public Task A_lock_while_the_app_is_hidden_leaves_the_cover_on() => Covered((window, cover, clock, pictures) =>
    {
        cover.HideApp();

        pictures.VaultLocked();
        Draw();

        Assert.True(cover.IsOn);
    });

    /// <summary>With the display's clock stopped no picture comes by itself. One is drawn at the time limit, and the cover goes with it on.</summary>
    [Fact]
    public Task With_no_new_picture_in_time_one_is_drawn_and_the_cover_goes_with_it() => Covered((window, cover, clock) =>
    {
        using var content = new Counted();
        window.Content = content;
        Draw();
        window.Hide();
        var pictured = new Pictured(window);
        var before = content.Drawn;
        using var stopped = new StoppedClock();
        window.Show();
        WindowInput.Drain();
        Assert.True(cover.IsOn);
        Assert.Equal((0, before), (pictured.Count, content.Drawn));
        (int, int)? lifted = null;
        cover.Uncovering = () => lifted = (pictured.Count, content.Drawn);

        clock.Advance(TimeSpan.FromSeconds(1.1));
        WindowInput.Drain();

        Assert.False(cover.IsOn);
        Assert.Equal((1, before + 1), lifted);
    });

    /// <summary>The system can show its old copy of a window until shortly after it says the window is in sight, so no picture drawn before that lifts the cover.</summary>
    [Fact]
    public Task The_cover_stays_until_three_pictures_were_drawn_since_the_window_came_into_sight() => Covered((window, cover, clock) =>
    {
        window.Hide();
        Draw();
        cover.InSight = false;
        window.Show();

        for (var second = 0; second < 3; second++)
        {
            Draw();
            clock.Advance(TimeSpan.FromSeconds(1.1));
        }

        Assert.True(cover.IsOn);

        var pictured = new Pictured(window);
        var lifted = 0;
        cover.Uncovering = () => lifted = pictured.Count;
        cover.InSight = true;
        cover.ChangeSight();
        Assert.True(cover.IsOn);
        Draw();

        Assert.False(cover.IsOn);
        Assert.InRange(lifted, 3, int.MaxValue);
    });

    [Fact]
    public Task A_window_out_of_sight_keeps_its_cover_past_the_time_limit() => Covered((window, cover, clock) =>
    {
        window.Hide();
        cover.InSight = false;
        using var stopped = new StoppedClock();
        window.Show();

        for (var second = 0; second < 5; second++)
        {
            WindowInput.Drain();
            clock.Advance(TimeSpan.FromSeconds(1.1));
        }

        Assert.True(cover.IsOn);
    });

    [Fact]
    public Task Asking_for_a_picture_ends_when_the_window_or_the_app_goes_away_again() => Covered((window, cover, clock) =>
    {
        using var stopped = new StoppedClock();
        cover.InSight = false;
        window.Hide();
        window.Show();
        WindowInput.Drain();
        clock.Advance(TimeSpan.FromSeconds(1.1));
        WindowInput.Drain();
        Assert.Equal(1, clock.PendingTimers);

        cover.HideApp();

        for (var second = 0; second < 12; second++)
        {
            WindowInput.Drain();
            clock.Advance(TimeSpan.FromSeconds(1.1));
        }

        WindowInput.Drain();
        Assert.Equal(0, clock.PendingTimers);

        cover.ReturnApp();
        WindowInput.Drain();
        Assert.Equal(1, clock.PendingTimers);

        window.Hide();
        clock.Advance(TimeSpan.FromSeconds(1.1));
        WindowInput.Drain();
        Assert.Equal(0, clock.PendingTimers);
        Assert.True(cover.IsOn);
    });

    [Theory]
    [InlineData("hidden")]
    [InlineData("shown again")]
    [InlineData("minimized")]
    [InlineData("restored")]
    [InlineData("lock on the screen")]
    [InlineData("lock while hidden")]
    [InlineData("lock while minimized")]
    [InlineData("app hidden")]
    [InlineData("lock while the app is hidden")]
    [InlineData("app back")]
    public Task Each_time_a_window_goes_locks_or_returns_all_of_it_is_drawn_three_times(string what) => Covered((window, cover, clock, pictures) =>
    {
        using var content = new Counted();
        window.Content = content;
        Draw();

        Action act = what switch
        {
            "hidden" => window.Hide,
            "shown again" => After(window.Hide, window.Show),
            "minimized" => () => Turn(window, WindowState.Minimized),
            "restored" => After(() => Turn(window, WindowState.Minimized), () => Turn(window, WindowState.Normal)),
            "lock on the screen" => pictures.VaultLocked,
            "lock while hidden" => After(window.Hide, pictures.VaultLocked),
            "lock while minimized" => After(() => Turn(window, WindowState.Minimized), pictures.VaultLocked),
            "app hidden" => cover.HideApp,
            "lock while the app is hidden" => After(cover.HideApp, pictures.VaultLocked),
            _ => After(cover.HideApp, cover.ReturnApp),
        };

        var before = content.Drawn;
        var pictured = new Pictured(window);
        cover.Uncovering = () => Assert.InRange(content.Drawn - before, 3, int.MaxValue);
        act();

        for (var turn = 0; turn < 8; turn++)
        {
            WindowInput.Drain();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        }

        WindowInput.Drain();

        // A hidden window is drawn empty, so there only the pictures tell.
        Assert.InRange(pictured.Count, 3, int.MaxValue);
        Assert.InRange(content.Drawn - before, window.IsVisible ? 3 : 0, int.MaxValue);
        Assert.Equal(what is "hidden" or "lock while hidden" or "app hidden" or "lock while the app is hidden", cover.IsOn);
        cover.Uncovering = null;
        window.Show();
        cover.ReturnApp();
        Draw();
    });

    // As with the display asleep, where nothing is drawn until it wakes.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public Task A_lock_out_of_sight_while_nothing_is_drawn_still_gets_its_three_pictures(bool app) => Covered((window, cover, clock, pictures) =>
    {
        Action hide = app ? cover.HideApp : window.Hide;
        hide();
        Draw();
        pictures.VaultLocked();

        for (var second = 0; second < 15; second++)
        {
            WindowInput.Drain();
            clock.Advance(TimeSpan.FromSeconds(1.1));
        }

        var pictured = new Pictured(window);

        for (var turn = 0; turn < 8; turn++)
        {
            WindowInput.Drain();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        }

        Assert.InRange(pictured.Count, 3, int.MaxValue);
        Assert.True(cover.IsOn);
    });

    [Theory]
    [InlineData(typeof(RenderTargetNotReadyException))]
    [InlineData(typeof(InvalidOperationException))]
    public Task While_nothing_can_be_drawn_the_cover_stays_and_it_goes_once_something_can(Type failure) => Covered((window, cover, clock) =>
    {
        using var content = new Counted();
        window.Content = content;
        Draw();
        window.Hide();
        Draw();

        const BindingFlags any = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
        object Of(object owner, string name) => owner.GetType().GetProperty(name, any | BindingFlags.DeclaredOnly)!.GetValue(owner)!;
        var target = Of(Of(typeof(TopLevel).GetProperty("Renderer", any)!.GetValue(window)!, "CompositionTarget"), "Server");
        var surfaces = target.GetType().GetField("_surfaces", any)!;
        var real = surfaces.GetValue(target);
        target.GetType().GetMethod("ResetRenderTarget", any)!.Invoke(target, null);
        var triedOnItsThread = 0;
        surfaces.SetValue(target, new Func<IEnumerable<IPlatformRenderSurface>>(() =>
        {
            triedOnItsThread += Environment.StackTrace.Contains("ImmediateRenderRequested", StringComparison.Ordinal) ? 1 : 0;
            throw (Exception)Activator.CreateInstance(failure)!;
        }));

        var before = content.Drawn;
        window.Show();

        for (var turn = 0; turn < 15; turn++)
        {
            Draw();
            clock.Advance(TimeSpan.FromSeconds(1.1));
        }

        Assert.Equal(before, content.Drawn);
        Assert.True(cover.IsOn);

        // Each try can hold the app up, so over these 16 seconds they come at least 5 apart.
        Assert.InRange(triedOnItsThread, 2, 4);

        surfaces.SetValue(target, real);

        for (var turn = 0; turn < 3; turn++)
        {
            clock.Advance(TimeSpan.FromSeconds(1.1));
            Draw();
        }

        Assert.False(cover.IsOn);
        Assert.InRange(content.Drawn - before, 3, int.MaxValue);
    });

    /// <summary>Each request is answered and none draws, as on a Mac that lost what it draws in, which only the window's own thread can make again.</summary>
    [Fact]
    public Task A_window_that_only_its_own_thread_can_draw_is_drawn_there_at_the_time_limit() => Covered((window, cover, clock) =>
    {
        window.Hide();
        Draw();
        const BindingFlags any = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
        object Of(object owner, string name) => owner.GetType().GetProperty(name, any | BindingFlags.DeclaredOnly)!.GetValue(owner)!;
        var target = Of(Of(typeof(TopLevel).GetProperty("Renderer", any)!.GetValue(window)!, "CompositionTarget"), "Server");
        var surfaces = target.GetType().GetField("_surfaces", any)!;
        var real = (Delegate)surfaces.GetValue(target)!;
        target.GetType().GetMethod("ResetRenderTarget", any)!.Invoke(target, null);
        surfaces.SetValue(target, new Func<IEnumerable<IPlatformRenderSurface>>(() => Environment.StackTrace.Contains("ImmediateRenderRequested", StringComparison.Ordinal)
            ? (IEnumerable<IPlatformRenderSurface>)real.DynamicInvoke()!
            : throw new RenderTargetNotReadyException()));

        var pictured = new Pictured(window);
        window.Show();
        Draw();
        Assert.True(cover.IsOn);
        Assert.Equal(0, pictured.Count);

        for (var tenth = 0; tenth < 12; tenth++)
        {
            clock.Advance(TimeSpan.FromSeconds(0.1));
            Draw();
        }

        Assert.False(cover.IsOn);
        Assert.InRange(pictured.Count, 1, int.MaxValue);
    });

    [Fact]
    public Task A_covered_window_keeps_its_focus_and_takes_keys() => Covered((window, cover, clock) =>
    {
        var field = new TextBox();
        window.Content = field;
        Draw();
        field.Focus();
        window.Hide();
        window.Show();
        window.Activate();
        WindowInput.Drain();
        field.Focus();
        Assert.True(cover.IsOn);

        WindowInput.Type(window, "typed");

        Assert.Equal("typed", field.Text);
    });

    // The act alone, once what comes before it was drawn.
    private static Action After(Action earlier, Action act)
    {
        earlier();
        Draw();
        return act;
    }

    /// <summary>No lock closes the unlock card. It never shows what is typed on it, and hiding the app covers the whole of it and replaces its pictures.</summary>
    [Fact]
    public Task The_unlock_card_keeps_a_typed_password_as_dots_and_is_covered_and_drawn_again_when_the_app_hides() => HeadlessSession.On(() =>
    {
        using var fixture = new TempVault();
        fixture.RememberSelf();
        var clock = new ManualClock(AppClock.Start);
        using var session = new AppVaultSession(CheapKeyDerivation.Policy, clock, home: fixture.Home);
        using var form = new UnlockViewModel(session, fixture.Home, new FakeVaultFilePicker(), () => { });
        var cover = new Cover();
        using var pictures = new WindowPictures((_, _) => { }, cover, clock);
        var card = new UnlockCardWindow(form, clock) { Keyboard = new FakeWindowKeyboard() };
        card.ShowOver();
        WindowInput.Drain();
        clock.Advance(UnlockCardWindow.ArmingDelay);
        WindowInput.Drain();
        WindowInput.Type(card, "typed");
        Assert.Equal(5, form.MaskedLength);
        var typed = card.GetVisualDescendants().OfType<MaskedInput>().First(field => field.IsEffectivelyVisible);
        typed.RevealCell!.BeginReveal();
        Assert.False(typed.RevealCell.IsRevealed);
        Draw();

        var frame = card.GetVisualDescendants().OfType<Border>().Single(border => border.Classes.Contains("claim"));
        var place = Assert.NotNull(MacWindowCover.Shape(card));
        Assert.Equal(byte.MaxValue, place.Colour.A);
        Assert.Equal(frame.Bounds.Size, place.Place.Size);
        Assert.True(new Rect(card.ClientSize).Contains(place.Place));

        var pictured = new Pictured(card);

        void Count()
        {
            for (var turn = 0; turn < 8; turn++)
            {
                WindowInput.Drain();
                AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            }

            WindowInput.Drain();
        }

        cover.HideApp();
        Assert.True(cover.IsOn);
        WindowInput.Deactivate(card);
        Count();
        Assert.InRange(pictured.Count, 3, int.MaxValue);

        var before = pictured.Count;
        pictures.VaultLocked();
        Count();
        Assert.InRange(pictured.Count - before, 3, int.MaxValue);
        Assert.True(card.IsVisible);
        Assert.True(cover.IsOn);

        cover.ReturnApp();
        Assert.True(cover.IsOn);
        Count();
        Assert.False(cover.IsOn);
        card.Close();
    });

    private static Task Covered(Action<Window, Cover, ManualClock> check) => Covered((window, cover, clock, _) => check(window, cover, clock));

    private static Task Covered(Action<Window, Cover, ManualClock, WindowPictures> check) => HeadlessSession.On(() =>
    {
        var clock = new ManualClock();
        var cover = new Cover();
        using var pictures = new WindowPictures((_, _) => { }, cover, clock);
        var window = new Window { Width = 300, Height = 100 };
        window.Show();
        window.Activate();
        Draw();
        Assert.False(cover.IsOn);

        try
        {
            check(window, cover, clock, pictures);
        }
        finally
        {
            window.Close();
        }

        Assert.False(cover.IsOn);
    });

    private static Task Followed(Action<Window, RevealedValue, List<bool>, ManualClock, WindowPictures> check) => HeadlessSession.On(() =>
    {
        var icons = new List<bool>();
        var clock = new ManualClock();
        using var pictures = new WindowPictures((_, icon) => icons.Add(icon), null, clock);
        var value = new RevealedValue { Source = new Fixed(), MaskedLength = 8 };
        var window = new Window { Width = 300, Height = 100, Content = value };
        window.Show();
        window.Activate();
        Draw();

        try
        {
            check(window, value, icons, clock, pictures);
        }
        finally
        {
            window.Close();
        }
    });

    private static void Draw()
    {
        for (var i = 0; i < 5; i++)
        {
            WindowInput.Drain();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        }

        WindowInput.Drain();
    }

    private static byte[] Picture(Window window)
    {
        using var frame = window.GetLastRenderedFrame()!;
        using var held = frame.Lock();
        var bytes = new byte[held.RowBytes * held.Size.Height];
        System.Runtime.InteropServices.Marshal.Copy(held.Address, bytes, 0, bytes.Length);
        return bytes;
    }

    // A headless window keeps its new state to itself, where a real one reports it back.
    private static void Turn(Window window, WindowState state)
    {
        window.WindowState = state;
        typeof(Window).GetMethod("HandleWindowStateChanged", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(window, [state]);
    }

    private sealed class Cover : IWindowCover
    {
        public event Action? AppHiding;

        public event Action? AppReturned;

        public event Action? SightChanged;

        internal bool InSight { get; set; } = true;

        internal void ChangeSight() => SightChanged?.Invoke();

        bool IWindowCover.IsInSight(Window window) => InSight;

        internal bool IsOn { get; private set; }

        internal void HideApp() => AppHiding?.Invoke();

        internal void ReturnApp() => AppReturned?.Invoke();

        internal Action? Uncovering { get; set; }

        void IWindowCover.Cover(Window window, bool covered)
        {
            if (IsOn && !covered)
            {
                Uncovering?.Invoke();
            }

            IsOn = covered;
        }
    }

    // The clock pictures are drawn by, stopped as with the display asleep. A test's own tick draws nothing either while it is.
    private sealed class StoppedClock : IDisposable
    {
        private const BindingFlags _any = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
        private readonly object _loop = typeof(AvaloniaHeadlessPlatform).GetProperty("Compositor", _any)!.GetValue(null)! is { } drawing
            ? drawing.GetType().GetProperty("Loop", _any)!.GetValue(drawing)!
            : throw new InvalidOperationException("Nothing draws yet.");

        internal StoppedClock()
        {
            var timer = _loop.GetType().GetField("_timer", _any)!.GetValue(_loop)!;
            Set("_hasItems", false);
            Set("_running", false);
            timer.GetType().GetProperty("Tick", _any)!.SetValue(timer, null);
        }

        public void Dispose()
        {
            Set("_hasItems", true);
            _loop.GetType().GetMethod("Wakeup", _any)!.Invoke(_loop, null);
        }

        private void Set(string field, bool value) => _loop.GetType().GetField(field, _any)!.SetValue(_loop, value);
    }

    // Counts each picture a window draws from now on, as Avalonia tells its own tools. The headless timer also ticks by itself, so one turn of a test can hold two.
    private sealed class Pictured
    {
        private readonly DrawnListener _listener;

        internal Pictured(Window window)
        {
            const BindingFlags any = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
            object Of(object owner, string name) => owner.GetType().GetProperty(name, any | BindingFlags.DeclaredOnly)!.GetValue(owner)!;
            var target = Of(Of(typeof(TopLevel).GetProperty("Renderer", any)!.GetValue(window)!, "CompositionTarget"), "Server");
            var told = target.GetType().GetProperty("DebugEvents", any)!;
            _listener = (DrawnListener)DispatchProxy.Create(told.PropertyType, typeof(DrawnListener));
            told.SetValue(target, _listener);
        }

        internal int Count => _listener.Count;
    }

    /// <summary>Hears once for each picture; public because the proxy made of it is a subclass.</summary>
    public class DrawnListener : DispatchProxy
    {
        internal int Count { get; private set; }

        /// <inheritdoc/>
        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            Count += targetMethod?.Name == "set_RenderedVisuals" ? 1 : 0;
            return null;
        }
    }

    // Counts the pictures it was drawn into, never the ones asked for.
    private sealed class Counted : Control, IDisposable
    {
        private readonly Drawing _drawing = new();

        internal int Drawn => _drawing.Count;

        public override void Render(DrawingContext context) => context.Custom(_drawing);

        public void Dispose() => _drawing.Dispose();

        private sealed class Drawing : ICustomDrawOperation
        {
            internal int Count { get; private set; }

            public Rect Bounds => new(0, 0, 100, 50);

            public bool HitTest(Point p) => false;

            public bool Equals(ICustomDrawOperation? other) => ReferenceEquals(this, other);

            public void Render(ImmediateDrawingContext context) => Count++;

            public void Dispose()
            {
            }
        }
    }

    private sealed class Fixed : IRevealSource
    {
        public int MaskedLength => 8;

        public string? Reveal() => "planted-value";

        public void Conceal()
        {
        }
    }
}
