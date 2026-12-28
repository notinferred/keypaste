using System.Text;
using System.Xml;
using System.Xml.Linq;
using Keypaste.Core.Install;
using Keypaste.Core.Login;
using Keypaste.Core.Processes;
using Microsoft.Win32;
using Xunit;

namespace Keypaste.Core.Tests.Login;

/// <summary>Each platform's login entry identifies the start, and turning it off removes it.</summary>
[Trait("Level", "Integration")]
public sealed class LoginItemTests : IDisposable
{
    private const string _macProgram = "/Applications/keypaste.app/Contents/MacOS/keypaste-app";

    private readonly string _home = Directory.CreateTempSubdirectory("keypaste-login-").FullName;

    private string AgentPath => Path.Combine(_home, "Library", "LaunchAgents", MacLaunchAgent.Label + ".plist");

    public void Dispose() => Directory.Delete(_home, recursive: true);

    private LoginChange FirstStart(ILoginItem login) =>
        LoginDefault.Apply(_home, new InstallRoute(InstalledBy.Apt, null, null), login);

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void The_default_never_clears_Windows_switch_even_without_a_Run_value(bool disabled)
    {
        var key = new FakeRunKey();
        var approval = new FakeApproval();
        if (disabled)
        {
            approval.Disabled.Add(WindowsRunKey.ValueName);
        }

        var login = new WindowsRunKey(key, approval, @"C:\keypaste\keypaste-app.exe");
        Assert.Equal(disabled ? LoginChange.Unchanged : LoginChange.Added, FirstStart(login));
        Assert.Equal(!disabled, login.IsEnabled);
        Assert.Equal(!disabled, key.Values.ContainsKey(WindowsRunKey.ValueName));
        Assert.Equal(0, approval.Clears);
        approval.Disabled.Clear();
        Assert.True(login.Disable());
        Assert.Equal(LoginChange.Unchanged, FirstStart(login));
        Assert.Empty(key.Values);
    }

    [Fact]
    public void A_Windows_policy_refusal_does_not_write_or_try_again()
    {
        var key = new FakeRunKey { IsAllowed = false };
        var login = new WindowsRunKey(key, new FakeApproval(), @"C:\keypaste\keypaste-app.exe");
        Assert.Equal(LoginChange.Refused, FirstStart(login));
        key.IsAllowed = true;
        Assert.Equal(LoginChange.Unchanged, FirstStart(login));
        Assert.Empty(key.Values);
    }

    [Theory]
    [InlineData(MacLoginStatus.Enabled)]
    [InlineData(MacLoginStatus.RequiresApproval)]
    [InlineData(MacLoginStatus.Unavailable)]
    public void Only_a_known_unregistered_Mac_app_can_be_registered(MacLoginStatus status)
    {
        var service = new FakeAppService { Status = status };
        var item = Mac(service, new FakeApproval());
        Assert.NotEqual(LoginChange.Added, FirstStart(item));
        service.Status = MacLoginStatus.NotRegistered;
        Assert.Equal(LoginChange.Unchanged, FirstStart(item));
        Assert.Equal(0, service.Registers);
    }

    [Theory]
    [InlineData(MacLoginStatus.NotFound)]
    [InlineData(MacLoginStatus.NotRegistered)]
    public void A_Mac_app_registered_never_or_earlier_is_registered_once(MacLoginStatus status)
    {
        var service = new FakeAppService { Status = status };
        var item = Mac(service, new FakeApproval());
        Assert.Equal(LoginChange.Added, FirstStart(item));
        Assert.True(item.IsEnabled);
        Assert.True(item.Disable());
        Assert.Equal(LoginChange.Unchanged, FirstStart(item));
        Assert.Equal(1, service.Registers);
    }

