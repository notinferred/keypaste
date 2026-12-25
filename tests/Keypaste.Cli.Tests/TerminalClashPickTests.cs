using System.Text;
using Keypaste.Core;
using Keypaste.Core.Home;
using Keypaste.Core.Projects;
using Keypaste.Core.Tests;
using Xunit;

namespace Keypaste.Cli.Tests;

/// <summary>
/// A run with no app, the vault opened here, whose stage holds a variable on two items (S-0001j): equal values run silently; with
/// different values the person picks one in this terminal, by number and never by default, the value entered most recently marked as the
/// app's picker chooses it, the pick is kept in the project's record,
/// and the next run uses it without asking; no value is printed.
/// </summary>
[Trait("Level", "Integration")]
public sealed class TerminalClashPickTests : IDisposable
{
    private const string _master = "terminal-clash-master";
    private const string _mine = "SENTINEL-TERMINAL-MINE";
    private const string _other = "SENTINEL-TERMINAL-OTHER";
    private static readonly EntryName _payments = new("work", "Payments");

    private readonly CliHarness _harness = new();
    private readonly string _folder;

    // What the items are changed by, a minute before the command's clock: one behind them would make every change look like it came from the future.
    private readonly ManualClock _changing;

    public TerminalClashPickTests()
    {
        _harness.SeedVault(_master);
        _changing = new ManualClock(_harness.Clock.Now.AddMinutes(-1));

        using (var vault = ClaimedVault.Open(_harness.VaultPath, _master, _changing))
        {
            ProjectVariables.Set(vault, "myapp", "STRIPE_KEY", _mine);
            vault.AddEntry(new VaultEntry { GroupPath = _payments.GroupPath, Title = _payments.Title });
            Assert.True(vault.SetFields(_payments, [new FieldWrite("STRIPE_KEY", _other)]));
            Assert.True(vault.AddTag(_payments, "env:myapp:dev"));
            vault.Save();
        }

        _folder = Path.Combine(_harness.Directory, "code", "myapp");
        Directory.CreateDirectory(Path.Combine(_folder, ".git"));
        _harness.WorkingDirectory = _folder;
        _harness.Prompt.Interactive = true;
        Seal("STRIPE_KEY=kp://myapp/STRIPE_KEY");
    }

    public void Dispose() => _harness.Dispose();

    [Fact]
    public void Different_values_are_picked_here_and_the_next_run_uses_the_pick_without_asking()
    {
        _harness.Prompt.Enqueue(_master, "y", "2");

        _harness.AssertExit(ExitCode.Success, _harness.Run("run", "--vault", _harness.VaultPath, "--", "npm", "run", "seed"));

        Assert.Equal(_other, _harness.ProcessLauncher.Environment["STRIPE_KEY"]);
        Assert.Contains("npm run seed needs STRIPE_KEY, which two items in myapp · dev hold with different values", _harness.Err, StringComparison.Ordinal);
        Assert.Single(_harness.Err.Split('\n'), line => line.Contains("your most recent", StringComparison.Ordinal));
        Assert.Contains(_harness.Prompt.PromptsSeen, prompt => prompt.EndsWith("Which STRIPE_KEY should myapp · dev use? [1-2] ", StringComparison.Ordinal));
        Assert.DoesNotContain(_other, _harness.Err + _harness.Out, StringComparison.Ordinal);
        Assert.DoesNotContain(_mine, _harness.Err + _harness.Out, StringComparison.Ordinal);

        var audit = File.ReadAllText(KeypasteHome.AuditPath(Path.Combine(_harness.Directory, ".keypaste")));
        Assert.Contains("\"tool\":\"pick_variable_item\"", audit, StringComparison.Ordinal);
        Assert.Contains("\"actor\":\"terminal\"", audit, StringComparison.Ordinal);
        Assert.Contains("work/Payments", audit, StringComparison.Ordinal);
        Assert.DoesNotContain(_other, audit, StringComparison.Ordinal);

        _harness.Prompt.Enqueue(_master);
        _harness.AssertExit(ExitCode.Success, _harness.Run("run", "--vault", _harness.VaultPath, "--", "npm", "run", "seed"));
        Assert.Equal(_other, _harness.ProcessLauncher.Environment["STRIPE_KEY"]);

        using var vault = ClaimedVault.Open(_harness.VaultPath, _master);
        Assert.Single(ProjectRecords.Find(vault, "myapp")!.Picks);
    }

