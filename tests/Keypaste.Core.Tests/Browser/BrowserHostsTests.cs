using System.Text;
using System.Text.Json;
using Keypaste.Core.Browser;
using Keypaste.Core.Clients;
using Microsoft.Win32;
using Xunit;

namespace Keypaste.Core.Tests.Browser;

/// <summary>
/// keypaste turns itself on and off as each browser's host for its extension at the user-level place the browser reads, under
/// a temporary home and, on Windows, a throwaway registry branch, and touches only a manifest it wrote.
/// </summary>
[Trait("Level", "Integration")]
public sealed class BrowserHostsTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("keypaste-hosts-").FullName;
    private readonly string _registryRoot = $@"Software\keypaste-tests\{Guid.NewGuid():n}";
    private readonly HostPlaces _places;
    private readonly string _program;

    public BrowserHostsTests()
    {
        var variables = new Dictionary<string, string>
        {
            ["HOME"] = Path.Combine(_root, "home"),
            ["USERPROFILE"] = Path.Combine(_root, "home"),
            ["XDG_CONFIG_HOME"] = Path.Combine(_root, "config"),
            ["APPDATA"] = Path.Combine(_root, "roaming"),
            ["LOCALAPPDATA"] = Path.Combine(_root, "local"),
        };

        _places = HostPlaces.From(name => variables.GetValueOrDefault(name), McpClientMachine.CurrentPlatform, _registryRoot);
        _program = Path.Combine(_root, "bin", OperatingSystem.IsWindows() ? "keypaste.exe" : "keypaste");
        Directory.CreateDirectory(Path.GetDirectoryName(_program)!);
        File.WriteAllText(_program, string.Empty);
    }

    public void Dispose()
    {
        if (OperatingSystem.IsWindows())
        {
            Registry.CurrentUser.DeleteSubKeyTree(_registryRoot, throwOnMissingSubKey: false);
        }

        Directory.Delete(_root, recursive: true);
    }

    [Fact]
    public void Each_browser_reads_its_manifest_where_KeePassXC_writes_its_own_but_Brave_on_macOS_reads_Chromes_and_LibreWolf_Firefoxs()
    {
        string[] expected = McpClientMachine.CurrentPlatform switch
        {
            McpClientPlatform.Windows =>
            [
                @"local\keypaste\NativeMessagingHosts\com.keypaste.browser_chrome.json",
                @"local\keypaste\NativeMessagingHosts\com.keypaste.browser_chromium.json",
                @"local\keypaste\NativeMessagingHosts\com.keypaste.browser_edge.json",
                @"local\keypaste\NativeMessagingHosts\com.keypaste.browser_chrome.json",
                @"local\keypaste\NativeMessagingHosts\com.keypaste.browser_firefox.json",
                @"local\keypaste\NativeMessagingHosts\com.keypaste.browser_firefox.json",
            ],
            McpClientPlatform.MacOS =>
            [
                "home/Library/Application Support/Google/Chrome/NativeMessagingHosts/com.keypaste.browser.json",
                "home/Library/Application Support/Chromium/NativeMessagingHosts/com.keypaste.browser.json",
                "home/Library/Application Support/Microsoft Edge/NativeMessagingHosts/com.keypaste.browser.json",
                "home/Library/Application Support/Google/Chrome/NativeMessagingHosts/com.keypaste.browser.json",
                "home/Library/Application Support/Mozilla/NativeMessagingHosts/com.keypaste.browser.json",
                "home/Library/Application Support/Mozilla/NativeMessagingHosts/com.keypaste.browser.json",
            ],
            _ =>
            [
                "config/google-chrome/NativeMessagingHosts/com.keypaste.browser.json",
                "config/chromium/NativeMessagingHosts/com.keypaste.browser.json",
                "config/microsoft-edge/NativeMessagingHosts/com.keypaste.browser.json",
                "config/BraveSoftware/Brave-Browser/NativeMessagingHosts/com.keypaste.browser.json",
                "home/.mozilla/native-messaging-hosts/com.keypaste.browser.json",
                "home/.mozilla/native-messaging-hosts/com.keypaste.browser.json",
            ],
        };

        Assert.Equal(expected.Select(path => Path.Combine(_root, path)), HostPlaces.Browsers.Select(browser => _places.ManifestFile(browser)));

        if (McpClientMachine.CurrentPlatform == McpClientPlatform.Windows)
        {
            Assert.Equal(
                [
                    $@"{_registryRoot}\Google\Chrome\NativeMessagingHosts\com.keypaste.browser",
                    $@"{_registryRoot}\Chromium\NativeMessagingHosts\com.keypaste.browser",
                    $@"{_registryRoot}\Microsoft\Edge\NativeMessagingHosts\com.keypaste.browser",
                    $@"{_registryRoot}\Google\Chrome\NativeMessagingHosts\com.keypaste.browser",
                    $@"{_registryRoot}\Mozilla\NativeMessagingHosts\com.keypaste.browser",
                    $@"{_registryRoot}\Mozilla\NativeMessagingHosts\com.keypaste.browser",
                ],
                HostPlaces.Browsers.Select(_places.RegistryKey));
        }
    }

    [Fact]
    public void A_variable_that_is_not_an_absolute_folder_is_unset_so_nothing_is_written_against_the_working_directory()
    {
        var places = HostPlaces.From(_ => "relative", McpClientMachine.CurrentPlatform, _registryRoot);

        Assert.All(HostPlaces.Browsers, browser => Assert.Null(places.ManifestFile(browser)));
        Assert.Equal(HostOutcome.Failed, Hosts(places).TurnOn(HostBrowser.Chrome).Outcome);
    }

    [Fact]
    public void Turning_on_writes_a_manifest_allowing_only_keypastes_three_builds_and_naming_the_program()
    {
        var hosts = Hosts();

        foreach (var browser in HostPlaces.Browsers)
        {
            var change = hosts.TurnOn(browser);
            Assert.Contains(change.Outcome, new[] { HostOutcome.On, HostOutcome.Unchanged });
            var status = hosts.Read(browser);
            Assert.Equal((HostState.Keypaste, _program, ExtensionState.BrowserNotFound), (status.State, status.Program, status.Extension));
            Assert.Equal(Shared(browser), status.SharesWith);

            var manifest = JsonDocument.Parse(File.ReadAllBytes(_places.ManifestFile(browser)!)).RootElement;
            Assert.Equal(("com.keypaste.browser", _program, "stdio"), (manifest.GetProperty("name").GetString(), manifest.GetProperty("path").GetString(), manifest.GetProperty("type").GetString()));

            var firefoxAddOn = HostPlaces.RunsFirefoxAddOn(browser);
            string[] allowed = firefoxAddOn
                ? [.. manifest.GetProperty("allowed_extensions").EnumerateArray().Select(id => id.GetString()!)]
                : [.. manifest.GetProperty("allowed_origins").EnumerateArray().Select(id => id.GetString()!)];
            Assert.Equal(firefoxAddOn ? [BrowserIdentity.FirefoxAddOns.Caller] : [BrowserIdentity.ChromeWebStore.Caller, BrowserIdentity.EdgeAddOns.Caller], allowed);

            if (OperatingSystem.IsWindows())
            {
                using var key = Registry.CurrentUser.OpenSubKey(_places.RegistryKey(browser));
                Assert.Equal(_places.ManifestFile(browser), key?.GetValue(null));
            }
        }

        Assert.Equal(HostOutcome.Unchanged, hosts.TurnOn(HostBrowser.Chrome).Outcome);
    }

    [Fact]
    public void Turning_off_removes_keypastes_manifest_and_leaves_one_another_program_wrote_byte_for_byte()
    {
        var hosts = Hosts();
        Assert.Equal(HostOutcome.On, hosts.TurnOn(HostBrowser.Edge).Outcome);
        Assert.Equal(HostOutcome.Off, hosts.TurnOff(HostBrowser.Edge).Outcome);
        Assert.False(File.Exists(_places.ManifestFile(HostBrowser.Edge)));
        Assert.Equal(HostState.NotSetUp, hosts.Read(HostBrowser.Edge).State);
        Assert.Equal(HostOutcome.Unchanged, hosts.TurnOff(HostBrowser.Edge).Outcome);

        var other = PlantOther(HostBrowser.Firefox, "/opt/other/host");
        Assert.Equal(new HostChange(HostBrowser.Firefox, HostOutcome.LeftOther, Replaced: "/opt/other/host"), hosts.TurnOff(HostBrowser.Firefox));
        Assert.Equal(other, File.ReadAllBytes(OtherFile(HostBrowser.Firefox)));
        Assert.Equal((HostState.Other, "/opt/other/host"), Status(hosts, HostBrowser.Firefox));
    }

    [Fact]
    public void Turning_on_over_another_programs_manifest_leaves_it_unless_told_to_replace_it_then_names_the_program_it_replaced()
    {
        var hosts = Hosts();
        var other = PlantOther(HostBrowser.Chromium, "/opt/other/host");

        Assert.Equal(new HostChange(HostBrowser.Chromium, HostOutcome.LeftOther, Replaced: "/opt/other/host"), hosts.TurnOn(HostBrowser.Chromium));
        Assert.Equal(other, File.ReadAllBytes(OtherFile(HostBrowser.Chromium)));

        Assert.Equal(new HostChange(HostBrowser.Chromium, HostOutcome.On, Replaced: "/opt/other/host"), hosts.TurnOn(HostBrowser.Chromium, replace: true));
        Assert.Equal((HostState.Keypaste, _program), Status(hosts, HostBrowser.Chromium));
    }

    [Fact]
    public void The_check_sets_up_each_browser_the_extension_is_installed_in_and_no_other()
    {
        var hosts = Keeping();
        Assert.Empty(hosts.SetUpFound().SetUp);

        ChromiumProfile(HostBrowser.Edge, BrowserIdentity.EdgeAddOns.Id);
        ChromiumProfile(HostBrowser.Chromium, "someotherextensionidaaaaaaaaaaa");
        FirefoxProfile(HostBrowser.LibreWolf, withAddOn: true);

        var check = hosts.SetUpFound();

        Assert.Equal([new HostChange(HostBrowser.Edge, HostOutcome.On), new HostChange(HostBrowser.Firefox, HostOutcome.On)], check.SetUp);
        Assert.Empty(check.TakenOver);
        Assert.Equal((HostState.Keypaste, _program), Status(hosts, HostBrowser.Edge));
        Assert.Equal((HostState.Keypaste, _program), Status(hosts, HostBrowser.LibreWolf));
        Assert.Equal((HostState.NotSetUp, null), Status(hosts, HostBrowser.Chromium));
        Assert.Empty(hosts.SetUpFound().SetUp);
        Assert.Equal(
            ["[[browsers]]", "set_up = [\"edge\", \"firefox\", \"librewolf\"]", "off = []"],
            File.ReadAllLines(Choices).Where(line => line.Length > 0 && !line.StartsWith('#')));
    }

    [Fact]
    public void A_browser_turned_off_stays_off_through_the_check_until_turned_on()
    {
        var hosts = Keeping();
        ChromiumProfile(HostBrowser.Chrome, BrowserIdentity.ChromeWebStore.Id);
        Assert.Equal(HostOutcome.On, Assert.Single(hosts.SetUpFound().SetUp).Outcome);

        Assert.Equal(HostOutcome.Off, hosts.TurnOff(HostBrowser.Chrome).Outcome);
        Assert.Empty(hosts.SetUpFound().SetUp);
        Assert.Equal((HostState.NotSetUp, true), (hosts.Read(HostBrowser.Chrome).State, hosts.Read(HostBrowser.Chrome).TurnedOff));
        Assert.Equal(!OperatingSystem.IsLinux(), hosts.Read(HostBrowser.Brave).TurnedOff);

        Assert.Equal(HostOutcome.On, hosts.TurnOn(HostBrowser.Chrome).Outcome);
        Assert.False(hosts.Read(HostBrowser.Chrome).TurnedOff);
        Assert.Equal(HostOutcome.Off, hosts.TurnOff(HostBrowser.Chrome).Outcome);
        Assert.Empty(Keeping().SetUpFound().SetUp);
    }

    [Fact]
    public void The_check_never_replaces_another_program_and_says_once_that_it_took_keypastes_place()
    {
        var hosts = Keeping();
        FirefoxProfile(HostBrowser.Firefox, withAddOn: true);
        ChromiumProfile(HostBrowser.Edge, BrowserIdentity.EdgeAddOns.Id);
        var before = PlantOther(HostBrowser.Edge, "/opt/other/host");

        Assert.Equal([new HostChange(HostBrowser.Firefox, HostOutcome.On)], hosts.SetUpFound().SetUp);
        Assert.Equal(before, File.ReadAllBytes(OtherFile(HostBrowser.Edge)));

        PlantOther(HostBrowser.Firefox, "/opt/other/firefox-host");
        var check = hosts.SetUpFound();

        var taken = Assert.Single(check.TakenOver);
        Assert.Equal((HostBrowser.Firefox, HostState.Other, "/opt/other/firefox-host"), (taken.Browser, taken.State, taken.Program));
        Assert.Empty(check.SetUp);
        Assert.Empty(hosts.SetUpFound().TakenOver);
        Assert.Equal((HostState.Other, "/opt/other/firefox-host"), Status(hosts, HostBrowser.Firefox));
    }

    [Theory]
    [InlineData("[[browsers]]\nset_up = \"chrome\"\n")]
    [InlineData("[[browsers]]\noff = [\"Chrome\"]\n")]
    [InlineData("[[browsers]]\noff = [\"safari\"]\n")]
    [InlineData("[[browsers]]\nturned_off = [\"chrome\"]\n")]
    [InlineData("[[hosts]]\noff = [\"chrome\"]\n")]
    [InlineData("[[browsers]]\noff = []\n\n[[browsers]]\noff = [\"chrome\"]\n")]
    public void A_choices_file_holding_anything_it_never_holds_is_unreadable_not_nothing_turned_off(string text)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Choices)!);
        File.WriteAllText(Choices, text);

        Assert.Null(BrowserHostChoices.Load(Choices));
    }

    [Fact]
    public void A_choices_file_with_only_its_comments_or_nothing_set_turns_nothing_off()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Choices)!);
        File.WriteAllText(Choices, "# a comment\n");
        Assert.True(BrowserHostChoices.None.Holds(BrowserHostChoices.Load(Choices)!));

        File.WriteAllText(Choices, "[[browsers]]\noff = [\"chrome\", \"brave\"]\n");
        Assert.Equal(new HashSet<HostBrowser> { HostBrowser.Chrome, HostBrowser.Brave }, BrowserHostChoices.Load(Choices)!.TurnedOff);
    }

    [Fact]
    public void A_change_tried_while_a_check_runs_fails_and_never_loses_the_persons_off()
    {
        ChromiumProfile(HostBrowser.Chrome, BrowserIdentity.ChromeWebStore.Id);
        ChromiumProfile(HostBrowser.Edge, BrowserIdentity.EdgeAddOns.Id);
        var terminal = Keeping();
        Assert.Equal(HostOutcome.On, terminal.TurnOn(HostBrowser.Chrome).Outcome);
        HostChange? offMidCheck = null;

        // The check has read browser-hosts.toml and is writing Edge's manifest when a terminal turns Chrome off.
        var app = new BrowserHosts(
            _places,
            OperatingSystem.IsWindows() ? new RegistryHostKeys() : null,
            new HostProgram(_program, () =>
            {
                offMidCheck ??= terminal.TurnOff(HostBrowser.Chrome);
                return null;
            }),
            Choices);
        var check = app.SetUpFound();

        Assert.Equal(HostOutcome.Failed, offMidCheck!.Outcome);
        Assert.True(check.Complete);
        Assert.Equal(HostState.Keypaste, terminal.Read(HostBrowser.Chrome).State);

        Assert.Equal(HostOutcome.Off, terminal.TurnOff(HostBrowser.Chrome).Outcome);
        app.SetUpFound();
        Assert.Equal((HostState.NotSetUp, true), (terminal.Read(HostBrowser.Chrome).State, terminal.Read(HostBrowser.Chrome).TurnedOff));
    }

    [Fact]
    public void While_another_keypaste_holds_the_choices_nothing_is_set_up_or_changed()
    {
        ChromiumProfile(HostBrowser.Chrome, BrowserIdentity.ChromeWebStore.Id);
        Directory.CreateDirectory(Path.GetDirectoryName(Choices)!);
        var hosts = Keeping();

        using (new FileStream(Choices + ".lock", FileMode.OpenOrCreate, FileAccess.Write, FileShare.None))
        {
            var busy = hosts.SetUpFound();
            Assert.Equal((false, $"{Choices} is held by another keypaste"), (busy.Complete, busy.GaveUp));
            Assert.Empty(busy.SetUp);
            Assert.Equal(
                new HostChange(HostBrowser.Edge, HostOutcome.Failed, Reason: "another keypaste is changing the browsers' settings"),
                hosts.TurnOn(HostBrowser.Edge, waits: false));
            Assert.False(File.Exists(_places.ManifestFile(HostBrowser.Chrome)));
        }

        Assert.Equal(HostOutcome.On, Assert.Single(hosts.SetUpFound().SetUp).Outcome);
    }

    [Fact]
    public void A_manifest_another_program_writes_while_the_check_writes_is_left()
    {
        ChromiumProfile(HostBrowser.Chromium, BrowserIdentity.ChromeWebStore.Id);
        var hosts = new BrowserHosts(
            _places,
            OperatingSystem.IsWindows() ? new RegistryHostKeys() : null,
            new HostProgram(_program, () =>
            {
                PlantOther(HostBrowser.Chromium, "/opt/other/host");
                return null;
            }),
            Choices);

        var check = hosts.SetUpFound();

        Assert.Empty(check.SetUp);
        Assert.Equal((HostState.Other, "/opt/other/host"), Status(hosts, HostBrowser.Chromium));
        Assert.Equal(HostOutcome.LeftOther, hosts.TurnOn(HostBrowser.Chromium).Outcome);
    }

    [Fact]
    public void Replacing_replaces_only_the_program_the_person_saw()
    {
        var hosts = Keeping();
        PlantOther(HostBrowser.Edge, "/opt/other/now");

        Assert.Equal(new HostChange(HostBrowser.Edge, HostOutcome.LeftOther, Replaced: "/opt/other/now"), hosts.TurnOn(HostBrowser.Edge, replace: true, replacing: "/opt/other/seen"));
        Assert.Equal((HostState.Other, "/opt/other/now"), Status(hosts, HostBrowser.Edge));

        Assert.Equal(HostOutcome.On, hosts.TurnOn(HostBrowser.Edge, replace: true, replacing: "/opt/other/now").Outcome);
    }

    [Fact]
    public void A_terminals_check_says_a_takeover_and_leaves_it_for_the_app_to_say()
    {
        FirefoxProfile(HostBrowser.Firefox, withAddOn: true);
        var hosts = Keeping();
        hosts.SetUpFound();
        PlantOther(HostBrowser.Firefox, "/opt/other/host");

        Assert.Equal(HostBrowser.Firefox, Assert.Single(hosts.SetUpFound(forgetsTaken: false).TakenOver).Browser);
        Assert.Equal(HostBrowser.Firefox, Assert.Single(hosts.SetUpFound().TakenOver).Browser);
        Assert.Empty(hosts.SetUpFound().TakenOver);
    }

    [Fact]
    public void A_manifest_that_cannot_be_read_says_no_takeover_until_it_can()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Unix file modes make the file unreadable.");

        if (OperatingSystem.IsWindows())
        {
            return;
        }

        FirefoxProfile(HostBrowser.Firefox, withAddOn: true);
        var hosts = Keeping();
        hosts.SetUpFound();
        PlantOther(HostBrowser.Firefox, "/opt/other/host");
        var manifest = _places.ManifestFile(HostBrowser.Firefox)!;
        File.SetUnixFileMode(manifest, UnixFileMode.None);

        try
        {
            var unsure = hosts.SetUpFound();
            Assert.Empty(unsure.TakenOver);
            Assert.Equal($"Firefox's manifest, {manifest}, could not be read", unsure.GaveUp);
        }
        finally
        {
            File.SetUnixFileMode(manifest, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }

        Assert.Single(hosts.SetUpFound().TakenOver);
    }

    [Fact]
    public void A_takeover_is_said_once_it_can_be_kept_and_not_at_every_check_before()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Unix folder modes make the choices unwritable.");

        if (OperatingSystem.IsWindows())
        {
            return;
        }

        FirefoxProfile(HostBrowser.Firefox, withAddOn: true);
        var hosts = Keeping();
        hosts.SetUpFound();
        PlantOther(HostBrowser.Firefox, "/opt/other/host");
        var folder = Path.GetDirectoryName(Choices)!;
        File.SetUnixFileMode(folder, UnixFileMode.UserRead | UnixFileMode.UserExecute);

        try
        {
            Assert.Empty(hosts.SetUpFound().TakenOver);
            Assert.Empty(hosts.SetUpFound().TakenOver);
        }
        finally
        {
            File.SetUnixFileMode(folder, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }

        Assert.Single(hosts.SetUpFound().TakenOver);
        Assert.Empty(hosts.SetUpFound().TakenOver);
    }

    [Fact]
    public void On_Windows_a_key_naming_keypastes_own_file_that_is_gone_is_not_set_up_and_is_repaired()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Only Windows looks up manifests in the registry.");

        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        ChromiumProfile(HostBrowser.Edge, BrowserIdentity.EdgeAddOns.Id);
        var hosts = Keeping();
        Assert.Equal(HostOutcome.On, Assert.Single(hosts.SetUpFound().SetUp).Outcome);
        File.Delete(_places.ManifestFile(HostBrowser.Edge)!);

        Assert.Equal((HostState.NotSetUp, null), Status(hosts, HostBrowser.Edge));
        var check = hosts.SetUpFound();

        Assert.Empty(check.TakenOver);
        Assert.Equal([new HostChange(HostBrowser.Edge, HostOutcome.On)], check.SetUp);
        Assert.Equal((HostState.Keypaste, _program), Status(hosts, HostBrowser.Edge));

        File.Delete(_places.ManifestFile(HostBrowser.Edge)!);
        Assert.Equal(HostOutcome.Off, hosts.TurnOff(HostBrowser.Edge).Outcome);
        Assert.Null(Registry.CurrentUser.OpenSubKey(_places.RegistryKey(HostBrowser.Edge)));
    }

    [Fact]
    public void A_choices_file_that_cannot_be_read_sets_nothing_up_and_is_left_as_it_is()
    {
        ChromiumProfile(HostBrowser.Chrome, BrowserIdentity.ChromeWebStore.Id);
        Directory.CreateDirectory(Path.GetDirectoryName(Choices)!);
        File.WriteAllText(Choices, "off = [\n");
        var hosts = Keeping();

        var unread = hosts.SetUpFound();
        Assert.Equal((false, $"{Choices} could not be read"), (unread.Complete, unread.GaveUp));
        Assert.Empty(unread.SetUp);
        Assert.Equal(HostOutcome.On, hosts.TurnOn(HostBrowser.Chrome).Outcome);
        Assert.Equal("off = [\n", File.ReadAllText(Choices));
        Assert.False(hosts.Read(HostBrowser.Chrome).TurnedOff);
    }

    [Fact]
    public void The_glance_changes_only_when_what_the_check_reads_does()
    {
        var hosts = Keeping();
        var first = hosts.Glance();
        Assert.Equal(first, hosts.Glance());

        ChromiumProfile(HostBrowser.Chrome, "someotherextensionidaaaaaaaaaaa");
        var profiled = hosts.Glance();
        Assert.NotEqual(first, profiled);

        ChromiumProfile(HostBrowser.Chrome, BrowserIdentity.ChromeWebStore.Id);
        var installed = hosts.Glance();
        Assert.NotEqual(profiled, installed);

        hosts.SetUpFound();
        var setUp = hosts.Glance();
        Assert.NotEqual(installed, setUp);
        Assert.Equal(setUp, hosts.Glance());
    }

    [Fact]
    public void A_manifest_naming_a_keypaste_that_is_gone_reads_as_missing_and_keeping_current_re_points_it_alone()
    {
        var gone = Path.Combine(_root, "gone", "keypaste");
        Hosts(new HostProgram(gone)).TurnOn(HostBrowser.Chrome);
        PlantOther(HostBrowser.Firefox, "/opt/other/host");
        var hosts = Hosts();

        Assert.Equal((HostState.KeypasteMissing, gone), Status(hosts, HostBrowser.Chrome));
        Assert.Equal([HostBrowser.Chrome], hosts.KeepCurrent());
        Assert.Equal((HostState.Keypaste, _program), Status(hosts, HostBrowser.Chrome));
        Assert.Equal((HostState.Other, "/opt/other/host"), Status(hosts, HostBrowser.Firefox));
        Assert.Equal((HostState.NotSetUp, null), Status(hosts, HostBrowser.Edge));
        Assert.Empty(hosts.KeepCurrent());
    }

    [Fact]
    public void Keeping_current_re_points_another_bundles_keypaste_and_leaves_a_terminals_own()
    {
        var bundled = Path.Combine(_root, "Old.app", "Contents", "MacOS", "keypaste");
        var own = Path.Combine(_root, "own", "keypaste");

        foreach (var program in new[] { bundled, own })
        {
            Directory.CreateDirectory(Path.GetDirectoryName(program)!);
            File.WriteAllText(program, string.Empty);
        }

        Hosts(new HostProgram(bundled)).TurnOn(HostBrowser.Chrome);
        Hosts(new HostProgram(own)).TurnOn(HostBrowser.Edge);

        Assert.Equal(OperatingSystem.IsWindows() ? [] : [HostBrowser.Chrome], Hosts().KeepCurrent());
        Assert.Equal((HostState.Keypaste, own), Status(Hosts(), HostBrowser.Edge));
    }

    [Fact]
    public void A_program_named_by_a_relative_path_is_refused_since_no_browser_starts_one() =>
        Assert.Throws<ArgumentException>(() => Hosts(new HostProgram(Path.Combine("artifacts", "keypaste"))));

    [Fact]
    public void A_program_that_cannot_be_made_writes_no_manifest()
    {
        var hosts = Hosts(new HostProgram(_program, () => "~/.local/bin/keypaste could not be made"));

        Assert.Equal(new HostChange(HostBrowser.Chrome, HostOutcome.Failed, Reason: "~/.local/bin/keypaste could not be made"), hosts.TurnOn(HostBrowser.Chrome));
        Assert.False(File.Exists(_places.ManifestFile(HostBrowser.Chrome)));
    }

    [Fact]
    public void On_Windows_Brave_reads_Chromes_key_so_the_two_turn_on_and_off_together()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Only Windows looks up manifests in the registry.");

        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        var hosts = Hosts();
        Assert.Equal([HostBrowser.Brave], hosts.Read(HostBrowser.Chrome).SharesWith);
        Assert.Equal(HostOutcome.On, hosts.TurnOn(HostBrowser.Brave).Outcome);
        Assert.Equal(HostState.Keypaste, hosts.Read(HostBrowser.Chrome).State);
        Assert.Equal(HostOutcome.Off, hosts.TurnOff(HostBrowser.Chrome).Outcome);
        Assert.Equal(HostState.NotSetUp, hosts.Read(HostBrowser.Brave).State);
        Assert.Null(Registry.CurrentUser.OpenSubKey(_places.RegistryKey(HostBrowser.Chrome)));
    }

    [Fact]
    public void The_extension_is_found_in_any_profile_and_a_browser_with_no_profiles_is_not_found()
    {
        var hosts = Hosts();
        Assert.All(HostPlaces.Browsers, browser => Assert.Equal(ExtensionState.BrowserNotFound, hosts.Read(browser).Extension));

        var chrome = _places.ProfileFolders(HostBrowser.Chrome)[0];
        Directory.CreateDirectory(Path.Combine(chrome, "Default", "Extensions", "someotherextensionidaaaaaaaaaaa"));
        Assert.Equal(ExtensionState.NotFound, hosts.Read(HostBrowser.Chrome).Extension);
        Directory.CreateDirectory(Path.Combine(chrome, "Profile 2", "Extensions", BrowserIdentity.ChromeWebStore.Id, "1.0.0_0"));
        Assert.Equal(ExtensionState.Installed, hosts.Read(HostBrowser.Chrome).Extension);

        var edge = _places.ProfileFolders(HostBrowser.Edge)[0];
        Directory.CreateDirectory(Path.Combine(edge, "Default", "Extensions", BrowserIdentity.EdgeAddOns.Id));
        Assert.Equal(ExtensionState.Installed, hosts.Read(HostBrowser.Edge).Extension);

        var firefox = Path.Combine(_places.ProfileFolders(HostBrowser.Firefox)[0], "abcd1234.default-release");
        Directory.CreateDirectory(firefox);
        File.WriteAllText(Path.Combine(firefox, "prefs.js"), string.Empty);
        Assert.Equal(ExtensionState.NotFound, hosts.Read(HostBrowser.Firefox).Extension);
        Directory.CreateDirectory(Path.Combine(firefox, "extensions"));
        File.WriteAllText(Path.Combine(firefox, "extensions", BrowserIdentity.FirefoxAddOns.Id + ".xpi"), string.Empty);
        Assert.Equal(ExtensionState.Installed, hosts.Read(HostBrowser.Firefox).Extension);
    }

    [Fact]
    public void LibreWolf_reads_Firefoxs_manifest_so_the_two_turn_on_and_off_together_and_allow_Firefoxs_add_on()
    {
        var hosts = Hosts();
        Assert.Equal([HostBrowser.LibreWolf], hosts.Read(HostBrowser.Firefox).SharesWith);
        Assert.Equal([HostBrowser.Firefox], hosts.Read(HostBrowser.LibreWolf).SharesWith);

        Assert.Equal(HostOutcome.On, hosts.TurnOn(HostBrowser.LibreWolf).Outcome);

        Assert.Equal(HostState.Keypaste, hosts.Read(HostBrowser.Firefox).State);
        using var manifest = JsonDocument.Parse(File.ReadAllBytes(ManifestRead(HostBrowser.LibreWolf)));
        Assert.Equal(BrowserIdentity.FirefoxAddOns.Caller, manifest.RootElement.GetProperty("allowed_extensions").EnumerateArray().Single().GetString());
        Assert.Equal(HostOutcome.Off, hosts.TurnOff(HostBrowser.Firefox).Outcome);
        Assert.Equal(HostState.NotSetUp, hosts.Read(HostBrowser.LibreWolf).State);
    }

    [Fact]
    public void LibreWolfs_add_on_is_found_in_LibreWolfs_own_profiles_where_LibreWolf_keeps_them()
    {
        string[] expected = McpClientMachine.CurrentPlatform switch
        {
            McpClientPlatform.Windows => [@"roaming\librewolf\Profiles"],
            McpClientPlatform.MacOS => ["home/Library/Application Support/librewolf/Profiles"],
            _ => ["home/.librewolf", "config/librewolf/librewolf"],
        };
        Assert.Equal(expected.Select(path => Path.Combine(_root, path)), _places.ProfileFolders(HostBrowser.LibreWolf));

        var hosts = Hosts();
        var profile = Path.Combine(_places.ProfileFolders(HostBrowser.LibreWolf)[^1], "zixesjok.default-release");
        Directory.CreateDirectory(Path.Combine(profile, "extensions"));
        File.WriteAllText(Path.Combine(profile, "prefs.js"), string.Empty);
        Assert.Equal(ExtensionState.NotFound, hosts.Read(HostBrowser.LibreWolf).Extension);
        Assert.Equal(ExtensionState.BrowserNotFound, hosts.Read(HostBrowser.Firefox).Extension);

        File.WriteAllText(Path.Combine(profile, "extensions", BrowserIdentity.FirefoxAddOns.Id + ".xpi"), string.Empty);
        Assert.Equal(ExtensionState.Installed, hosts.Read(HostBrowser.LibreWolf).Extension);
    }

    // The manifest file a browser reads: named by the key on Windows, else where keypaste writes it.
    private string ManifestRead(HostBrowser browser) =>
        OperatingSystem.IsWindows()
            ? (string)Registry.CurrentUser.OpenSubKey(_places.RegistryKey(browser))!.GetValue(null)!
            : _places.ManifestFile(browser)!;

    private static (HostState, string?) Status(BrowserHosts hosts, HostBrowser browser) => hosts.Read(browser) is var status ? (status.State, status.Program) : default;

    private IReadOnlyList<HostBrowser> Shared(HostBrowser browser) => [.. _places.SharingSlot(browser).Where(other => other != browser)];

    private string Choices => Path.Combine(_root, "keypaste-home", "browser-hosts.toml");

    private BrowserHosts Keeping() => new(_places, OperatingSystem.IsWindows() ? new RegistryHostKeys() : null, new HostProgram(_program), Choices);

    private void ChromiumProfile(HostBrowser browser, string extension) =>
        Directory.CreateDirectory(Path.Combine(_places.ProfileFolders(browser)[0], "Default", "Extensions", extension));

    private void FirefoxProfile(HostBrowser browser, bool withAddOn)
    {
        var profile = Path.Combine(_places.ProfileFolders(browser)[0], "abcd1234.default-release");
        Directory.CreateDirectory(Path.Combine(profile, "extensions"));
        File.WriteAllText(Path.Combine(profile, "prefs.js"), string.Empty);

        if (withAddOn)
        {
            File.WriteAllText(Path.Combine(profile, "extensions", BrowserIdentity.FirefoxAddOns.Id + ".xpi"), string.Empty);
        }
    }

    private BrowserHosts Hosts(HostProgram? program = null) => Hosts(_places, program);

    private BrowserHosts Hosts(HostPlaces places, HostProgram? program = null) =>
        new(places, OperatingSystem.IsWindows() ? new RegistryHostKeys() : null, program ?? new HostProgram(_program));

    // Another program's manifest, where the browser looks: its own file named by the key on Windows.
    private string OtherFile(HostBrowser browser) =>
        OperatingSystem.IsWindows() ? Path.Combine(_root, "other", $"{browser}.json") : _places.ManifestFile(browser)!;

    private byte[] PlantOther(HostBrowser browser, string program)
    {
        var bytes = Encoding.UTF8.GetBytes($"{{\"name\":\"com.keypaste.browser\",\"description\":\"another\",\"path\":\"{program}\",\"type\":\"stdio\",\"allowed_origins\":[]}}");
        var file = OtherFile(browser);
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllBytes(file, bytes);

        if (OperatingSystem.IsWindows())
        {
            using var key = Registry.CurrentUser.CreateSubKey(_places.RegistryKey(browser));
            key.SetValue(null, file);
        }

        return bytes;
    }
}
