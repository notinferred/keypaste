using Keypaste.Core;
using Keypaste.Core.Tests;
using Xunit;

namespace Keypaste.Cli.Tests;

/// <summary>
/// <c>--generate</c> on the two verbs that store a secret.
/// </summary>
/// <remarks>
/// the one-core rule in docs/ARCHITECTURE.md is why these exist before the desktop app grows a Generate button: the feature
/// has to be in the CLI first, and "in the CLI" means driven end to end through the shipped verb,
/// not through <see cref="PasswordGenerator"/> with a command wrapped around it.
/// </remarks>
[Trait("Level", "Integration")]
public sealed class GenerateFlagTests
{
    /// <summary>
    /// <c>internal</c> rather than <c>private</c>, because <c>.editorconfig</c> applies
    /// <c>_camelCase</c> to every private field including constants, so this repository has no
    /// <c>private const</c> anywhere.
    /// </summary>
    internal const string Master = "correct horse battery staple";

    [Fact]
    public void Set_Generate_StoresATwentyCharacterPassword_WithoutPrompting()
    {
        using var harness = Seeded();

        // Only the master password is enqueued. A --generate that still prompted would drain an
        // empty queue and fail, which is the point of not enqueueing a second answer.
        harness.Prompt.Enqueue(Master);
        Assert.Equal(CliApp.ExitSuccess, harness.Run("set", "svc/api", "--generate", "--vault", harness.VaultPath));

        Assert.Equal(20, Read(harness, "svc/api").Length);
    }

    /// <summary>
    /// The character flags reach the stored value through <c>set</c>'s own options, and stderr gives its length, not the value.
    /// </summary>
    [Fact]
    public void TheCharacterFlags_ShapeTheStoredPassword()
    {
        using var harness = Seeded();

        harness.Prompt.Enqueue(Master);
        harness.Run("set", "svc/api", "--generate", "--length", "128", "--no-symbols", "--no-lookalikes", "--vault", harness.VaultPath);

        var value = Read(harness, "svc/api");

        Assert.Contains("128-character password generated", harness.Err, StringComparison.Ordinal);
        Assert.Equal(128, value.Length);
        Assert.All(value, c => Assert.True(char.IsAsciiLetterOrDigit(c), $"'{c}' is not a letter or a digit"));
        Assert.DoesNotContain(value, PasswordGenerator.Lookalikes.Contains);

        // The paired half: the generator draws every class it is given, so this catches --no-symbols read as "digits only".
        Assert.Contains(value, char.IsAsciiDigit);
        Assert.Contains(value, char.IsAsciiLetterLower);
        Assert.Contains(value, char.IsAsciiLetterUpper);
    }

    /// <summary>The newer flags reach the stored password too, through the same parser as <c>keypaste generate</c>.</summary>
    [Fact]
    public void TheMinimumsAndSymbolSet_ShapeTheStoredPassword()
    {
        using var harness = Seeded();

        harness.Prompt.Enqueue(Master);
        Assert.Equal(
            CliApp.ExitSuccess,
            harness.Run("set", "svc/api", "--generate", "--length", "16", "--symbols", "$%", "--min-digits", "4", "--min-symbols", "2", "--vault", harness.VaultPath));

        var value = Read(harness, "svc/api");

        Assert.Equal(16, value.Length);
        Assert.True(value.Count(char.IsAsciiDigit) >= 4, "fewer than 4 digits");
        Assert.True(value.Count(c => c is '$' or '%') >= 2, "fewer than 2 symbols");
        Assert.All(value, c => Assert.True(char.IsAsciiLetterOrDigit(c) || c is '$' or '%', $"'{c}' is outside the recipe"));
    }

    /// <summary><c>set --generate</c> keeps the value in the generator history and the recipe on the item; <c>generate</c> opens no vault.</summary>
    [Fact]
    public void Set_Generate_KeepsTheValueInTheHistory_AndRemembersTheRecipe()
    {
        using var harness = Seeded();

        harness.Prompt.Enqueue(Master);
        Assert.Equal(CliApp.ExitSuccess, harness.Run("set", "svc/api", "--generate", "--length", "24", "--min-digits", "3", "--vault", harness.VaultPath));
        var value = Read(harness, "svc/api");

        using var vault = ClaimedVault.Open(harness.VaultPath, Master);
        var item = new EntryName("svc", "api");
        var kept = Assert.Single(vault.ReadGeneratorHistory());
        Assert.Equal(vault.EntryUuid(item), kept.ItemUuid);
        using (var held = vault.ReadGenerated(kept.Id)!)
        {
            Assert.Equal(value, new string(held.Value));
        }

        Assert.Equal(SecretRecipe.For(PasswordRecipe.Default with { Length = 24, MinimumDigits = 3 }), vault.ReadGeneratorSettings(item));
    }

    /// <summary>
    /// A shaping flag on its own is a mistake, not a silent no-op.
    /// </summary>
    /// <remarks>
    /// Somebody who typed <c>--length 32</c> and got an interactive prompt has been ignored. This
    /// is the failure mode of every "unknown option we quietly tolerate" design.
    /// </remarks>
    [Theory]
    [InlineData("--length", "32")]
    [InlineData("--no-symbols")]
    [InlineData("--no-lookalikes")]
    [InlineData("--words", "6")]
    [InlineData("--separator", ".")]
    [InlineData("--min-digits", "2")]
    [InlineData("--site", "apple.com")]
    [InlineData("--capitalize")]
    public void AShapingFlagWithoutGenerate_IsAUsageError(params string[] flags)
    {
        using var harness = Seeded();

        var args = new[] { "set", "svc/api" }.Concat(flags).Concat(["--vault", harness.VaultPath]).ToArray();

        Assert.Equal(CliApp.ExitUsageError, harness.Run(args));
        Assert.Contains("--generate", harness.Err, StringComparison.Ordinal);
    }

