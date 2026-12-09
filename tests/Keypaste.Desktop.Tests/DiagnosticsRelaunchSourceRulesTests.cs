using System.Text.RegularExpressions;
using Xunit;

namespace Keypaste.Desktop.Tests;

/// <summary>
/// The relaunch can never be what first reads a culture: on a Linux machine with no ICU, .NET ends the process there unless
/// <c>IcuFallback.Apply</c> has already chosen invariant globalization.
/// </summary>
/// <remarks>
/// scripts/verify-no-icu.sh proves the published app starts with no ICU, but only in CI's packaging job; these rules fail
/// on this machine first. A name in a comment counts too.
/// </remarks>
[Trait("Level", "Rules")]
public sealed partial class DiagnosticsRelaunchSourceRulesTests
{
    /// <summary>An API that reads a culture: formatting or parsing a number, culture-aware casing or comparison, or the culture types.</summary>
    [GeneratedRegex(@"Globalization|Culture|ToString\(|ToUpper\(|ToLower\(|Parse\(|CompareTo\(|string\.Format|string\.Create|\$""|\$@""")]
    private static partial Regex ReadsACulture();

    /// <summary>The mutation that must fail it: the socket's name built as <c>$"dotnet-diagnostic-{Environment.ProcessId}-*-socket"</c>.</summary>
    [Fact]
    public void The_relaunch_reads_no_culture() =>
        Assert.Empty(ReadsACulture().Matches(Read("DiagnosticsRelaunch.cs")).Select(match => match.Value));

    [Fact]
    public void A_number_formatted_in_the_relaunch_is_found() =>
        Assert.NotEmpty(ReadsACulture().Matches(Read("DiagnosticsRelaunch.cs") + "\nvar name = $\"dotnet-diagnostic-{Environment.ProcessId}\";"));

    /// <summary>The mutation that must fail it: <c>IcuFallback.Apply()</c> moved below the relaunch, where its exceptions' messages would read a culture first.</summary>
    [Fact]
    public void Main_chooses_its_globalization_before_it_relaunches()
    {
        var main = Read("Program.cs");
        var apply = main.IndexOf("IcuFallback.Apply();", StringComparison.Ordinal);
        var relaunch = main.IndexOf("DiagnosticsRelaunch.", StringComparison.Ordinal);

        Assert.True(apply >= 0, "Program.cs no longer calls IcuFallback.Apply()");
        Assert.True(relaunch >= 0, "Program.cs no longer relaunches");
        Assert.True(apply < relaunch, "Program.cs relaunches before IcuFallback.Apply() has chosen its globalization");
    }

    private static string Read(string file) => File.ReadAllText(Path.Combine(RepoRoot(), "src", "Keypaste.Desktop", file));

    private static string RepoRoot()
    {
        var directory = AppContext.BaseDirectory;

        while (!File.Exists(Path.Combine(directory, "keypaste.app.slnx")))
        {
            var parent = Path.GetDirectoryName(directory.TrimEnd(Path.DirectorySeparatorChar));

            if (string.IsNullOrEmpty(parent))
            {
                throw new InvalidOperationException(
                    $"Could not locate keypaste.app.slnx above '{AppContext.BaseDirectory}'. " +
                    "This test asserts on repository files and must run from inside a checkout.");
            }

            directory = parent;
        }

        return directory;
    }
}
