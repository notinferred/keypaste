using System.Reflection;
using System.Runtime.InteropServices;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Headless;
using Avalonia.VisualTree;
using Keypaste.Core;
using Keypaste.Core.Terms;
using Keypaste.Core.Tests;
using Keypaste.Desktop.Controls;
using Keypaste.Desktop.Preferences;
using Keypaste.Desktop.Session;
using Keypaste.Desktop.Tests.Rendering;
using Keypaste.Desktop.ViewModels.Items;
using Keypaste.Desktop.ViewModels.Shell;
using Keypaste.Desktop.ViewModels.Vaults;
using Keypaste.Desktop.Views.Generator;
using Keypaste.Desktop.Views.Shell;
using Keypaste.Desktop.Views.Vaults;
using Xunit;

namespace Keypaste.Desktop.Tests.Session;

/// <summary>Once a vault has locked behind a hidden or minimized window, no picture that window drew of the vault is left, and none comes back with it.</summary>
/// <remarks>Pictures are the headless window's own, read without drawing. What a real system keeps in its previews is not seen here, only what keypaste asks of it.</remarks>
[Trait("Level", "UI")]
[Collection(nameof(ProcessHomeAccount))]
public sealed class LastPictureTests
{
    private const string _title = "Shown item";

    public static TheoryData<string, bool> Screens()
    {
        var screens = new TheoryData<string, bool>();

        foreach (var screen in new[] { "item", "revealed", "edit", "note", "code", "generator", "share" })
        {
            screens.Add(screen, false);
            screens.Add(screen, true);
        }

        return screens;
    }

    [Theory]
    [MemberData(nameof(Screens))]
    public Task A_lock_behind_a_window_out_of_sight_leaves_no_picture_of_the_vault(string screen, bool minimized) => HeadlessSession.On(async () =>
    {
        using var running = await Running.StartAsync();
        await running.ShowAsync(screen);
        var vault = running.DrawnPicture();

        running.PutAway(minimized);
        await running.LockAsync();
        await Until(() => !running.Picture().AsSpan().SequenceEqual(vault));
        Settle();
        var away = running.Picture();

        running.BringBack(minimized);
        Assert.True(away.AsSpan().SequenceEqual(running.Picture()), "the window came back with another picture than the one it had away");

        var unlock = running.DrawnPicture();
        Assert.True(Unlike(vault, unlock) > 0.02, "the vault's picture is too close to the unlock screen's to tell them apart");

        if (minimized)
        {
            Assert.InRange(Unlike(away, unlock), 0, 0.01);
        }
        else
        {
            Assert.True(IsBlank(away), "a hidden window kept a picture");
        }

        Assert.Null(running.Generator);
    });

    [Theory]
    [InlineData("revealed")]
    [InlineData("edit")]
    [InlineData("generator")]
    [InlineData("share")]
    public Task A_window_hidden_with_a_value_on_it_keeps_no_picture_while_its_vault_is_open(string screen) => HeadlessSession.On(async () =>
    {
        using var running = await Running.StartAsync();
        await running.ShowAsync(screen);
        _ = running.DrawnPicture();

        running.App.CloseToTray();

        await Until(() => IsBlank(running.Picture()));
        Assert.IsType<ShellView>(running.Root.Content);

        // The generator over the window goes with it: left hidden it would keep its value, and cover the app once that is back.
        Assert.Null(running.Generator);
        Assert.False(running.IsBehindGenerator);
        Assert.False(running.Main.IsVisible);
    });

    [Fact]
    public Task A_password_typed_and_shown_on_the_unlock_screen_leaves_no_picture_when_the_window_closes() => HeadlessSession.On(async () =>
    {
        using var running = await Running.StartAsync();
        await running.LockAsync();
        var typed = running.Main.GetVisualDescendants().OfType<MaskedInput>().First(field => field.IsEffectivelyVisible);
        WindowInput.Click(running.Main, typed);
        WindowInput.Type(running.Main, "typed-and-shown");
        typed.RevealCell!.BeginReveal();
        Assert.True(typed.RevealCell.IsRevealed);
        _ = running.DrawnPicture();

        running.App.CloseToTray();

        await Until(() => IsBlank(running.Picture()));
    });

