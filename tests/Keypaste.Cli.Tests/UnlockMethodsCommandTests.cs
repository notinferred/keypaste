using Keypaste.Core;
using Keypaste.Core.Tests;
using Xunit;

namespace Keypaste.Cli.Tests;

/// <summary>
/// <c>keypaste unlock-methods</c>, and <c>keypaste access</c>, its name before 1.1.0: the prompts it reads and in what order, the exit code for each refusal,
/// which keyfile each flag and variable means, and what it says afterwards.
/// </summary>
[Trait("Level", "Integration")]
public sealed class UnlockMethodsCommandTests
{
    private const string _master = "correct horse battery staple";
    private const string _next = "a different horse entirely";

    /// <summary>The former name keeps working through 1.x, saying once on stderr what replaced it, with its own output otherwise.</summary>
    [Fact]
    public void Access_still_changes_the_password_and_says_once_that_it_is_now_unlock_methods()
    {
        using var harness = Seeded();

        harness.Prompt.Enqueue(_master, _next, _next);
        var exit = harness.Run("access", "--password", "--vault", harness.VaultPath);

        harness.AssertExit(ExitCode.Success, exit);
        AssertOpens(harness.VaultPath, _next, null);
        Assert.Equal(
            "keypaste access is now keypaste unlock-methods; access keeps working until keypaste 2.0",
            harness.Err.Split(Environment.NewLine)[0]);
        Assert.Single(harness.Err.Split(Environment.NewLine), line => line.Contains("is now keypaste unlock-methods", StringComparison.Ordinal));
    }

    [Fact]
    public void Access_refuses_in_its_own_name_with_its_exit_code()
    {
        using var harness = Seeded();

        var exit = harness.Run("access", "--vault", harness.VaultPath);

        Assert.Equal(ExitCode.UsageError, exit);
        Assert.Contains("keypaste access: nothing to change", harness.Err, StringComparison.Ordinal);
    }

    [Fact]
    public void Access_writes_the_same_json_as_unlock_methods()
    {
        using var former = Seeded();
        using var current = Seeded();
        var formerKey = Keyfile(former, "k.key");
        var currentKey = Keyfile(current, "k.key");

        former.Prompt.Enqueue(_master);
        former.AssertExit(ExitCode.Success, former.Run("access", "--new-keyfile", formerKey, "--vault", former.VaultPath, "--json"));
        current.Prompt.Enqueue(_master);
        current.AssertExit(ExitCode.Success, current.Run("unlock-methods", "--new-keyfile", currentKey, "--vault", current.VaultPath, "--json"));

        // Paths differ by harness, so each object is compared by its keys and the values that name no path.
        static string Shape(string json) => string.Join(
            ",",
            System.Text.Json.JsonElement.Parse(json).EnumerateObject()
                .Select(property => property.Name is "vault" or "keyfile_path" or "backup" ? property.Name : $"{property.Name}={property.Value}"));

        Assert.Equal(Shape(current.Out), Shape(former.Out));
        Assert.Equal("action=access,vault,password_changed=False,keyfile=attach,keyfile_path,backup", Shape(former.Out));
    }

    [Fact]
    public void Unlock_methods_is_in_the_help_and_access_is_not()
    {
        using var harness = new CliHarness();

        harness.AssertExit(ExitCode.Success, harness.Run("--help"));

        Assert.Contains("  unlock-methods  change the master password or key file", harness.Out, StringComparison.Ordinal);
        Assert.DoesNotContain("  access ", harness.Out, StringComparison.Ordinal);
    }

    [Fact]
    public void A_piped_password_change_reads_current_new_and_confirmation_in_that_order()
    {
        using var harness = Seeded();

        harness.Prompt.Enqueue(_master, _next, _next);
        var exit = harness.Run("unlock-methods", "--password", "--vault", harness.VaultPath);

        harness.AssertExit(ExitCode.Success, exit);
        Assert.Equal(
            [CliHarness.MasterPasswordPrompt, "New master password: ", "Confirm master password: "],
            harness.Prompt.PromptsSeen);
        AssertOpens(harness.VaultPath, _next, null);
        Assert.Throws<InvalidMasterPasswordException>(() => ClaimedVault.Open(harness.VaultPath, _master));
    }