    [Fact]
    public void A_Mac_that_needs_approval_registers_once_and_never_opens_System_Settings()
    {
        var service = new FakeAppService { Approves = false };
        var item = Mac(service, new FakeApproval());
        Assert.Equal(LoginChange.Added, FirstStart(item));
        Assert.True(item.AwaitsApproval);
        Assert.True(item.Disable());
        Assert.Equal(LoginChange.Unchanged, FirstStart(item));
        Assert.Equal(1, service.Registers);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_disabled_earlier_agent_stays_off_even_if_its_file_is_gone(bool file)
    {
        var service = new FakeAppService();
        var approval = new FakeApproval();
        var item = Mac(service, approval);
        if (file)
        {
            Assert.True(new MacLaunchAgent(_home, _macProgram, approval).Enable());
        }

        approval.Disabled.Add(MacLaunchAgent.Label);
        Assert.Equal(LoginChange.Unchanged, FirstStart(item));
        Assert.False(File.Exists(AgentPath));
        Assert.Equal(LoginChange.Unchanged, FirstStart(item));
        Assert.Equal(0, service.Registers);
        Assert.Equal(0, approval.Clears);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(0)]
    public void An_unanswered_launchd_query_is_no_permission_to_register(int exit)
    {
        var runner = new LaunchctlRunner(string.Empty) { Exit = exit };
        var agent = new MacLaunchAgent(_home, _macProgram, new LaunchdApproval(runner, 501));
        var service = new FakeAppService();
        var login = new MacLoginItem(service, agent, _macProgram);
        Assert.NotEqual(LoginChange.Added, FirstStart(login));
        runner.Exit = 0;
        runner.Listing = "disabled services = {\n}\n";
        Assert.Equal(LoginChange.Unchanged, FirstStart(login));
        Assert.Equal(0, service.Registers);
        Assert.Single(runner.Calls);
    }

    [Fact]
    public void A_refused_migration_leaves_the_earlier_enabled_agent_alone_and_never_registers_again()
    {
        var service = new FakeAppService { Refuses = true };
        var approval = new FakeApproval();
        var item = Mac(service, approval);
        Assert.True(new MacLaunchAgent(_home, _macProgram, approval).Enable());
        Assert.Equal(LoginChange.Refused, FirstStart(item));
        Assert.True(item.IsEnabled);
        Assert.True(File.Exists(AgentPath));

        service.Refuses = false;
        Assert.Equal(LoginChange.Unchanged, FirstStart(item));
        Assert.Equal(1, service.Registers);
        Assert.True(item.Disable());
        Assert.False(File.Exists(AgentPath));
    }

    [Fact]
    public void Linux_adds_the_login_entry_once_and_leaves_it_gone()
    {
        var login = new XdgAutostart(_home, "/usr/lib/keypaste/keypaste-app");
        Assert.Equal(LoginChange.Added, FirstStart(login));
        Assert.True(login.IsEnabled);
        Assert.Contains(" --background", File.ReadAllText(login.FilePath), StringComparison.Ordinal);
        File.Delete(login.FilePath);
        Assert.Equal(LoginChange.Unchanged, FirstStart(login));
        Assert.False(File.Exists(login.FilePath));
    }

    [Fact]
    public void Linux_keeps_an_enabled_1_0_2_entry_and_can_still_remove_it()
    {
        var login = new XdgAutostart(_home, "/usr/lib/keypaste/keypaste-app");
        const string Earlier = "[Desktop Entry]\nType=Application\nName=keypaste\nComment=Starts keypaste locked in the tray\nExec=\"/usr/lib/keypaste/keypaste-app\" --background\nTerminal=false\nX-GNOME-Autostart-enabled=true\n";
        File.WriteAllText(login.FilePath, Earlier);
        Assert.Equal(LoginChange.Unchanged, FirstStart(login));
        Assert.Equal(Earlier, File.ReadAllText(login.FilePath));
        Assert.True(login.IsEnabled);
        Assert.Equal(LoginEntry.Keypaste, login.Entry);
        Assert.True(login.Disable());
        Assert.False(File.Exists(login.FilePath));
    }

    [Fact]
    public void A_hidden_desktop_entry_stays_exactly_as_it_is_even_when_removed_later()
    {
        var login = new XdgAutostart(_home, "/usr/lib/keypaste/keypaste-app");
        var hidden = login.Document + "Hidden=true\n";
        File.WriteAllText(login.FilePath, hidden);
        Assert.Equal(LoginChange.Unchanged, FirstStart(login));
        Assert.Equal(hidden, File.ReadAllText(login.FilePath));
        File.Delete(login.FilePath);
        Assert.Equal(LoginChange.Unchanged, FirstStart(login));
        Assert.False(File.Exists(login.FilePath));
    }

    [Fact]
    public void A_system_autostart_file_is_never_overridden()
    {
        var system = Path.Combine(_home, "system");
        Directory.CreateDirectory(Path.Combine(system, "autostart"));
        File.WriteAllText(Path.Combine(system, "autostart", XdgAutostart.FileName), "[Desktop Entry]\nHidden=true\n");
        var login = new XdgAutostart(_home, "/usr/lib/keypaste/keypaste-app", [system]);
        Assert.Equal(LoginChange.Unchanged, FirstStart(login));
        Assert.False(File.Exists(login.FilePath));
    }

    [Fact]
    public void The_Windows_run_value_quotes_the_program_and_marks_a_login_start()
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
    public void The_earlier_macOS_launch_agent_marks_a_login_start_at_load()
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
        Assert.Contains("Comment=Opens keypaste locked when you log in", lines);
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
    public void The_background_flag_marks_a_login_start()
    {
        Assert.True(LoginItems.StartsAtLogin(["keypaste-app", "--background"]));
        Assert.False(LoginItems.StartsAtLogin(["keypaste-app"]));
        Assert.False(LoginItems.StartsAtLogin(["keypaste-app", "--BACKGROUND"]));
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
        internal bool Refuses { get; set; }

        internal bool Approves { get; set; } = true;

        internal int Registers { get; private set; }

        internal int Unregisters { get; private set; }

        // What macOS answers for an app it has never registered.
        public MacLoginStatus Status { get; set; } = MacLoginStatus.NotFound;

        public bool Register()
        {
            Registers++;
            if (Refuses)
            {
                return false;
            }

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
        internal int Clears { get; private set; }

        internal HashSet<string> Disabled { get; } = new(StringComparer.Ordinal);

        public bool IsDisabled(string name) => Disabled.Contains(name);

        public bool Clear(string name)
        {
            Clears++;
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
        public bool IsAllowed { get; set; } = true;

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
