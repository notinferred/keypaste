using Keypaste.Core.Browser;
using Keypaste.Core.Tests;
using Keypaste.Desktop.Session;
using Keypaste.Desktop.ViewModels.Settings;
using Xunit;

namespace Keypaste.Desktop.Tests.Session;

/// <summary>
/// The running app checks the browsers at start and every 30 seconds: it sets up each browser keypaste's extension is installed
/// in, leaves one the person turned off, and checks again only once what the check reads has changed.
/// </summary>
[Trait("Level", "Integration")]
public sealed class BrowserHostWatchTests : IDisposable
{
    private readonly TempBrowserHosts _browsers = new();
    private readonly ManualClock _clock = new();
    private readonly List<HostCheck> _checks = [];

    public void Dispose() => _browsers.Dispose();

    [Fact]
    public void It_checks_at_start_and_every_30_seconds_and_sets_up_a_browser_once_its_extension_is_installed()
    {
        var hosts = _browsers.Hosts();
        using var watch = Watch(hosts);

        watch.Start();
        _clock.Advance(TimeSpan.Zero);
        Assert.Empty(Assert.Single(_checks).SetUp);

        _browsers.Profile(HostBrowser.Edge, withExtension: true);
        _clock.Advance(BrowserHostWatch.Every - TimeSpan.FromSeconds(1));
        Assert.Single(_checks);
        Assert.Equal(HostState.NotSetUp, hosts.Read(HostBrowser.Edge).State);

        _clock.Advance(TimeSpan.FromSeconds(1));
        Assert.Equal([new HostChange(HostBrowser.Edge, HostOutcome.On)], _checks[^1].SetUp);
        Assert.Equal((HostState.Keypaste, _browsers.Program), (hosts.Read(HostBrowser.Edge).State, hosts.Read(HostBrowser.Edge).Program));
    }

    [Fact]
    public void A_check_with_nothing_changed_since_the_last_does_nothing()
    {
        _browsers.Profile(HostBrowser.Chrome, withExtension: true);
        using var watch = Watch(_browsers.Hosts());

        watch.Check();
        watch.Check();
        watch.Check();
        watch.Check();

        // The first check's own writes are a change once; nothing after.
        Assert.Equal(2, _checks.Count);
        Assert.Equal(HostOutcome.On, Assert.Single(_checks[0].SetUp).Outcome);
        Assert.Empty(_checks[1].SetUp);
    }

    [Fact]
    public void A_check_that_gave_up_runs_again_at_the_next_tick_with_nothing_changed()
    {
        _browsers.Profile(HostBrowser.Chrome, withExtension: true);
        var hosts = _browsers.Hosts();
        using var watch = Watch(hosts);
        Directory.CreateDirectory(Path.GetDirectoryName(_browsers.Choices)!);

        using (new FileStream(_browsers.Choices + ".lock", FileMode.OpenOrCreate, FileAccess.Write, FileShare.None))
        {
            watch.Check();
        }

        Assert.False(Assert.Single(_checks).Complete);
        Assert.Equal(HostState.NotSetUp, hosts.Read(HostBrowser.Chrome).State);

        watch.Check();

        Assert.Equal(HostOutcome.On, Assert.Single(_checks[^1].SetUp).Outcome);
        Assert.True(_checks[^1].Complete);
    }

    [Fact]
    public void A_check_whose_result_arrives_after_disposal_reaches_nobody()
    {
        _browsers.Profile(HostBrowser.Chrome, withExtension: true);
        var posted = new List<Action>();
        var watch = new BrowserHostWatch(_browsers.Hosts(), _clock, posted.Add);
        watch.Checked += _checks.Add;

        watch.Check();
        watch.Dispose();
        posted.ForEach(action => action());

        Assert.Single(posted);
        Assert.Empty(_checks);
    }

    [Fact]
    public void A_browser_turned_off_in_Settings_stays_off_through_the_next_checks()
    {
        _browsers.Profile(HostBrowser.Chromium, withExtension: true);
        var hosts = _browsers.Hosts();
        using var watch = Watch(hosts);
        watch.Check();
        var screen = new BrowserHostsViewModel(hosts, string.Empty);
        var chromium = screen.Rows.Single(row => row.Browser == HostBrowser.Chromium);
        Assert.Equal("On", chromium.Status);

        screen.ChangeCommand.Execute(chromium);
        watch.Check();
        _clock.Advance(BrowserHostWatch.Every);

        chromium = screen.Rows.Single(row => row.Browser == HostBrowser.Chromium);
        Assert.Equal(("Off", false), (chromium.Status, chromium.NeedsAttention));
        Assert.Equal(HostState.NotSetUp, hosts.Read(HostBrowser.Chromium).State);
        Assert.Empty(_checks[^1].SetUp);
    }

    [Fact]
    public void Settings_reads_the_browsers_again_after_a_check_but_not_while_a_replacement_waits_on_its_answer()
    {
        var hosts = _browsers.Hosts();
        _browsers.PlantOther(HostBrowser.Edge, "/opt/other/host");
        var screen = new BrowserHostsViewModel(hosts, string.Empty);
        _browsers.Profile(HostBrowser.Chromium, withExtension: true);
        using var watch = Watch(hosts);
        watch.Check();

        screen.ChangeCommand.Execute(screen.Rows.Single(row => row.Browser == HostBrowser.Edge));
        screen.Refresh();
        Assert.Equal("Not installed", screen.Rows.Single(row => row.Browser == HostBrowser.Chromium).Status);

        screen.CancelReplaceCommand.Execute(screen.Rows.Single(row => row.Browser == HostBrowser.Edge));
        screen.Refresh();
        Assert.Equal("On", screen.Rows.Single(row => row.Browser == HostBrowser.Chromium).Status);
    }

    [Fact]
    public void Once_disposed_it_checks_no_more()
    {
        var watch = Watch(_browsers.Hosts());
        watch.Start();
        watch.Dispose();

        _clock.Advance(BrowserHostWatch.Every * 2);
        watch.Check();

        Assert.Empty(_checks);
        Assert.Equal(0, _clock.PendingTimers);
    }

    private BrowserHostWatch Watch(BrowserHosts hosts)
    {
        var watch = new BrowserHostWatch(hosts, _clock, action => action());
        watch.Checked += _checks.Add;
        return watch;
    }
}
