using System.Text;
using System.Xml;
using System.Xml.Linq;
using Keypaste.Core.Login;
using Keypaste.Core.Processes;
using Microsoft.Win32;
using Xunit;

namespace Keypaste.Core.Tests.Login;

/// <summary>Each platform's open-at-login entry starts this app with no window, and turning it off removes it.</summary>
[Trait("Level", "Integration")]
public sealed class LoginItemTests : IDisposable
{
    private const string _macProgram = "/Applications/keypaste.app/Contents/MacOS/keypaste-app";

    private readonly string _home = Directory.CreateTempSubdirectory("keypaste-login-").FullName;

    private string AgentPath => Path.Combine(_home, "Library", "LaunchAgents", MacLaunchAgent.Label + ".plist");

    public void Dispose() => Directory.Delete(_home, recursive: true);

    [Fact]
    public void The_Windows_run_value_quotes_the_program_and_asks_for_the_background()
    {
        var key = new FakeRunKey();
        var item = new WindowsRunKey(key, new FakeApproval(), @"C:\Program Files\keypaste\keypaste-app.exe");

        Assert.False(item.IsEnabled);
        Assert.True(item.Enable());
        Assert.Equal("\"C:\\Program Files\\keypaste\\keypaste-app.exe\" --background", key.Values[WindowsRunKey.ValueName]);
        Assert.True(item.IsEnabled);

        Assert.True(item.Disable());
        Assert.Empty(key.Values);
        Assert.False(item.IsEnabled);
    }

    [Fact]
    public void A_run_value_naming_another_copy_reads_as_off_and_enabling_replaces_it()
    {
        var key = new FakeRunKey();
        key.Values[WindowsRunKey.ValueName] = "\"C:\\old\\keypaste-app.exe\" --background";
        var item = new WindowsRunKey(key, new FakeApproval(), @"C:\new\keypaste-app.exe");

        Assert.False(item.IsEnabled);
        Assert.True(item.Enable());
        Assert.True(item.IsEnabled);
    }

    [Fact]
    public void An_entry_for_another_copy_is_still_keypastes_entry_a_removal_takes_out_on_each_platform()
    {
        var key = new FakeRunKey();
        var (windows, mac, linux) = Items(key);
        Assert.All<ILoginItem>([windows, mac, linux], item => Assert.Equal(LoginEntry.None, item.Entry));

        Assert.True(new WindowsRunKey(key, new FakeApproval(), @"C:\old\keypaste-app.exe").Enable());
        Assert.True(new MacLaunchAgent(_home, "/old/key<paste>&app", new FakeApproval()).Enable());
        Assert.True(new XdgAutostart(Path.Combine(_home, "autostart"), "/old/key paste \"app\" 100%").Enable());

        Assert.All<ILoginItem>([windows, mac, linux], item => Assert.Equal((false, LoginEntry.Keypaste), (item.IsEnabled, item.Entry)));
        Assert.All<ILoginItem>([windows, mac, linux], item => Assert.True(item.Disable()));
        Assert.All<ILoginItem>([windows, mac, linux], item => Assert.Equal(LoginEntry.None, item.Entry));
    }

    [Fact]
    public void A_persons_own_entry_at_keypastes_place_is_not_keypastes_on_each_platform()
    {
        var key = new FakeRunKey();
        var (windows, mac, linux) = Items(key);
        Assert.True(key.Write(WindowsRunKey.ValueName, @"C:\tools\my-keypaste.cmd"));
        File.WriteAllText(mac.FilePath, mac.Document.Replace("<key>RunAtLoad</key>", "<key>KeepAlive</key><true/>\n  <key>RunAtLoad</key>", StringComparison.Ordinal));
        Directory.CreateDirectory(Path.GetDirectoryName(linux.FilePath)!);
        File.WriteAllText(linux.FilePath, linux.Document.Replace("Terminal=false", "Terminal=true", StringComparison.Ordinal));

        Assert.All<ILoginItem>([windows, mac, linux], item => Assert.Equal(LoginEntry.NotKeypaste, item.Entry));
        Assert.Equal(@"HKCU\Software\Microsoft\Windows\CurrentVersion\Run\keypaste", windows.Place);
        Assert.Equal((mac.FilePath, linux.FilePath), (mac.Place, linux.Place));
    }

