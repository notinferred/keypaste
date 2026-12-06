using Keypaste.App.Session;
using Keypaste.Core.Tests;
using Keypaste.Core.Updates;
using Keypaste.Infrastructure;
using Xunit;

namespace Keypaste.App.Tests;

/// <summary>
/// The app checks at launch and every 24 hours only while Settings' switch is on, offers a later release quietly in the
/// app menu and Settings, and installs only on the person's click, quitting into the update once it is ready (T-67).
/// </summary>
/// <remarks>
/// The mutation each must fail: a check with the switch off, or none after turning it on; an install without a click; the
/// menu item shown with nothing offered; a refusal that drops the offer or quits; a failed check that forgets an offer.
/// </remarks>
[Trait("Level", "Integration")]
public sealed class AppUpdatesTests : IDisposable
{
    private readonly TempHome _home = new();
    private readonly ManualClock _clock = new(AppClock.Start);
    private readonly FakeUpdater _updater = new();
    private readonly List<UpdateInstall> _relaunched = [];

    public void Dispose() => _home.Dispose();

    [Fact]
    public async Task It_checks_shortly_after_launch_and_every_24_hours_while_the_switch_is_on()
    {
        using var updates = Updates(new DesktopPreferences(_home.Path));
        updates.Start();

        Assert.True(updates.ChecksAutomatically);
        Assert.Equal(1, _updater.Cleared);
        Assert.Equal(0, _updater.Checks);

        _clock.Advance(AppUpdates.FirstCheck);
        await Drained();
        Assert.Equal(1, _updater.Checks);
        Assert.Equal(UpdateState.Current, updates.State);

        _clock.Advance(AppUpdates.BetweenChecks);
        await Drained();
        Assert.Equal(2, _updater.Checks);
        Assert.Empty(_updater.Installs);
    }

    [Fact]
    public async Task With_the_switch_off_nothing_is_checked_until_check_now_or_turning_it_on()
    {
        var preferences = new DesktopPreferences(_home.Path);
        preferences.Update(preferences.Current with { CheckForUpdates = false });
        using var updates = Updates(preferences);
        updates.Start();

        Assert.False(updates.ChecksAutomatically);
        _clock.Advance(AppUpdates.BetweenChecks * 3);
        await Drained();
        Assert.Equal(0, _updater.Checks);

        await updates.CheckNowCommand.ExecuteAsync(null);
        Assert.Equal(1, _updater.Checks);

        preferences.Update(preferences.Current with { CheckForUpdates = true });
        _clock.Advance(TimeSpan.Zero);
        await Drained();
        Assert.Equal(2, _updater.Checks);
    }

    [Fact]
    public async Task A_later_release_is_offered_and_installs_only_on_the_click_then_quits_into_it()
    {
        _updater.Offer = new UpdateFeed(Version("1.0.1"), "Fixes the idle lock.");
        using var updates = Updates(new DesktopPreferences(_home.Path));
        var changes = 0;
        updates.Changed += () => changes++;

        await updates.CheckNowCommand.ExecuteAsync(null);

        Assert.Equal(UpdateState.Available, updates.State);
        Assert.True(updates.IsAvailable);
        Assert.Equal("Update to 1.0.1", updates.UpdateHeader);
        Assert.Equal("Fixes the idle lock.", updates.Notes);
        Assert.Equal("keypaste 1.0.1 is available.", updates.Status);
        Assert.True(changes > 0);
        Assert.Empty(_updater.Installs);
        Assert.Empty(_relaunched);

        await updates.UpdateCommand.ExecuteAsync(null);

        Assert.Equal(["1.0.1"], _updater.Installs);
        Assert.True(Assert.Single(_relaunched).IsReady);
    }

    [Fact]
    public async Task A_refused_update_says_why_keeps_the_offer_and_does_not_quit()
    {
        _updater.Offer = new UpdateFeed(Version("1.0.1"), null);
        _updater.Refusal = UpdateRefusal.WrongPublisher;
        using var updates = Updates(new DesktopPreferences(_home.Path));

        await updates.CheckNowCommand.ExecuteAsync(null);
        await updates.UpdateCommand.ExecuteAsync(null);

        Assert.Equal(UpdateState.Refused, updates.State);
        Assert.Contains("signed by someone other than keypaste's developer, so nothing changed", updates.Status, StringComparison.Ordinal);
        Assert.True(updates.IsAvailable);
        Assert.True(updates.UpdateCommand.CanExecute(null));
        Assert.Empty(_relaunched);
    }