    [Fact]
    public void A_keyfile_change_asks_only_for_the_current_password()
    {
        using var harness = Seeded();
        var keyfile = Keyfile(harness, "new.key");

        harness.Prompt.Enqueue(_master);
        var exit = harness.Run("unlock-methods", "--new-keyfile", keyfile, "--vault", harness.VaultPath);

        harness.AssertExit(ExitCode.Success, exit);
        Assert.Equal([CliHarness.MasterPasswordPrompt], harness.Prompt.PromptsSeen);
        AssertOpens(harness.VaultPath, _master, keyfile);
    }

    [Fact]
    public void The_keyfile_variable_is_the_current_keyfile_and_never_the_new_one()
    {
        using var harness = Seeded();
        var current = Keyfile(harness, "current.key");
        var next = Keyfile(harness, "next.key", seed: 2);

        harness.Prompt.Enqueue(_master);
        harness.AssertExit(ExitCode.Success, harness.Run("unlock-methods", "--new-keyfile", current, "--vault", harness.VaultPath));

        harness.Environment[VaultLocation.KeyfileEnvironmentVariable] = current;
        harness.Prompt.Enqueue(_master);
        var exit = harness.Run("unlock-methods", "--new-keyfile", next, "--vault", harness.VaultPath);

        harness.AssertExit(ExitCode.Success, exit);
        AssertOpens(harness.VaultPath, _master, next);
        Assert.Throws<InvalidMasterPasswordException>(() => ClaimedVault.Open(harness.VaultPath, _master, current));
    }

    [Fact]
    public void A_leftover_keyfile_variable_does_not_become_a_new_keyfile()
    {
        using var harness = Seeded();
        harness.Environment[VaultLocation.KeyfileEnvironmentVariable] = Keyfile(harness, "stray.key");

        harness.Prompt.Enqueue(_master, _next, _next);
        var exit = harness.Run("unlock-methods", "--password", "--vault", harness.VaultPath);

        // The variable names the keyfile that opens the vault now, which this vault does not have.
        Assert.Equal(ExitCode.AuthFailed, exit);
        AssertOpens(harness.VaultPath, _master, null);
    }

    [Fact]
    public void Nothing_to_change_is_a_usage_error_before_any_prompt()
    {
        using var harness = Seeded();
        var bytes = File.ReadAllBytes(harness.VaultPath);

        var exit = harness.Run("unlock-methods", "--vault", harness.VaultPath);

        Assert.Equal(ExitCode.UsageError, exit);
        Assert.Empty(harness.Prompt.PromptsSeen);
        Assert.Equal(bytes, File.ReadAllBytes(harness.VaultPath));
    }

    [Fact]
    public void Both_keyfile_flags_together_are_a_usage_error()
    {
        using var harness = Seeded();

        var exit = harness.Run(
            "unlock-methods", "--new-keyfile", Keyfile(harness, "k.key"), "--remove-keyfile", "--vault", harness.VaultPath);

        Assert.Equal(ExitCode.UsageError, exit);
        Assert.Empty(harness.Prompt.PromptsSeen);
    }

    [Fact]
    public void The_vault_itself_as_the_new_keyfile_is_refused_before_any_prompt()
    {
        using var harness = Seeded();
        var bytes = File.ReadAllBytes(harness.VaultPath);

        var exit = harness.Run("unlock-methods", "--new-keyfile", harness.VaultPath, "--vault", harness.VaultPath);

        Assert.Equal(ExitCode.UsageError, exit);
        Assert.Contains("this vault or one of its backups", harness.Err, StringComparison.Ordinal);
        Assert.Empty(harness.Prompt.PromptsSeen);
        Assert.Equal(bytes, File.ReadAllBytes(harness.VaultPath));
    }