    [Fact]
    public void A_value_Windows_turned_off_reads_as_off_and_enabling_turns_it_back_on()
    {
        var key = new FakeRunKey();
        var approval = new FakeApproval();
        var item = new WindowsRunKey(key, approval, @"C:\keypaste\keypaste-app.exe");
        Assert.True(item.Enable());

        approval.Disabled.Add(WindowsRunKey.ValueName);

        Assert.False(item.IsEnabled);
        Assert.True(item.Enable());
        Assert.Empty(approval.Disabled);
        Assert.True(item.IsEnabled);
    }

    [Fact]
    public void A_program_path_holding_a_quote_is_refused_on_Windows()
    {
        var key = new FakeRunKey();

        Assert.False(new WindowsRunKey(key, new FakeApproval(), "C:\\odd\"name\\keypaste-app.exe").Enable());
        Assert.Empty(key.Values);
    }

    [Fact]
    public void The_registry_run_key_writes_reads_and_deletes_under_the_current_user()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "The registry exists on Windows only.");

        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        var subKey = $@"Software\keypaste-tests\{Guid.NewGuid():n}";

        try
        {
            var item = new WindowsRunKey(new RegistryRunKey(subKey), new RegistryStartupApproval($@"{subKey}\Approved"), @"C:\keypaste\keypaste-app.exe");

            Assert.True(item.Enable());
            Assert.True(item.IsEnabled);

            // What Task Manager writes when it turns a startup app off: an odd first byte, then when.
            byte[] off = [3, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0];

            using (var approved = Registry.CurrentUser.CreateSubKey($@"{subKey}\Approved"))
            {
                approved.SetValue(WindowsRunKey.ValueName, off, RegistryValueKind.Binary);
            }

            Assert.False(item.IsEnabled);
            Assert.True(item.Enable());
            Assert.True(item.IsEnabled);
            Assert.True(item.Disable());
            Assert.False(item.IsEnabled);
            Assert.True(item.Disable());
        }
        finally
        {
            Registry.CurrentUser.DeleteSubKeyTree(subKey, throwOnMissingSubKey: false);
        }
    }

    [Fact]
    public void The_macOS_launch_agent_starts_the_program_in_the_background_at_load()
    {
        var program = "/Applications/key & paste.app/Contents/MacOS/keypaste-app";
        var item = new MacLaunchAgent(_home, program, new FakeApproval());

        Assert.False(item.IsEnabled);
        Assert.True(item.Enable());
        Assert.Equal(Path.Combine(_home, "Library", "LaunchAgents", "com.keypaste.app.plist"), item.FilePath);
        Assert.True(item.IsEnabled);

        List<XElement> plist;

        using (var reader = XmlReader.Create(item.FilePath, new XmlReaderSettings { DtdProcessing = DtdProcessing.Ignore }))
        {
            plist = [.. XDocument.Load(reader).Root!.Element("dict")!.Elements()];
        }

        string[] arguments = [.. After(plist, "ProgramArguments").Elements("string").Select(e => e.Value)];
        Assert.Equal(new[] { program, "--background" }, arguments);
        Assert.Equal("com.keypaste.app", After(plist, "Label").Value);
        Assert.Equal("true", After(plist, "RunAtLoad").Name.LocalName);

        if (!OperatingSystem.IsWindows())
        {
            var mode = File.GetUnixFileMode(item.FilePath);
            Assert.Equal(UnixFileMode.None, mode & (UnixFileMode.GroupWrite | UnixFileMode.OtherWrite));
        }

        Assert.True(item.Disable());
        Assert.False(File.Exists(item.FilePath));
        Assert.True(item.Disable());
    }

    [Fact]
    public void A_launch_agent_for_another_copy_reads_as_off()
    {
        Assert.True(new MacLaunchAgent(_home, "/old/keypaste-app", new FakeApproval()).Enable());

        Assert.False(new MacLaunchAgent(_home, "/new/keypaste-app", new FakeApproval()).IsEnabled);
    }

    [Theory]
    [InlineData("/Volumes/keypaste/keypaste.app/Contents/MacOS/keypaste-app")]
    [InlineData("/private/var/folders/x/AppTranslocation/0A1B/d/keypaste.app/Contents/MacOS/keypaste-app")]
    public void A_launch_agent_for_a_copy_on_a_disk_image_or_translocated_is_refused_and_not_written(string program)
    {
        var item = new MacLaunchAgent(_home, program, new FakeApproval());

        Assert.True(item.RunsFromTemporaryLocation);
        Assert.False(item.Enable());
        Assert.False(File.Exists(item.FilePath));
        Assert.False(item.IsEnabled);
        Assert.False(new MacLaunchAgent(_home, "/Applications/keypaste.app/Contents/MacOS/keypaste-app", new FakeApproval()).RunsFromTemporaryLocation);
    }

    [Fact]
    public void A_launch_agent_launchd_turned_off_reads_as_off_and_enabling_turns_it_back_on()
    {
        var approval = new FakeApproval();
        var item = new MacLaunchAgent(_home, "/Applications/keypaste.app/Contents/MacOS/keypaste-app", approval);
        Assert.True(item.Enable());

        approval.Disabled.Add(MacLaunchAgent.Label);

        Assert.False(item.IsEnabled);
        Assert.True(File.Exists(item.FilePath));
        Assert.True(item.Enable());
        Assert.Empty(approval.Disabled);
        Assert.True(item.IsEnabled);
    }

    [Fact]
    public void Launchds_switch_is_read_from_its_disabled_list_for_the_agent_alone_and_cleared_by_label()
    {
        var runner = new LaunchctlRunner(
            "disabled services = {\n\t\"com.apple.ScriptMenuApp\" => disabled\n\t\"com.keypaste.app.helper\" => disabled\n\t\"com.keypaste.app\" => enabled\n}\nlogin item associations = {\n}\n");
        var approval = new LaunchdApproval(runner, 501);

        Assert.False(approval.IsDisabled(MacLaunchAgent.Label));
        Assert.Equal(new[] { "/bin/launchctl", "print-disabled", "gui/501" }, runner.Calls[^1]);

        runner.Listing = "disabled services = {\n\t\"com.keypaste.app\" => disabled\n}\n";
        Assert.True(approval.IsDisabled(MacLaunchAgent.Label));

        runner.Listing = "disabled services = {\r\n\t\"com.keypaste.app\" => true\r\n}\r\n";
        Assert.True(approval.IsDisabled(MacLaunchAgent.Label));

        runner.Exit = 1;
        Assert.False(approval.IsDisabled(MacLaunchAgent.Label));

        runner.Exit = 0;
        Assert.True(approval.Clear(MacLaunchAgent.Label));
        Assert.Equal(new[] { "/bin/launchctl", "enable", "gui/501/com.keypaste.app" }, runner.Calls[^1]);
    }

    // S-0007: a launch agent naming a bundle since moved started nothing at login and Settings read it as off.
    [Fact]
    public void An_earlier_agent_naming_a_moved_bundle_moves_to_the_apps_login_item_and_its_file_goes()
    {
        var service = new FakeAppService();
        var approval = new FakeApproval();
        var item = Mac(service, approval);
        Assert.True(new MacLaunchAgent(_home, Path.Combine(_home, "Downloads", "key & paste.app", "Contents", "MacOS", "keypaste-app"), approval).Enable());
        Assert.False(item.IsEnabled);
        Assert.Equal(LoginEntry.Keypaste, item.Entry);

        Assert.True(item.KeepCurrent());

        Assert.Equal(1, service.Registers);
        Assert.True(item.IsEnabled);
        Assert.False(File.Exists(AgentPath), "the earlier agent was left beside the login item");
        Assert.Equal(MacLoginItem.LoginItemsPlace, item.Place);
        Assert.False(item.KeepCurrent());
        Assert.Equal(1, service.Registers);
    }

    [Fact]
    public void An_earlier_agent_stays_until_its_move_succeeds()
    {
        var service = new FakeAppService { Refuses = true };
        var approval = new FakeApproval();
        var item = Mac(service, approval);
        Assert.True(new MacLaunchAgent(_home, _macProgram, approval).Enable());
        var earlier = File.ReadAllBytes(AgentPath);

        Assert.False(item.KeepCurrent());

        Assert.Equal(earlier, File.ReadAllBytes(AgentPath));
        Assert.Equal(LoginEntry.Keypaste, item.Entry);
    }

    [Fact]
    public void An_earlier_agent_launchd_turned_off_is_removed_and_stays_off()
    {
        var service = new FakeAppService();
        var approval = new FakeApproval();
        var item = Mac(service, approval);
        Assert.True(new MacLaunchAgent(_home, Path.Combine(_home, "gone.app", "Contents", "MacOS", "keypaste-app"), approval).Enable());
        approval.Disabled.Add(MacLaunchAgent.Label);

        Assert.True(item.KeepCurrent());

        Assert.Equal(0, service.Registers);
        Assert.False(item.IsEnabled);
        Assert.False(File.Exists(AgentPath));
    }

    [Fact]
    public void An_agent_for_a_copy_that_exists_one_keypaste_did_not_write_or_a_start_from_a_disk_image_moves_nothing()
    {
        var other = Path.Combine(_home, "Other keypaste.app", "Contents", "MacOS", "keypaste-app");
        Directory.CreateDirectory(Path.GetDirectoryName(other)!);
        File.WriteAllText(other, string.Empty);
        var service = new FakeAppService();
        var approval = new FakeApproval();
        var item = Mac(service, approval);
        Assert.True(new MacLaunchAgent(_home, other, approval).Enable());

        Assert.False(item.KeepCurrent());
        Assert.True(File.Exists(AgentPath));

        var gone = new MacLaunchAgent(_home, Path.Combine(_home, "gone.app", "Contents", "MacOS", "keypaste-app"), approval);
        var persons = gone.Document.Replace("<string>Interactive</string>", "<string>Background</string>", StringComparison.Ordinal);
        File.WriteAllText(AgentPath, persons);

        Assert.False(item.KeepCurrent());
        Assert.Equal(persons, File.ReadAllText(AgentPath));
        Assert.Equal(LoginEntry.NotKeypaste, item.Entry);

        Assert.True(gone.Enable());
        const string OnTheImage = "/Volumes/keypaste/keypaste.app/Contents/MacOS/keypaste-app";
        var fromTheImage = new MacLoginItem(service, new MacLaunchAgent(_home, OnTheImage, approval), OnTheImage);

        Assert.False(fromTheImage.KeepCurrent());
        Assert.False(fromTheImage.Enable());
        Assert.True(File.Exists(AgentPath));
        Assert.Equal(0, service.Registers);
    }

    [Fact]
    public void The_apps_login_item_reads_macOSs_status_and_turning_it_off_removes_only_keypastes_agent()
    {
        var service = new FakeAppService { Approves = false };
        var approval = new FakeApproval();
        var item = Mac(service, approval);

        Assert.True(item.Enable());
        Assert.False(item.IsEnabled);
        Assert.True(item.AwaitsApproval);
        Assert.Equal(LoginEntry.Keypaste, item.Entry);

        service.Approves = true;
        Assert.True(item.Enable());
        Assert.True(item.IsEnabled);
        Assert.False(item.AwaitsApproval);

        Directory.CreateDirectory(Path.GetDirectoryName(AgentPath)!);
        File.WriteAllText(AgentPath, "<plist>the person's own</plist>");
        Assert.True(item.Disable());
        Assert.Equal(MacLoginStatus.NotRegistered, service.Status);
        Assert.True(File.Exists(AgentPath), "turning Open at login off removed a file keypaste did not write");

        Assert.True(new MacLaunchAgent(_home, _macProgram, approval).Enable());
        Assert.True(item.Disable());
        Assert.False(File.Exists(AgentPath));
        Assert.Equal(1, service.Unregisters);
    }

    [Fact]
    public void The_XDG_entry_quotes_the_program_for_the_desktop_entry_spec()
    {
        var directory = XdgAutostart.DirectoryFor(null, _home);
        var item = new XdgAutostart(directory, "/opt/key paste/$HOME/100%/a\"b\\c/keypaste-app");

        Assert.Equal(Path.Combine(_home, ".config", "autostart"), directory);
        Assert.False(item.IsEnabled);
        Assert.True(item.Enable());
        Assert.True(item.IsEnabled);

        var lines = File.ReadAllLines(Path.Combine(directory, "keypaste.desktop"));
        Assert.Equal("[Desktop Entry]", lines[0]);
        Assert.Contains("Type=Application", lines);
        Assert.Contains("Exec=\"/opt/key paste/\\\\$HOME/100%%/a\\\\\"b\\\\\\\\c/keypaste-app\" --background", lines);

        Assert.True(item.Disable());
        Assert.False(item.IsEnabled);
    }

    [Fact]
    public void An_XDG_entry_naming_a_moved_AppImage_is_re_pointed_to_this_one_and_reads_on()
    {
        var directory = XdgAutostart.DirectoryFor(null, _home);
        Assert.True(new XdgAutostart(directory, Path.Combine(_home, "Downloads", "key \"paste\" `$1` 100%\\.AppImage")).Enable());
        var moved = new XdgAutostart(directory, Path.Combine(_home, "Applications", "keypaste.AppImage"));
        Assert.False(moved.IsEnabled);

        Assert.True(moved.KeepCurrent());

        Assert.True(moved.IsEnabled);
        Assert.False(moved.KeepCurrent());
    }

    [Fact]
    public void An_XDG_entry_naming_another_copy_that_exists_or_one_keypaste_did_not_write_is_left_as_it_is()
    {
        var directory = XdgAutostart.DirectoryFor(null, _home);
        var other = Path.Combine(_home, "other.AppImage");
        File.WriteAllText(other, string.Empty);
        var item = new XdgAutostart(directory, Path.Combine(_home, "keypaste.AppImage"));
        Assert.True(new XdgAutostart(directory, other).Enable());
        var anotherCopys = File.ReadAllBytes(item.FilePath);

        Assert.False(item.KeepCurrent());
        Assert.Equal(anotherCopys, File.ReadAllBytes(item.FilePath));

        var persons = new XdgAutostart(directory, Path.Combine(_home, "gone.AppImage")).Document.Replace("Terminal=false", "Terminal=true", StringComparison.Ordinal);
        File.WriteAllText(item.FilePath, persons);

        Assert.False(item.KeepCurrent());
        Assert.Equal(persons, File.ReadAllText(item.FilePath));
        Assert.False(item.IsEnabled);
    }

    [Fact]
    public void The_XDG_directory_follows_an_absolute_config_home_only()
    {
        var config = Path.Combine(_home, "config");

        Assert.Equal(Path.Combine(config, "autostart"), XdgAutostart.DirectoryFor(config, _home));
        Assert.Equal(Path.Combine(_home, ".config", "autostart"), XdgAutostart.DirectoryFor("relative", _home));
    }

    [Fact]
    public void A_program_path_with_a_line_break_is_refused_on_Linux()
    {
        var item = new XdgAutostart(_home, "/opt/keypaste\n/keypaste-app");

        Assert.False(item.Enable());
        Assert.False(File.Exists(item.FilePath));
    }

    [Fact]
    public void Inside_an_AppImage_the_login_starts_the_image_and_not_its_mount()
    {
        var image = Path.Combine(_home, "keypaste.AppImage");
        var mount = Path.Combine(_home, "mount");
        var app = Path.Combine(mount, "usr", "bin");

        Assert.Equal(Path.GetFullPath(image), LoginItems.ProgramPath(Path.Combine(app, "keypaste-app"), app, image, mount));
        Assert.Equal("/usr/bin/keypaste-app", LoginItems.ProgramPath("/usr/bin/keypaste-app", "/usr/bin", image, mount));
        Assert.Null(LoginItems.ProgramPath(null, app, null, null));
    }

    [Fact]
    public void Only_the_background_flag_starts_without_a_window()
    {
        Assert.True(LoginItems.StartsInBackground(["keypaste-app", "--background"]));
        Assert.False(LoginItems.StartsInBackground(["keypaste-app"]));
        Assert.False(LoginItems.StartsInBackground(["keypaste-app", "--BACKGROUND"]));
    }

    private static XElement After(List<XElement> dict, string key) =>
        dict[dict.FindIndex(e => e.Name.LocalName == "key" && e.Value == key) + 1];

    private (WindowsRunKey Windows, MacLaunchAgent Mac, XdgAutostart Linux) Items(FakeRunKey key)
    {
        var mac = new MacLaunchAgent(_home, "/new/keypaste-app", new FakeApproval());
        Directory.CreateDirectory(Path.GetDirectoryName(mac.FilePath)!);
        return (new WindowsRunKey(key, new FakeApproval(), @"C:\new\keypaste-app.exe"), mac, new XdgAutostart(Path.Combine(_home, "autostart"), "/new/keypaste-app"));
    }

    private MacLoginItem Mac(FakeAppService service, FakeApproval approval) =>
        new(service, new MacLaunchAgent(_home, _macProgram, approval), _macProgram);

    /// <summary>macOS's login item for the app, as SMAppService answers for a signed bundle.</summary>
    private sealed class FakeAppService : IMacAppService
    {
        internal bool Refuses { get; init; }

        internal bool Approves { get; set; } = true;

        internal int Registers { get; private set; }

        internal int Unregisters { get; private set; }

        public MacLoginStatus Status { get; private set; } = MacLoginStatus.NotRegistered;

        public bool Register()
        {
            if (Refuses)
            {
                return false;
            }

            Registers++;
            Status = Approves ? MacLoginStatus.Enabled : MacLoginStatus.RequiresApproval;
            return true;
        }

        public bool Unregister()
        {
            Unregisters++;
            Status = MacLoginStatus.NotRegistered;
            return true;
        }
    }

    private sealed class FakeApproval : IStartupApproval
    {
        internal HashSet<string> Disabled { get; } = new(StringComparer.Ordinal);

        public bool IsDisabled(string name) => Disabled.Contains(name);

        public bool Clear(string name)
        {
            Disabled.Remove(name);
            return true;
        }
    }

    private sealed class LaunchctlRunner(string listing) : IProcessRunner
    {
        internal string Listing { get; set; } = listing;

        internal int Exit { get; set; }

        internal List<string[]> Calls { get; } = [];

        public ProcessResult Run(string fileName, IReadOnlyList<string> arguments, string? stdin, Encoding stdinEncoding, TimeSpan timeout)
        {
            Calls.Add([fileName, .. arguments]);
            return new ProcessResult(ToolFound: true, Exit, Listing, string.Empty);
        }
    }

    private sealed class FakeRunKey : IRunKey
    {
        internal Dictionary<string, string> Values { get; } = new(StringComparer.Ordinal);

        public string? Read(string name) => Values.GetValueOrDefault(name);

        public bool Write(string name, string value)
        {
            Values[name] = value;
            return true;
        }

        public bool Delete(string name)
        {
            Values.Remove(name);
            return true;
        }
    }
}
