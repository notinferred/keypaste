using System.Text;
using Keypaste.Core;
using Keypaste.Core.Approval;
using Keypaste.Core.Home;
using Keypaste.Core.Projects;
using Keypaste.Core.Tests;
using Xunit;

namespace Keypaste.Cli.Tests;

/// <summary>
/// A run with no app, the vault opened here, whose folder's file names a variable its stage lacks (DESIGN screen 9A): one keyed line
/// per question, the value read hidden and never printed, Use once the default and kept nowhere, a save written to the vault, values
/// held under other names listed by item and field to use instead, and nothing asked when standard input is not a terminal.
/// </summary>
[Trait("Level", "Integration")]
public sealed class TerminalValuePromptTests : IDisposable
{
    private const string _master = "terminal-value-master";
    private const string _typed = "SENTINEL-TERMINAL-TYPED";

    private readonly CliHarness _harness = new();
    private readonly string _folder;

    public TerminalValuePromptTests()
    {
        _harness.SeedVault(_master);

        using (var vault = ClaimedVault.Open(_harness.VaultPath, _master))
        {
            ProjectVariables.Set(vault, "myapp", "DATABASE_URL", "dev-db");
            ProjectVariables.Set(vault, "myapp", "staging", "DATABASE_URL", "staging-db");
            ProjectVariables.Set(vault, "myapp", "SHARED_KEY", "SENTINEL-DEV-SHARED");
            ProjectVariables.Set(vault, "myapp", "prod", "DATABASE_URL", "prod-db");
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
    public void The_value_is_read_hidden_and_use_once_puts_it_into_this_command_alone()
    {
        _harness.Prompt.Enqueue(_master, "y", _typed, string.Empty);

        _harness.AssertExit(ExitCode.Success, _harness.Run("run", "--vault", _harness.VaultPath, "--", "npm", "run", "seed"));

        Assert.Equal(_typed, _harness.ProcessLauncher.Environment["STRIPE_KEY"]);
        Assert.Equal("dev-db", _harness.ProcessLauncher.Environment["DATABASE_URL"]);
        Assert.Contains(_harness.Prompt.SecretPrompts, prompt => prompt.EndsWith("STRIPE_KEY (hidden, Return to start without it): ", StringComparison.Ordinal));
        Assert.Contains(_harness.Prompt.PromptsSeen, prompt => prompt.EndsWith("Use once, save as a field? [U/s] ", StringComparison.Ordinal));
        Assert.Contains("npm run seed needs STRIPE_KEY, which myapp · dev doesn't have", _harness.Err, StringComparison.Ordinal);
        Assert.Contains("What you type isn't shown or kept in shell history.", _harness.Err, StringComparison.Ordinal);
        Assert.DoesNotContain(_typed, _harness.Err + _harness.Out, StringComparison.Ordinal);
        Assert.All(_harness.Prompt.IssuedSecrets, secret => Assert.True(secret.IsZeroed));

        using var vault = ClaimedVault.Open(_harness.VaultPath, _master);
        Assert.Null(vault.ReadField(EnvStore.VariableItem("myapp", "STRIPE_KEY"), "STRIPE_KEY"));
    }

    [Fact]
    public void Save_as_a_field_writes_the_value_and_names_its_reference()
    {
        _harness.Prompt.Enqueue(_master, "y", _typed, "s", "1");

        _harness.AssertExit(ExitCode.Success, _harness.Run("run", "--vault", _harness.VaultPath, "--", "npm", "run", "seed"));

        Assert.Equal(_typed, _harness.ProcessLauncher.Environment["STRIPE_KEY"]);
        Assert.Contains("✓ saved STRIPE_KEY", _harness.Err, StringComparison.Ordinal);
        Assert.Contains("kp://myapp/STRIPE_KEY?id=", _harness.Err, StringComparison.Ordinal);
        Assert.DoesNotContain(_typed, _harness.Err + _harness.Out, StringComparison.Ordinal);

        using var vault = ClaimedVault.Open(_harness.VaultPath, _master);
        Assert.Equal(_typed, vault.ReadField(EnvStore.VariableItem("myapp", "STRIPE_KEY"), "STRIPE_KEY"));
    }

    /// <summary>Several lines pasted for the value start nothing and save nothing, so its first line is neither used nor kept.</summary>
    [Fact]
    public void Several_lines_pasted_for_the_value_start_nothing_and_save_nothing()
    {
        _harness.Prompt.PastesLinesAt = "STRIPE_KEY (hidden, Return to start without it): ";
        _harness.Prompt.Enqueue(_master, "y", _typed, "s", "1");

        Assert.NotEqual(ExitCode.Success, _harness.Run("run", "--vault", _harness.VaultPath, "--", "npm", "run", "seed"));

        Assert.Empty(_harness.ProcessLauncher.Started);
        Assert.Contains("keypaste project set --value-file saves a value of several lines), so nothing was started", _harness.Err, StringComparison.Ordinal);
        Assert.DoesNotContain(_typed, _harness.Err + _harness.Out, StringComparison.Ordinal);
        using var vault = ClaimedVault.Open(_harness.VaultPath, _master);
        Assert.Null(vault.ReadField(EnvStore.VariableItem("myapp", "STRIPE_KEY"), "STRIPE_KEY"));
    }

    [Fact]
    public void Another_stage_s_value_is_offered_before_the_value_is_asked_and_never_for_a_protected_stage()
    {
        Seal("SHARED_KEY=kp://myapp/SHARED_KEY");
        _harness.Prompt.Enqueue(_master, "y", "y");

        _harness.AssertExit(ExitCode.Success, _harness.Run("run", "--stage", "staging", "--vault", _harness.VaultPath, "--", "node"));

        Assert.Equal("SENTINEL-DEV-SHARED", _harness.ProcessLauncher.Environment["SHARED_KEY"]);
        Assert.Contains(_harness.Prompt.PromptsSeen, prompt => prompt.EndsWith("SHARED_KEY is saved for dev. Use the same value for staging? [y/N] ", StringComparison.Ordinal));
        Assert.DoesNotContain(_harness.Prompt.SecretPrompts, prompt => prompt.Contains("hidden", StringComparison.Ordinal));

        _harness.Prompt.PromptsSeen.Clear();
        _harness.Prompt.Enqueue(_master, _typed, string.Empty);
        _harness.Run("run", "--stage", "prod", "--vault", _harness.VaultPath, "--", "node");

        Assert.DoesNotContain(_harness.Prompt.PromptsSeen, prompt => prompt.Contains("Use the same value", StringComparison.Ordinal));
        Assert.Contains("prod is protected: a value saved for another stage is never offered for it.", _harness.Err, StringComparison.Ordinal);
    }

    [Fact]
    public void A_protected_stage_s_value_is_never_offered_to_another_stage_and_a_login_of_the_site_is_suggested_as_that_login()
    {
        using (var vault = ClaimedVault.Open(_harness.VaultPath, _master))
        {
            ProjectVariables.Set(vault, "myapp", "prod", "STRIPE_KEY", "SENTINEL-PROD-STRIPE");
            vault.AddEntry(new VaultEntry { GroupPath = "Personal", Title = "Stripe", Url = "https://dashboard.stripe.com", Password = "SENTINEL-LOGIN" });
            vault.Save();
        }

        _harness.Prompt.Enqueue(_master, "y", string.Empty, _typed, string.Empty);

        _harness.AssertExit(ExitCode.Success, _harness.Run("run", "--vault", _harness.VaultPath, "--", "node"));

        Assert.DoesNotContain(_harness.Prompt.PromptsSeen, prompt => prompt.Contains("Use the same value", StringComparison.Ordinal));
        Assert.Equal(_typed, _harness.ProcessLauncher.Environment["STRIPE_KEY"]);
        Assert.Contains("  1 Stripe › password · Personal · your login's password for dashboard.stripe.com", _harness.Err, StringComparison.Ordinal);
        Assert.DoesNotContain("  2 ", _harness.Err, StringComparison.Ordinal);
        Assert.Contains(_harness.Prompt.PromptsSeen, prompt => prompt.EndsWith("Use one for STRIPE_KEY? [1-1, or Return to type a value] ", StringComparison.Ordinal));
        Assert.DoesNotContain("SENTINEL-PROD-STRIPE", _harness.Err + _harness.Out, StringComparison.Ordinal);
        Assert.DoesNotContain("SENTINEL-LOGIN", _harness.Err + _harness.Out, StringComparison.Ordinal);
    }

    [Fact]
    public void A_value_held_under_another_name_is_used_by_its_number_in_this_run_alone_and_asked_again_next_time()
    {
        var stripe = new EntryName("work", "Stripe");

        using (var vault = ClaimedVault.Open(_harness.VaultPath, _master))
        {
            vault.AddEntry(new VaultEntry { GroupPath = stripe.GroupPath, Title = stripe.Title });
            Assert.True(vault.SetFields(stripe, [new FieldWrite("api key", "SENTINEL-STRIPE-API")]));
            vault.Save();
        }

        _harness.Prompt.Enqueue(_master, "y", "1");
        _harness.AssertExit(ExitCode.Success, _harness.Run("run", "--vault", _harness.VaultPath, "--", "node"));

        Assert.Equal("SENTINEL-STRIPE-API", _harness.ProcessLauncher.Environment["STRIPE_KEY"]);
        Assert.Contains("  1 Stripe › api key · work", _harness.Err, StringComparison.Ordinal);
        Assert.DoesNotContain(_harness.Prompt.SecretPrompts, prompt => prompt.Contains("hidden", StringComparison.Ordinal));
        Assert.DoesNotContain(_harness.Prompt.PromptsSeen, prompt => prompt.Contains("copy", StringComparison.Ordinal));
        Assert.DoesNotContain("SENTINEL-STRIPE-API", _harness.Err + _harness.Out, StringComparison.Ordinal);

        // SECURITY.md law 3: one line, for what was used, naming the variable, the item by ID, and the field; never the value.
        var audit = File.ReadAllText(KeypasteHome.AuditPath(Path.Combine(_harness.Directory, ".keypaste")));
        Assert.Contains(ValueRequestRules.HeldUnderAnotherName, audit, StringComparison.Ordinal);
        Assert.Contains("api key", audit, StringComparison.Ordinal);
        Assert.Contains("\"actor\":\"terminal\"", audit, StringComparison.Ordinal);
        Assert.DoesNotContain("SENTINEL-STRIPE-API", audit, StringComparison.Ordinal);

        using (var vault = ClaimedVault.Open(_harness.VaultPath, _master))
        {
            Assert.Contains(vault.EntryUuid(stripe)!, audit, StringComparison.Ordinal);
            Assert.Null(vault.ReadField(EnvStore.VariableItem("myapp", "STRIPE_KEY"), "STRIPE_KEY"));
        }

        _harness.Stderr.GetStringBuilder().Clear();
        _harness.Prompt.Enqueue(_master, string.Empty, _typed, string.Empty);
        _harness.AssertExit(ExitCode.Success, _harness.Run("run", "--vault", _harness.VaultPath, "--", "node"));

        Assert.Contains("  1 Stripe › api key · work", _harness.Err, StringComparison.Ordinal);
        Assert.Equal(_typed, _harness.ProcessLauncher.Environment["STRIPE_KEY"]);
    }

    [Fact]
    public void Without_a_value_the_command_starts_and_says_what_it_lacks_and_with_no_terminal_none_is_asked_for()
    {
        const string Lacks = "warning: dev lacks STRIPE_KEY, so node starts without it";

        // The folder is allowed first, in the terminal, where Return gives no value.
        _harness.Prompt.Enqueue(_master, "y", string.Empty);
        _harness.AssertExit(ExitCode.Success, _harness.Run("run", "--vault", _harness.VaultPath, "--", "node"));
        Assert.Contains(Lacks, _harness.Err, StringComparison.Ordinal);
        Assert.False(_harness.ProcessLauncher.Environment.ContainsKey("STRIPE_KEY"));

        _harness.Prompt.Interactive = false;
        _harness.Prompt.SecretPrompts.Clear();
        _harness.Stderr.GetStringBuilder().Clear();
        _harness.Prompt.Enqueue(_master, _typed);

        // With no terminal keypaste doesn't assume dev, so the stage is named to reach the missing value.
        _harness.AssertExit(ExitCode.Success, _harness.Run("run", "--vault", _harness.VaultPath, "--stage", "dev", "--", "node"));

        Assert.Contains(Lacks, _harness.Err, StringComparison.Ordinal);
        Assert.False(_harness.ProcessLauncher.Environment.ContainsKey("STRIPE_KEY"));
        Assert.Equal("dev-db", _harness.ProcessLauncher.Environment["DATABASE_URL"]);
        Assert.DoesNotContain(_harness.Prompt.SecretPrompts, prompt => prompt.Contains("hidden", StringComparison.Ordinal));
    }

    private void Seal(params string[] lines)
    {
        using var vault = ClaimedVault.Open(_harness.VaultPath, _master);
        var made = ProjectSealKey.Ensure(vault, "myapp");
        vault.Save();
        File.WriteAllText(Path.Combine(_folder, EnvReferenceFile.FileName), SealedEnvFile.Write(made.Key!.Key, made.Key.Id, "myapp", made.Record!.Id, lines), new UTF8Encoding(false));
    }
}