    [Fact]
    public void EnvSet_GenerateAndAnInlineValue_IsAUsageError()
    {
        using var harness = Seeded();

        Assert.Equal(
            CliApp.ExitUsageError,
            harness.Run("project", "set", "billing", "STRIPE_KEY=literal", "--generate", "--vault", harness.VaultPath));
    }

    /// <summary>A recipe mistake on <c>set</c> is its usage error, named; <c>GenerateCommandTests</c> covers each mistake.</summary>
    [Fact]
    public void ARecipeMistake_IsAUsageError_NamingIt()
    {
        using var harness = Seeded();

        Assert.Equal(
            CliApp.ExitUsageError,
            harness.Run("set", "svc/api", "--generate", "--length", "7", "--vault", harness.VaultPath));
        Assert.Equal("keypaste set: a generated password must be between 8 and 256 characters" + Environment.NewLine, harness.Err);
    }

    /// <remarks>
    /// Stderr is compared line for line with what the verb says about a generated passphrase, rather
    /// than searched for the passphrase's words. Searching was a false alarm waiting to happen: the word
    /// list holds ordinary English, so a generated `keep` was found inside the backup note's
    /// `keeping` (ci run 35682288136), and `case`, `last`, `open` and `word` occur in stderr as whole
    /// words. An exact line still fails if the passphrase is printed joined, split or one word at a
    /// time. The one-time backup note is the only other line a first save prints, and it is the
    /// same whatever was generated.
    /// </remarks>
    [Fact]
    public void Set_Words_SaysHowManyWordsItIs_AndNotWhatTheyAre()
    {
        using var harness = Seeded();

        harness.Prompt.Enqueue(Master);
        harness.Run("set", "svc/api", "--generate", "--words", "8", "--vault", harness.VaultPath);

        var reported = harness.Err
            .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(line => !line.StartsWith("keypaste: keeping the last", StringComparison.Ordinal));

        Assert.Equal(["✓ created svc/api · 8-word passphrase generated"], reported);
        Assert.Equal(8, Read(harness, "svc/api").Split(PasswordGenerator.DefaultSeparator).Length);
    }

    [Fact]
    public void Separator_IsHonoured()
    {
        using var harness = Seeded();

        harness.Prompt.Enqueue(Master);
        harness.Run("set", "svc/api", "--generate", "--words", "6", "--separator", "_", "--vault", harness.VaultPath);

        var value = Read(harness, "svc/api");

        Assert.Equal(6, value.Split('_').Length);
        Assert.DoesNotContain(PasswordGenerator.DefaultSeparator, value);
    }

    [Fact]
    public void EnvSet_Words_StoresAPassphraseUnderTheProject()
    {
        using var harness = Seeded();

        harness.Prompt.Enqueue(Master);
        Assert.Equal(
            CliApp.ExitSuccess,
            harness.Run("project", "set", "billing", "STRIPE_KEY", "--generate", "--words", "6", "--vault", harness.VaultPath));

        Assert.Equal(
            6,
            Read(harness, "env/billing/.env", "STRIPE_KEY").Split(PasswordGenerator.DefaultSeparator).Length);
        Assert.Contains("6-word passphrase generated", harness.Err, StringComparison.Ordinal);
    }

    /// <summary>
    /// <c>set --help</c> lists <c>--generate</c> and points to <c>keypaste generate --help</c> for shaping it, keeping the
    /// shaping flags, which still work, off its short list.
    /// </summary>
    [Theory]
    [InlineData("set")]
    [InlineData("project", "set")]
    public void Help_ListsGenerate_AndPointsToGenerateForTheShapingFlags(params string[] verb)
    {
        using var harness = new CliHarness();

        Assert.Equal(CliApp.ExitSuccess, harness.Run([.. verb, "--help"]));
        Assert.Contains("--generate", harness.Out, StringComparison.Ordinal);
        Assert.Contains("`keypaste generate --help` shows how to shape it", string.Join(' ', harness.Out.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)), StringComparison.Ordinal);

        foreach (var flag in new[] { "--length", "--no-symbols", "--no-lookalikes", "--words", "--separator" })
        {
            Assert.DoesNotContain(flag, harness.Out, StringComparison.Ordinal);
        }
    }

    private static CliHarness Seeded()
    {
        var harness = new CliHarness();
        harness.Prompt.Interactive = false;
        harness.Prompt.Enqueue(Master, Master);
        harness.Run("init", harness.VaultPath);
        harness.Stdout.GetStringBuilder().Clear();
        harness.Stderr.GetStringBuilder().Clear();
        return harness;
    }

    private static string Read(CliHarness harness, string entryPath, string? field = null)
    {
        harness.Stdout.GetStringBuilder().Clear();
        harness.Prompt.Enqueue(Master);

        string[] named = field is null ? [] : ["--field", field];
        Assert.Equal(
            CliApp.ExitSuccess,
            harness.Run([.. new[] { "get", entryPath }, .. named, .. new[] { "--reveal", "--vault", harness.VaultPath }]));

        return harness.Out.Trim();
    }
}