    [Fact]
    public void The_mark_never_falls_on_a_value_an_agent_supplied()
    {
        using (var vault = ClaimedVault.Open(_harness.VaultPath, _master, _changing))
        {
            vault.MarkSuppliedBy(_payments, "STRIPE_KEY", new Core.Approval.TypedMark("claude-code", "Claude Code", new DateOnly(2026, 7, 26)));
            vault.Save();
        }

        _harness.Prompt.Enqueue(_master, "y", string.Empty);

        _harness.Run("run", "--vault", _harness.VaultPath, "--", "npm", "run", "seed");

        var marked = Assert.Single(_harness.Err.Split('\n'), line => line.Contains("your most recent", StringComparison.Ordinal));
        Assert.DoesNotContain("supplied by", marked, StringComparison.Ordinal);
    }

    [Fact]
    public void An_empty_answer_picks_nothing_and_starts_nothing()
    {
        _harness.Prompt.Enqueue(_master, "y", string.Empty);

        _harness.AssertExit(ExitCode.UsageError, _harness.Run("run", "--vault", _harness.VaultPath, "--", "npm", "run", "seed"));

        Assert.Contains("no item was picked for STRIPE_KEY, so nothing was started", _harness.Err, StringComparison.Ordinal);
        using var vault = ClaimedVault.Open(_harness.VaultPath, _master);
        Assert.Empty(ProjectRecords.Find(vault, "myapp")?.Picks ?? []);
    }

    [Fact]
    public void Equal_values_run_silently()
    {
        using (var vault = ClaimedVault.Open(_harness.VaultPath, _master))
        {
            Assert.True(vault.SetFields(_payments, [new FieldWrite("STRIPE_KEY", _mine)]));
            vault.Save();
        }

        _harness.Prompt.Enqueue(_master, "y");

        _harness.AssertExit(ExitCode.Success, _harness.Run("run", "--vault", _harness.VaultPath, "--", "npm", "run", "seed"));

        Assert.Equal(_mine, _harness.ProcessLauncher.Environment["STRIPE_KEY"]);
        Assert.DoesNotContain("different values", _harness.Err, StringComparison.Ordinal);
    }

    /// <summary>One of two items that hold the variable gives no value: the run asks all the same, and the other one starts it.</summary>
    [Theory]
    [InlineData("deleted")]
    [InlineData("expired")]
    public void A_run_asks_which_of_two_to_use_though_one_gives_no_value(string cause)
    {
        using (var vault = ClaimedVault.Open(_harness.VaultPath, _master, _changing))
        {
            var home = ProjectVariables.Home("myapp", "dev");

            if (cause == "expired")
            {
                vault.SetExpiryUnchecked(home, new DateTimeOffset(2020, 1, 2, 3, 4, 5, TimeSpan.Zero));
            }
            else
            {
                Assert.True(vault.SetFields(home, [new FieldWrite("STRIPE_KEY", "kp:///work/Gone#KEY")]));
            }

            vault.Save();
        }

        _harness.Prompt.Enqueue(_master, "y", "2");

        _harness.AssertExit(ExitCode.Success, _harness.Run("run", "--vault", _harness.VaultPath, "--", "npm", "run", "seed"));

        Assert.Equal(_other, _harness.ProcessLauncher.Environment["STRIPE_KEY"]);
    }

    private void Seal(params string[] lines)
    {
        using var vault = ClaimedVault.Open(_harness.VaultPath, _master);
        var made = ProjectSealKey.Ensure(vault, "myapp");
        vault.Save();
        File.WriteAllText(Path.Combine(_folder, EnvReferenceFile.FileName), SealedEnvFile.Write(made.Key!.Key, made.Key.Id, "myapp", made.Record!.Id, lines), new UTF8Encoding(false));
    }
}