    [Fact]
    public void A_wrong_current_password_exits_four_and_names_hardware_keys()
    {
        using var harness = Seeded();
        var bytes = File.ReadAllBytes(harness.VaultPath);

        harness.Prompt.Enqueue("not it", _next, _next);
        var exit = harness.Run("unlock-methods", "--password", "--vault", harness.VaultPath);

        Assert.Equal(ExitCode.AuthFailed, exit);
        Assert.Contains("hardware key", harness.Err, StringComparison.Ordinal);
        Assert.Equal([CliHarness.MasterPasswordPrompt], harness.Prompt.PromptsSeen);
        Assert.Equal(bytes, File.ReadAllBytes(harness.VaultPath));
    }

    [Fact]
    public void A_mismatched_confirmation_is_a_usage_error()
    {
        using var harness = Seeded();
        var bytes = File.ReadAllBytes(harness.VaultPath);

        harness.Prompt.Enqueue(_master, _next, _next + "!");
        var exit = harness.Run("unlock-methods", "--password", "--vault", harness.VaultPath);

        Assert.Equal(ExitCode.UsageError, exit);
        Assert.Contains("do not match", harness.Err, StringComparison.Ordinal);
        Assert.Equal(bytes, File.ReadAllBytes(harness.VaultPath));
    }

    [Fact]
    public void A_vault_changed_while_the_new_password_is_typed_is_not_changed()
    {
        using var harness = Seeded();
        harness.Prompt.OnPrompt = prompt =>
        {
            if (prompt == "New master password: ")
            {
                using var other = ClaimedVault.Open(harness.VaultPath, _master);
                other.AddEntry(new VaultEntry { Title = "THEIRS", Password = "value", GroupPath = "env/demo" });
                other.Save();
            }
        };

        harness.Prompt.Enqueue(_master, _next, _next);
        var exit = harness.Run("unlock-methods", "--password", "--vault", harness.VaultPath);

        Assert.Equal(ExitCode.InternalError, exit);
        Assert.Contains("Nothing was saved", harness.Err, StringComparison.Ordinal);
        AssertOpens(harness.VaultPath, _master, null);
    }

    [Fact]
    public void A_change_reports_on_stderr_and_writes_nothing_to_stdout()
    {
        using var harness = Seeded();
        var keyfile = Keyfile(harness, "new.key");

        harness.Prompt.Enqueue(_master, _next, _next);
        var exit = harness.Run("unlock-methods", "--password", "--new-keyfile", keyfile, "--vault", harness.VaultPath);

        harness.AssertExit(ExitCode.Success, exit);
        Assert.Empty(harness.Out);

        var kept = VaultBackups.List(harness.VaultPath)[0];
        Assert.Contains(kept.Path, harness.Err, StringComparison.Ordinal);
        Assert.Contains("copies made before this change may open with earlier credentials", harness.Err, StringComparison.Ordinal);
        Assert.Contains($"keep the last {VaultBackups.Retained} copies", harness.Err, StringComparison.Ordinal);
        Assert.Contains("including the one this change just took", harness.Err, StringComparison.Ordinal);
        Assert.Contains("Losing that file locks the vault", harness.Err, StringComparison.Ordinal);
        Assert.Contains("somewhere other than beside the vault", harness.Err, StringComparison.Ordinal);
        Assert.DoesNotContain(_next, harness.Err, StringComparison.Ordinal);
        Assert.DoesNotContain(_master, harness.Err, StringComparison.Ordinal);
    }

