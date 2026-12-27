using Avalonia.Controls;
using Keypaste.Core;
using Keypaste.Core.Approval;
using Keypaste.Core.Ownership;
using Keypaste.Core.Tests;
using Keypaste.Desktop.Navigation;
using Keypaste.Desktop.Platform;
using Keypaste.Desktop.Prompts;
using Keypaste.Desktop.Session;
using Keypaste.Desktop.Tests.Session;
using Keypaste.Desktop.Tests.Views.Agents;
using Keypaste.Desktop.ViewModels.Cards;
using Keypaste.Desktop.ViewModels.Shell;
using Keypaste.Desktop.Views.Shell;
using Xunit;

namespace Keypaste.Desktop.Tests.Rendering;

/// <summary>
/// Draws Waiting for you, a card opened from it and the notices of how a save ended, from real requests to a made-up vault, when
/// <c>KEYPASTE_WAITING_SCREENS_OUT</c> names a folder.
/// </summary>
[Collection(nameof(ScreenDrawing))]
[Trait("Level", "UI")]
public sealed class WaitingScreensExport
{
    private const string _variable = "KEYPASTE_WAITING_SCREENS_OUT";

    [Fact]
    public Task Waiting_for_you_and_its_card_are_drawn_to_files() => HeadlessSession.On(async () =>
    {
        var output = Environment.GetEnvironmentVariable(_variable);
        Assert.SkipWhen(string.IsNullOrEmpty(output), $"{_variable} is not set");
        Directory.CreateDirectory(output!);
        InterfaceZoom.Set(100);
        PlatformTheme.Set(Avalonia.Platform.PlatformThemeVariant.Dark);

        await using var app = await PromptedApp.StartAsync(keepsUnanswered: true, seed: vault =>
        {
            ProjectVariables.Set(vault, "shopfront", "DATABASE_URL", "made-up");
            vault.AddEntry(new VaultEntry { GroupPath = "logins", Title = "old mail login", Password = "made-up" });
            // An agent sees what is in a project, and only what it sees can be saved to.
            vault.AddTag(new EntryName("logins", "old mail login"), "env:shopfront:dev");
        });
        using var sample = new AgentsSample("shopfront").WithThree();
        using var shell = new ShellViewModel(app.Authority.Session, app.Home, app.Authority, clock: app.Clock) { Unanswered = app.Unanswered, AgentsOf = _ => (sample, sample) };
        var window = new MainWindow { Width = 1280, Height = 800 };
        window.FindControl<ContentControl>("Root")!.Content = new ShellView { DataContext = shell };
        window.Show();

        await using var other = await app.ConnectAsync();
        await LeaveAsync(app, () => other.ReleaseRunAsync(app.Run() with { Project = "shopfront" }, default).AsTask(), TimeSpan.FromMinutes(9));
        Draw("1-from-any-page");
        shell.Current = Destinations.Of(DestinationKind.AgentActivity);
        Draw("2-one-waiting");

        // A card with a value to type steps aside only for another request.
        var saving = app.AskSave("logins/old mail login", "RECOVERY_CODE");
        await app.PromptAsync(2);
        app.Clock.Advance(TimeSpan.FromMinutes(3));
        await LeaveAsync(app, () => app.Ask(other), TimeSpan.FromMinutes(1));
        await saving;
        Draw("3-three-waiting");

        await OpenedAsync(0, "5-run-card-from-the-list");
        await OpenedAsync(1, "5-save-card-from-the-list");

        var end = new SaveEnd("claude-code", "PAYMENTS_KEY", "shopfront dev", InProject: true);
        Notice("6-saved", end);
        Notice("6-saved-no-earlier-version", end with { HistoryDropped = true });
        Notice("6-not-saved", end with { Problem = "the vault file is read-only" });
        Notice("6-locked", end with { Problem = "the vault locked first", Locked = true });
        shell.Current = Destinations.Of(DestinationKind.Settings);
        Draw("7-settings");
        app.Authority.Session.Lock(VaultLockReason.Manual);
        await PromptedApp.UntilAsync(() => shell.FootPlaces.Single(place => place.Destination.Kind == DestinationKind.AgentActivity).Count.Length == 0);
        Assert.Empty(app.Unanswered.All);
        window.Close();

        void Draw(string name)
        {
            app.Clock.Advance(TimeSpan.FromSeconds(1));
            WindowInput.Drain();
            ScreenDrawing.Save(window, output!, name, sheet: true);
        }

        async Task OpenedAsync(int row, string name)
        {
            var count = app.Windows.Count + 1;
            var opened = app.Unanswered.All[row].OpenAsync();
            var card = await app.PromptAsync(count);
            ScreenDrawing.Save(card, output!, name, sheet: true);
            app.Clock.Advance(ApprovalLimits.Default.Window);
            await opened;
            await PromptedApp.WithdrawnAsync(card);
        }

        void Notice(string name, SaveEnd said)
        {
            var notices = new SaveNotices(app.Clock, app.Screen, () => { });
            notices.Tell(said);
            WindowInput.Drain();
            ScreenDrawing.Save(notices.Shown!, output!, name, sheet: true);
            ((SaveNoticeViewModel)notices.Shown!.DataContext!).DismissCommand.Execute(null);
        }
    });

    private static async Task LeaveAsync<T>(PromptedApp app, Func<Task<T>> ask, TimeSpan then)
    {
        var count = app.Windows.Count + 1;
        var asked = ask();
        var card = await app.PromptAsync(count);
        app.Clock.Advance(ApprovalLimits.Default.Window);
        await asked;
        await PromptedApp.WithdrawnAsync(card);
        app.Clock.Advance(then);
    }
}
