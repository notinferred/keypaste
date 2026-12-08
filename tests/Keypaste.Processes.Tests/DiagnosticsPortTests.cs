using Xunit;
using static System.FormattableString;

namespace Keypaste.Processes.Tests;

/// <summary>The Windows and Linux app runs with no .NET diagnostics port, which would let any process of its user read the unlocked vault.</summary>
[Trait("Level", "Process")]
public sealed class DiagnosticsPortTests
{
    [Fact]
    public void The_Windows_app_relaunches_itself_with_no_diagnostics_port()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Linux replaces the process instead; the macOS bundle sets the variable as it starts the app.");

        using var workspace = new Workspace();
        using var first = RunningProcess.Start(Built.App, workspace.Environment, "--background");
        WaitFor(() => File.Exists(Path.Combine(workspace.Home, "sessions", "app.lock")), "the app to claim its home");
        var app = ChildOf(first.Id);

        var pipes = Directory.GetFiles(@"\\.\pipe\").Select(Path.GetFileName).ToHashSet(StringComparer.OrdinalIgnoreCase);
        Assert.Contains(Invariant($"dotnet-diagnostic-{first.Id}"), pipes);
        Assert.DoesNotContain(Invariant($"dotnet-diagnostic-{app}"), pipes);
    }

    [Fact]
    public void The_Linux_app_replaces_itself_with_no_diagnostics_port()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "Only Linux replaces the process.");

        using var workspace = new Workspace();
        // env replaces itself with the app, keeping the process ID, so a setting in this runner's own environment can't pass the test.
        using var app = RunningProcess.Start("/usr/bin/env", workspace.Environment, "-u", "DOTNET_EnableDiagnostics", "-u", "KEYPASTE_DIAGNOSTICS_RELAUNCHED", Built.App, "--background");
        WaitFor(() => File.Exists(Path.Combine(workspace.Home, "sessions", "app.lock")), "the app to claim its home");

        // The same process ID, now started with the port off, and with nothing of the port it had before the replacement.
        var environment = File.ReadAllText(Invariant($"/proc/{app.Id}/environ")).Split('\0');
        Assert.Contains("DOTNET_EnableDiagnostics=0", environment);
        Assert.Contains("KEYPASTE_DIAGNOSTICS_RELAUNCHED=1", environment);
        Assert.Empty(Directory.GetFiles(Path.GetTempPath(), Invariant($"dotnet-diagnostic-{app.Id}-*-socket")));
    }

    // By name, since a console process can also start a console host (conhost.exe) as its child.
    private static int ChildOf(int parent)
    {
        var app = Path.GetFileName(Built.App);
        using var query = RunningProcess.Start("powershell.exe", new Dictionary<string, string>(), "-NoProfile", "-Command", Invariant($"(Get-CimInstance Win32_Process -Filter \"ParentProcessId={parent} AND Name='{app}'\").ProcessId"));
        Assert.Equal(0, query.WaitForExit());
        return int.Parse(Assert.Single(query.Output, line => line.Length > 0), System.Globalization.CultureInfo.InvariantCulture);
    }

    private static void WaitFor(Func<bool> condition, string what)
    {
        var deadline = DateTime.UtcNow + RunningProcess.Wait;
        while (!condition())
        {
            Assert.True(DateTime.UtcNow < deadline, Invariant($"waited {RunningProcess.Wait} for {what}"));
            Thread.Sleep(100);
        }
    }
}
