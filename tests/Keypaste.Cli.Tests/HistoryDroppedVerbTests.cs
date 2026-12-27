using Keypaste.Core;
using Keypaste.Core.Tests;
using Xunit;

namespace Keypaste.Cli.Tests;

/// <summary>An edit whose earlier state the vault's 6 MiB history limit drops never says that state stays in history.</summary>
[Trait("Level", "Integration")]
public sealed class HistoryDroppedVerbTests : IDisposable
{
    private const string _master = "history-dropped-master";

    private static readonly EntryName _stripe = new("api", "Stripe");

    private readonly CliHarness _harness = new();

    public HistoryDroppedVerbTests()
    {
        _harness.SeedVault(_master, ("api/Stripe", "first-password"));
        _harness.Prompt.PromptsSeen.Clear();
    }

    public void Dispose() => _harness.Dispose();

    [Fact]
    public void Rm_help_says_history_keeps_only_what_the_limits_allow()
    {
        Assert.Equal(ExitCode.Success, _harness.Run("rm", "--help"));

        var help = string.Join(' ', _harness.Out.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        Assert.Contains("its value stays in history where the vault's limits keep it", help, StringComparison.Ordinal);
        Assert.Contains("remove this attachment instead; it stays in history where the vault's limits keep it", help, StringComparison.Ordinal);
    }

    [Fact]
    public void Set_help_says_history_keeps_the_old_password_only_within_the_limits()
    {
        Assert.Equal(ExitCode.Success, _harness.Run("set", "--help"));

        Assert.Contains("the old password stays in its history where the vault's limits keep it.", string.Join(' ', _harness.Out.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)), StringComparison.Ordinal);
    }

    /// <summary>Two attachments of 3.5 MB each make every later version larger than the limit.</summary>
    [Theory]
    [InlineData("password")]
    [InlineData("details")]
    [InlineData("field")]
    [InlineData("remove-field")]
    [InlineData("remove-attachment")]
    [InlineData("project-set")]
    [InlineData("project-rm")]
    public void An_edit_of_an_item_too_large_for_its_history_says_once_that_nothing_was_kept(string edit)
    {
        using (var vault = ClaimedVault.Open(_harness.VaultPath, _master))
        {
            Assert.True(vault.UpdateEntry(vault.Find(_stripe)! with { Password = "second-password" }));

            Assert.True(vault.SetFields(_stripe, [new FieldWrite("ZONE", "eu")]));
            Assert.True(vault.AddTag(_stripe, "env:billing"));
            TooLargeForHistory.Make(vault, _stripe);
            vault.Save();
        }

        _harness.Prompt.IsInteractive = edit == "project-rm";
        _harness.Prompt.Enqueue(edit is "password" or "field" or "project-set" ? [_master, "third-value"] : edit == "project-rm" ? [_master, "y"] : [_master]);
        string[] args = edit switch
        {
            "password" => ["set", "api/Stripe"],
            "details" => ["set", "api/Stripe", "--username", "alex"],
            "remove-field" => ["rm", "api/Stripe", "--field", "ZONE"],
            "remove-attachment" => ["rm", "api/Stripe", "--attachment", "1.bin"],
            "project-set" => ["project", "set", "billing", "ZONE", "--entry", "api/Stripe"],
            "project-rm" => ["project", "rm", "billing", "ZONE"],
            _ => ["set", "api/Stripe", "--field", "Region"],
        };
        _harness.AssertExit(ExitCode.Success, _harness.Run([.. args, "--vault", _harness.VaultPath]));

        using var edited = ClaimedVault.Open(_harness.VaultPath, _master);
        Assert.Empty(edited.ReadHistory(_stripe)!);
        Assert.DoesNotContain(_harness.Prompt.PromptsSeen.Append(_harness.Err), said => said.Contains("in history", StringComparison.Ordinal) || said.Contains("item history", StringComparison.Ordinal) || said.Contains("item's history", StringComparison.Ordinal));
        Assert.Equal(2, _harness.Err.Split(HistoryWords.NotKept).Length);
    }
}