    [Fact]
    public async Task A_check_that_reaches_nothing_says_so_and_keeps_an_earlier_offer()
    {
        using var updates = Updates(new DesktopPreferences(_home.Path));
        _updater.Answered = false;

        await updates.CheckNowCommand.ExecuteAsync(null);
        Assert.Equal(UpdateState.CheckFailed, updates.State);

        _updater.Answered = true;
        _updater.Offer = new UpdateFeed(Version("1.0.1"), null);
        await updates.CheckNowCommand.ExecuteAsync(null);
        _updater.Answered = false;
        await updates.CheckNowCommand.ExecuteAsync(null);

        Assert.Equal(UpdateState.Available, updates.State);
    }

    [Fact]
    public async Task A_copy_that_cannot_update_itself_never_checks_and_says_where_versions_come_from()
    {
        using var updates = new AppUpdates(null, new DesktopPreferences(_home.Path), _clock, action => action());
        updates.Start();
        _clock.Advance(AppUpdates.BetweenChecks);
        await Drained();

        Assert.Equal(UpdateState.Unavailable, updates.State);
        Assert.False(updates.CanUpdateItself);
        Assert.False(updates.CheckNowCommand.CanExecute(null));
        Assert.False(updates.OffersCheckNow);
        Assert.Contains("keypaste.com", updates.Status, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_app_menu_shows_update_to_only_while_a_release_is_offered_and_it_installs()
    {
        using var vault = new TempVault();
        using var session = new AppVaultSession(CheapKeyDerivation.Policy, _clock, home: vault.Home);
        using var updates = Updates(new DesktopPreferences(_home.Path));
        var commands = new AppCommands(new AppCommandHost { Session = session, Shell = () => null, Unlock = () => null, Updates = updates }, mac: true);
        var update = commands.AppMenu.OfType<AppCommand>().Single(command => command.Shows is not null);
        var reworded = 0;
        update.Reworded += () => reworded++;

        Assert.False(update.IsShown);
        Assert.False(update.CanRun());
        Assert.Same(update, commands.AppMenu[1]);

        _updater.Offer = new UpdateFeed(Version("1.0.1"), null);
        await updates.CheckNowCommand.ExecuteAsync(null);

        Assert.True(update.IsShown);
        Assert.True(reworded > 0);
        Assert.Equal("Update to 1.0.1", update.HeaderNow);
        Assert.True(update.CanRun());

        update.Run();
        await Drained();
        Assert.Equal(["1.0.1"], _updater.Installs);
    }

    private static SemanticVersion Version(string text) => SemanticVersion.TryParse(text, out var version) ? version : throw new ArgumentException(text, nameof(text));

    private static async Task Drained()
    {
        for (var i = 0; i < 5; i++)
        {
            await Task.Yield();
        }
    }

    private AppUpdates Updates(DesktopPreferences preferences) =>
        new(_updater, preferences, _clock, action => action()) { Relaunch = _relaunched.Add };

    private sealed class FakeUpdater : IAppUpdater
    {
        internal UpdateFeed? Offer { get; set; }

        internal bool Answered { get; set; } = true;

        internal UpdateRefusal? Refusal { get; set; }

        internal int Checks { get; private set; }

        internal int Cleared { get; private set; }

        internal List<string> Installs { get; } = [];

        public SemanticVersion Running => Version("1.0.0");

        public Task<UpdateCheck> CheckAsync(CancellationToken ct)
        {
            Checks++;
            return Task.FromResult(new UpdateCheck(Answered, Answered ? Offer : null));
        }

        public Task<UpdateInstall> InstallAsync(UpdateFeed offer, IProgress<UpdateProgress>? progress, CancellationToken ct)
        {
            Installs.Add(offer.Version.ToString());
            progress?.Report(new UpdateProgress(UpdateStage.Downloading, 0.5));
            return Task.FromResult(Refusal is { } refusal ? UpdateInstall.Refused(refusal) : UpdateInstall.Ready(_ => { }));
        }

        public void ClearStaging() => Cleared++;

        public void Dispose()
        {
        }
    }
}
