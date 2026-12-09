using System.Collections;
using Xunit;

namespace Keypaste.Desktop.Tests;

/// <summary>The Windows and Linux app relaunches itself with .NET's diagnostics port off only once, only as itself, never over the person's own setting, and passes its programs no setting it made.</summary>
[Trait("Level", "Unit")]
public sealed class DiagnosticsRelaunchTests
{
    private const string _windowsInstalled = "C:/Users/person/AppData/Local/Programs/keypaste/keypaste-app.exe";

    private const string _linuxPackaged = "/usr/lib/keypaste/keypaste-app";

    [Theory]
    [InlineData(_windowsInstalled, true)]
    [InlineData(@"C:\Users\person\AppData\Local\Programs\keypaste\keypaste-app.exe", true)]
    [InlineData(_linuxPackaged, false)]
    [InlineData("/home/person/keypaste-app-1.0.1-linux-x64/keypaste-app", false)]
    public void The_app_relaunches_when_the_variable_is_unset(string processPath, bool windows) =>
        Assert.True(DiagnosticsRelaunch.IsNeeded(null, processPath, windows));

    [Fact]
    public void The_Windows_app_relaunches_whatever_case_its_name_is_started_in() =>
        Assert.True(DiagnosticsRelaunch.IsNeeded(null, _windowsInstalled.ToUpperInvariant(), windows: true));

    [Theory]
    [InlineData("/usr/lib/keypaste/KEYPASTE-APP")]
    [InlineData("/usr/lib/keypaste/keypaste-app.exe")]
    [InlineData("/usr/bin/keypaste-app.sh")]
    public void On_Linux_only_the_exact_name_relaunches(string processPath) =>
        Assert.False(DiagnosticsRelaunch.IsNeeded(null, processPath, windows: false));

    [Theory]
    [InlineData("0", _windowsInstalled, true)]
    [InlineData("1", _windowsInstalled, true)]
    [InlineData("", _windowsInstalled, true)]
    [InlineData("0", _linuxPackaged, false)]
    [InlineData("1", _linuxPackaged, false)]
    [InlineData("", _linuxPackaged, false)]
    public void A_relaunched_app_or_a_person_who_set_the_variable_is_left_as_is(string setting, string processPath, bool windows) =>
        Assert.False(DiagnosticsRelaunch.IsNeeded(setting, processPath, windows));

    [Theory]
    [InlineData("C:/Program Files/dotnet/dotnet.exe", true)]
    [InlineData("C:/repo/artifacts/bin/Keypaste.Desktop.Tests/debug/testhost.exe", true)]
    [InlineData(null, true)]
    [InlineData("/usr/share/dotnet/dotnet", false)]
    [InlineData("/repo/artifacts/bin/Keypaste.Desktop.Tests/debug/testhost", false)]
    [InlineData(null, false)]
    public void A_host_running_the_app_is_not_relaunched(string? processPath, bool windows) =>
        Assert.False(DiagnosticsRelaunch.IsNeeded(null, processPath, windows));

    [Fact]
    public void The_relaunched_app_gets_this_environment_with_the_port_off_and_the_marker()
    {
        var environment = DiagnosticsRelaunch.EnvironmentFor(new Hashtable { ["PATH"] = "/usr/bin", ["HOME"] = "/home/person" });

        Assert.Equal("/usr/bin", environment["PATH"]);
        Assert.Equal("/home/person", environment["HOME"]);
        Assert.Equal("0", environment[DiagnosticsRelaunch.Variable]);
        Assert.Equal("1", environment[DiagnosticsRelaunch.Marker]);
        Assert.Equal(4, environment.Count);
    }

    [Fact]
    public void A_relaunched_app_takes_its_own_setting_out_of_what_its_programs_inherit()
    {
        var environment = new Dictionary<string, string?> { [DiagnosticsRelaunch.Variable] = "0", [DiagnosticsRelaunch.Marker] = "1", ["PATH"] = "/usr/bin" };

        Assert.True(DiagnosticsRelaunch.ForgetOwnSetting(name => environment.GetValueOrDefault(name), (name, value) => environment[name] = value));

        Assert.Null(environment[DiagnosticsRelaunch.Variable]);
        Assert.Null(environment[DiagnosticsRelaunch.Marker]);
        Assert.Equal("/usr/bin", environment["PATH"]);
    }

    [Theory]
    [InlineData("0")]
    [InlineData("1")]
    public void A_setting_the_person_made_is_passed_on(string setting)
    {
        var environment = new Dictionary<string, string?> { [DiagnosticsRelaunch.Variable] = setting };

        Assert.False(DiagnosticsRelaunch.ForgetOwnSetting(name => environment.GetValueOrDefault(name), (name, value) => environment[name] = value));

        Assert.Equal(setting, environment[DiagnosticsRelaunch.Variable]);
    }

    [Fact]
    public void A_test_host_is_never_relaunched() =>
        Assert.False(DiagnosticsRelaunch.IsNeeded(null, Environment.ProcessPath, OperatingSystem.IsWindows()));
}