    [Fact]
    public void A_change_through_a_link_names_every_folder_holding_copies_and_counts_them_all()
    {
        using var harness = Seeded();
        var link = Path.Combine(harness.Directory, "linked.kdbx");
        try
        {
            File.CreateSymbolicLink(link, harness.VaultPath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Assert.Skip($"this machine cannot create symbolic links: {ex.Message}");
        }

        var beside = Directory.CreateDirectory(link + ".backups").FullName;
        File.Copy(harness.VaultPath, Path.Combine(beside, "linked.20200101T000000Z.kdbx"));

        harness.Prompt.Enqueue(_master, _next, _next);
        harness.AssertExit(ExitCode.Success, harness.Run("unlock-methods", "--password", "--vault", link));

        Assert.Contains(
            $"({VaultBackups.List(link).Count} in '{VaultBackups.DirectoryFor(link)}' and '{beside}')", harness.Err, StringComparison.Ordinal);
    }

    [Fact]
    public void A_password_change_alone_does_not_warn_about_a_keyfile()
    {
        using var harness = Seeded();

        harness.Prompt.Enqueue(_master, _next, _next);
        harness.AssertExit(ExitCode.Success, harness.Run("unlock-methods", "--password", "--vault", harness.VaultPath));

        Assert.DoesNotContain("Losing that file", harness.Err, StringComparison.Ordinal);
    }

    [Fact]
    public void Every_secret_buffer_is_zeroed_afterwards()
    {
        using var harness = Seeded();

        harness.Prompt.Enqueue(_master, _next, _next);
        harness.AssertExit(ExitCode.Success, harness.Run("unlock-methods", "--password", "--vault", harness.VaultPath));

        Assert.Equal(3, harness.Prompt.IssuedSecrets.Count);
        Assert.All(harness.Prompt.IssuedSecrets, buffer => Assert.True(buffer.IsZeroed));
    }

    [Fact]
    public void An_xml_keyfile_vault_is_refused_as_the_keyfile_and_not_as_a_wrong_password()
    {
        using var harness = Seeded();
        var keyfile = XmlKeyfile(harness);
        harness.Prompt.Enqueue(_master);
        harness.AssertExit(ExitCode.Success, harness.Run("unlock-methods", "--new-keyfile", keyfile, "--vault", harness.VaultPath));
        harness.Prompt.PromptsSeen.Clear();
        harness.Stderr.GetStringBuilder().Clear();

        using var fallback = VaultKeyfile.SimulateXmlFallback();
        var exit = harness.Run("ls", "--vault", harness.VaultPath, "--keyfile", keyfile);

        Assert.Equal(ExitCode.NotFound, exit);
        Assert.Contains("The password is not the problem", harness.Err, StringComparison.Ordinal);
        Assert.DoesNotContain("wrong master password", harness.Err, StringComparison.Ordinal);
        Assert.Empty(harness.Prompt.PromptsSeen);
    }

    private static CliHarness Seeded()
    {
        var harness = new CliHarness();
        harness.SeedVault(_master, ("env/demo/TOKEN", "value"));
        harness.Prompt.PromptsSeen.Clear();
        harness.Prompt.IssuedSecrets.Clear();
        return harness;
    }

    private static string Keyfile(CliHarness harness, string name, byte seed = 1)
    {
        var path = Path.Combine(harness.Directory, name);
        File.WriteAllBytes(path, Enumerable.Range(seed, 32).Select(i => (byte)i).ToArray());
        return path;
    }

    private static string XmlKeyfile(CliHarness harness)
    {
        var path = Path.Combine(harness.Directory, "key.keyx");
        File.WriteAllText(
            path,
            """<?xml version="1.0" encoding="UTF-8"?><KeyFile><Meta><Version>2.0</Version></Meta><Key><Data Hash="1E281D73">B243DCB7 D3F97ECC E1DB3620 C8B7D53B A0CE206E 92889C8C 75755038 EE5DCCDD</Data></Key></KeyFile>""");
        return path;
    }

    private static void AssertOpens(string path, string password, string? keyfile)
    {
        using var vault = ClaimedVault.Open(path, password, keyfile);
        Assert.NotEmpty(vault.ReadEntries());
    }
}