    [Theory]
    [InlineData("item", false)]
    [InlineData("revealed", true)]
    [InlineData("edit", true)]
    [InlineData("generator", false)]
    [InlineData("share", true)]
    public Task A_minimized_window_shows_the_icon_at_once_only_with_a_value_on_it_and_always_after_a_lock(string screen, bool atOnce) => HeadlessSession.On(async () =>
    {
        using var running = await Running.StartAsync();
        await running.ShowAsync(screen);
        _ = running.DrawnPicture();

        running.PutAway(minimized: true);
        Assert.Equal(atOnce, running.HasIcon);

        await running.LockAsync();
        await Until(() => running.HasIcon);

        running.BringBack(minimized: true);
        await Until(() => !running.HasIcon);
    });

    // Within a second of the last lock the icon is there from the minimizing on; later than that the lock brings it.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public Task A_second_lock_after_an_unlock_leaves_the_icon_too(bool atOnce) => HeadlessSession.On(async () =>
    {
        using var running = await Running.StartAsync();

        for (var time = 0; time < 2; time++)
        {
            await running.ShowAsync("item");
            _ = running.DrawnPicture();
            running.PutAway(minimized: true);

            if (!atOnce)
            {
                Assert.False(running.HasIcon);
            }

            await running.LockAsync();
            await Until(() => running.HasIcon);

            running.BringBack(minimized: true);
            await Until(() => !running.HasIcon);
            await running.UnlockAsync();

            if (!atOnce)
            {
                await Task.Delay(TimeSpan.FromSeconds(1.1));
            }
        }
    });

    private static void Settle()
    {
        for (var i = 0; i < 4; i++)
        {
            WindowInput.Drain();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        }

        WindowInput.Drain();
    }

    private static Task Until(Func<bool> condition) => Eventually.HoldsAsync(
        () =>
        {
            Settle();
            return condition();
        },
        TimeSpan.FromSeconds(10),
        "the app never reached that state");

    private static bool IsBlank(byte[] picture)
    {
        var pixels = MemoryMarshal.Cast<byte, uint>(picture);
        return pixels.IndexOfAnyExcept(pixels[0]) < 0;
    }

    private static double Unlike(byte[] one, byte[] other)
    {
        Assert.Equal(one.Length, other.Length);
        var unlike = 0;

        for (var i = 0; i < one.Length; i += 4)
        {
            if (Math.Abs(one[i] - other[i]) + Math.Abs(one[i + 1] - other[i + 1]) + Math.Abs(one[i + 2] - other[i + 2]) > 24)
            {
                unlike++;
            }
        }

        return unlike * 4.0 / one.Length;
    }

    /// <summary>A launched app, unlocked, with one item that has a password, a note and a one-time code.</summary>
    private sealed class Running : IDisposable
    {
        private readonly ClassicDesktopStyleApplicationLifetime _lifetime = new();
        private readonly TempVault _fixture = new();
        private readonly AppsHomeAccount _account = AppsHomeAccount.SignedIn();
        private readonly FakeShareServer _server = new() { Now = TimeProvider.System.GetUtcNow() };

        private Running() => App = new App
        {
            ShareTransport = _server,
            KeyDerivation = CheapKeyDerivation.Policy,
            Preferences = new DesktopPreferences(_fixture.Home),
            ShowMinimizedIcon = (window, icon) =>
            {
                if (ReferenceEquals(window, Main))
                {
                    HasIcon = icon;
                }
            },
        };

        internal App App { get; }

        internal bool HasIcon { get; private set; }

        internal Window Main => _lifetime.MainWindow!;

        /// <summary>The generator's own window while it is open.</summary>
        internal GeneratorWindow? Generator => _lifetime.Windows.OfType<GeneratorWindow>().SingleOrDefault();

        internal bool IsBehindGenerator => Shell.HasGenerator;

        internal ContentControl Root => Main.FindControl<ContentControl>("Root")!;

        private ShellViewModel Shell => (ShellViewModel)((ShellView)Root.Content!).DataContext!;

        internal static async Task<Running> StartAsync()
        {
            var running = new Running();

            using (var vault = ClaimedVault.Open(running._fixture.Path_, TempVault.Password, TimeProvider.System))
            {
                vault.CreateEntry(new VaultEntry { Title = _title, Username = "someone", Password = "planted-password", Notes = "planted note" }, [], [], "JBSWY3DPEHPK3PXP");
                vault.Save();
            }

            // With the account signed in, a shared link then asks for nothing first.
            running.App.Preferences!.Record(TermsOfUse.Carried.AgreedIn);
            JourneyDriver.Attach(running._lifetime);
            running.App.Launch(running._lifetime);
            running.Main.Show();
            WindowInput.Drain();

            await running.UnlockAsync();
            typeof(App).GetField("_desktop", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(running.App, null);
            return running;
        }

        internal async Task UnlockAsync()
        {
            var unlock = Assert.IsType<UnlockViewModel>(Assert.IsType<UnlockView>(Root.Content).DataContext);
            Assert.True(unlock.Offer(_fixture.Path_, null));

            foreach (var c in TempVault.Password)
            {
                unlock.Type(c);
            }

            await unlock.UnlockCommand.PressAsync();
            await Until(() => Root.Content is ShellView);
        }

        internal async Task ShowAsync(string screen)
        {
            var entries = Assert.IsType<EntriesViewModel>(Shell.Content);
            entries.Selected = entries.Rows.Single(row => row.Title == _title);
            WindowInput.Drain();

            switch (screen)
            {
                case "item":
                    break;
                case "revealed":
                    WindowInput.Tap(Main, Main.GetVisualDescendants().OfType<CopyableValue>().First(value => value.Masked && value.IsEffectivelyVisible).RevealToggle);
                    Assert.Contains(Main.GetVisualDescendants().OfType<RevealedValue>(), value => value.IsRevealed);
                    break;
                case "edit":
                    entries.Detail!.EditCommand.Execute(NewItemField.Password);
                    WindowInput.Drain();
                    var editor = Main.GetVisualDescendants().OfType<SecretEditor>().First(value => value.IsEffectivelyVisible);
                    WindowInput.Click(Main, editor);
                    Assert.True(editor.ShowsValue);
                    break;
                case "note":
                    Assert.Contains(Main.GetVisualDescendants().OfType<Control>(), part => part.IsEffectivelyVisible && part is TextBlock { Text: "planted note" } or SelectableValueText { Text: "planted note" });
                    break;
                case "code":
                    Assert.Contains(Main.GetVisualDescendants().OfType<TextBlock>(), part => part is { Name: "CodeText", IsEffectivelyVisible: true, Text.Length: > 5 });
                    break;
                case "generator":
                    typeof(ShellViewModel).GetMethod("OpenGenerator", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(Shell, null);
                    WindowInput.Drain();
                    Assert.Contains(Generator!.GetVisualDescendants().OfType<SelectableReveal>(), value => value is { Name: "GeneratedValue", IsRevealed: true });
                    break;
                case "share":
                    Shell.OpenShare(new EntryName(string.Empty, _title));
                    await Until(() => Shell.Share!.CreateCommand.CanExecute(null));
                    await Shell.Share!.CreateCommand.ExecuteAsync(null);
                    Assert.True(Shell.Share!.IsMade, Shell.Share.Error ?? Shell.Share.Unavailable);
                    await Until(() => Main.GetVisualDescendants().OfType<SelectableReveal>().Any(value => value is { Name: "SharedLink", IsRevealed: true, IsEffectivelyVisible: true }));
                    break;
                default:
                    throw new ArgumentOutOfRangeException(nameof(screen), screen, null);
            }
        }

        internal async Task LockAsync()
        {
            await App.Authority!.Session.LockAsync(VaultLockReason.Idle);
            await Until(() => Root.Content is UnlockView);
        }

        internal void PutAway(bool minimized)
        {
            if (minimized)
            {
                Turn(WindowState.Minimized);
            }
            else
            {
                App.CloseToTray();
            }
        }

        internal void BringBack(bool minimized)
        {
            if (minimized)
            {
                Turn(WindowState.Normal);
            }
            else
            {
                Main.Show();
            }
        }

        // A headless window keeps its new state to itself, where a real one reports it back, and Avalonia stops or starts drawing on that report.
        private void Turn(WindowState state)
        {
            Main.WindowState = state;
            typeof(Window).GetMethod("HandleWindowStateChanged", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(Main, [state]);
        }

        internal byte[] DrawnPicture()
        {
            Settle();
            return Picture();
        }

        /// <summary>What the window last drew.</summary>
        internal byte[] Picture()
        {
            using var frame = Main.GetLastRenderedFrame()!;
            using var held = frame.Lock();
            var bytes = new byte[held.RowBytes * held.Size.Height];
            Marshal.Copy(held.Address, bytes, 0, bytes.Length);
            return bytes;
        }

        public void Dispose()
        {
            App.Dispose();
            _lifetime.Dispose();
            _account.Dispose();
            _server.Dispose();
            _fixture.Dispose();
        }
    }
}
