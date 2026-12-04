using Keypaste.Core;
using Xunit;

namespace Keypaste.Cli.Tests;

/// <summary>
/// <c>keypaste generate</c>, the one verb that prints a secret and stores nothing: a password by
/// <c>set --generate</c>'s recipe, or a passphrase with <c>--words N</c>.
/// </summary>
/// <remarks>
/// It must print <em>only</em> the value on stdout, which is stricter than printing the value: a
/// provenance line, a prompt or a trailing note on the same stream would all satisfy the loose reading
/// and break <c>keypaste generate &gt; password.txt</c>. So the assertion is on the whole of stdout,
/// not on a substring of it.
/// </remarks>
[Trait("Level", "Integration")]
public sealed class GenerateCommandTests
{
    [Fact]
    public void Words_PrintsOnlyThePassphraseOnStdout()
    {
        using var harness = new CliHarness();

        Assert.Equal(CliApp.ExitSuccess, harness.Run("generate", "--words", "6"));

        var lines = harness.Out.Split('\n', StringSplitOptions.RemoveEmptyEntries);

        Assert.Single(lines);

        var pieces = lines[0].Trim().Split(PasswordGenerator.DefaultSeparator);
        var known = VendoredWords();

        Assert.Equal(6, pieces.Length);
        Assert.All(pieces, piece => Assert.Contains(piece, known));
    }

    /// <summary>
    /// What the passphrase is made of is on stderr, where a redirect does not take it.
    /// </summary>
    /// <remarks>
    /// The list, its size and the entropy the chosen count buys are stated where a person choosing a
    /// count can read them. Stderr must not restate the value, or the split-stream
    /// discipline above buys nothing.
    /// </remarks>
    [Fact]
    public void Words_PutsTheListAndTheBitsOnStderr()
    {
        using var harness = new CliHarness();

        harness.Run("generate", "--words", "6");

        Assert.Contains(WordList.Provenance, harness.Err, StringComparison.Ordinal);
        Assert.Contains("7,776", harness.Err, StringComparison.Ordinal);
        Assert.Contains("78 bits", harness.Err, StringComparison.Ordinal);
        Assert.DoesNotContain(harness.Out.Trim(), harness.Err, StringComparison.Ordinal);
    }

    [Fact]
    public void Words_SaysThatNothingWasStored()
    {
        using var harness = new CliHarness();

        harness.Run("generate", "--words", "6");

        Assert.Contains("Nothing was stored", harness.Err, StringComparison.Ordinal);
    }

    /// <summary>
    /// The verb needs no vault, no master password and no prompt.
    /// </summary>
    /// <remarks>
    /// The harness's prompt queue is left empty on purpose: a verb that reached for a master
    /// password would drain it and fail. Nothing is enqueued and no vault is created, so this also
    /// covers the case of somebody choosing a passphrase before they have a vault to put it in.
    /// </remarks>
    [Fact]
    public void Words_NeedsNoVaultAndPromptsForNothing()
    {
        using var harness = new CliHarness();
        harness.Prompt.Interactive = false;

        Assert.Equal(CliApp.ExitSuccess, harness.Run("generate", "--words", "6"));
        Assert.False(File.Exists(harness.VaultPath));
    }

    /// <summary>Bare, it prints a password by <c>set --generate</c>'s default recipe, and only that, on stdout.</summary>
    [Fact]
    public void BareGenerate_PrintsOnlyAPasswordByTheDefaultRecipe()
    {
        using var harness = new CliHarness();

        Assert.Equal(CliApp.ExitSuccess, harness.Run("generate"));

        var lines = harness.Out.Split('\n', StringSplitOptions.RemoveEmptyEntries);
        var password = Assert.Single(lines).TrimEnd('\r');
        Assert.Equal(PasswordGenerator.DefaultLength, password.Length);
        Assert.Equal(
            $"{PasswordGenerator.DefaultLength}-character password, about {SecretRecipe.Default.Bits:F0} bits. Nothing was stored." + Environment.NewLine,
            harness.Err);
        Assert.False(File.Exists(harness.VaultPath));
    }

    /// <summary>It takes <c>set</c>'s shaping flags, so a recipe can be tried here before it is stored.</summary>
    [Fact]
    public void TheShapingFlags_ShapeThePassword()
    {
        using var harness = new CliHarness();

        Assert.Equal(CliApp.ExitSuccess, harness.Run("generate", "--length", "40", "--no-symbols", "--no-lookalikes"));

        var password = harness.Out.Trim();
        Assert.Equal(40, password.Length);
        Assert.All(password, c => Assert.True(char.IsAsciiLetterOrDigit(c), $"'{c}' is not a letter or digit"));
        Assert.DoesNotContain(password, PasswordGenerator.Lookalikes.Contains);
        Assert.StartsWith("40-character password, about ", harness.Err, StringComparison.Ordinal);
    }

    /// <summary>Each character set is its own switch, and the symbols, the left-out characters and the minimums are honoured.</summary>
    [Fact]
    public void Each_set_the_symbols_the_left_out_characters_and_the_minimums_shape_the_password()
    {
        using var harness = new CliHarness();

        Assert.Equal(
            CliApp.ExitSuccess,
            harness.Run("generate", "--length", "16", "--no-upper", "--symbols", "!$", "--exclude", "abc", "--min-digits", "3", "--min-symbols", "2"));

        var password = harness.Out.Trim();
        Assert.Equal(16, password.Length);
        Assert.DoesNotContain(password, char.IsAsciiLetterUpper);
        Assert.DoesNotContain(password, "abc".Contains);
        Assert.All(password.Where(c => !char.IsAsciiLetterOrDigit(c)), c => Assert.Contains(c, "!$"));
        Assert.True(password.Count(char.IsAsciiDigit) >= 3, password);
        Assert.True(password.Count(c => c is '!' or '$') >= 2, password);
    }

    /// <summary>A site's rules, given or bundled, shape the password; Apple's file gives apple.com 8 to 63 characters with every kind.</summary>
    [Fact]
    public void Rules_and_a_site_shape_the_password()
    {
        using var rules = new CliHarness();
        Assert.Equal(CliApp.ExitSuccess, rules.Run("generate", "--rules", "minlength: 12; maxlength: 14; required: digit; allowed: lower;"));
        var password = rules.Out.Trim();
        Assert.Equal(14, password.Length);
        Assert.All(password, c => Assert.True(char.IsAsciiLetterLower(c) || char.IsAsciiDigit(c), $"'{c}' is outside the rules"));
        Assert.Contains(password, char.IsAsciiDigit);

        using var site = new CliHarness();
        Assert.Equal(CliApp.ExitSuccess, site.Run("generate", "--site", "https://appleid.apple.com", "--length", "30"));
        Assert.Equal(30, site.Out.Trim().Length);
    }

    [Fact]
    public void Capitalize_and_number_shape_the_passphrase()
    {
        using var harness = new CliHarness();

        Assert.Equal(CliApp.ExitSuccess, harness.Run("generate", "--words", "6", "--capitalize", "--number"));

        var words = harness.Out.Trim().Split(PasswordGenerator.DefaultSeparator);
        Assert.Equal(6, words.Length);
        Assert.All(words, word => Assert.True(char.IsAsciiLetterUpper(word[0]), word));
        Assert.Single(harness.Out, char.IsAsciiDigit);
    }

    /// <summary>
    /// Every recipe mistake is a usage error naming it, with an empty stdout. The bounds and separators themselves are
    /// the generators' rules, tested in Core; these rows are the parser's own rules and one row for each of theirs.
    /// </summary>
    [Theory]
    [InlineData("--separator only means something with --words", "--separator", "_")]
    [InlineData("--words and --length describe different kinds of secret; pick one", "--words", "6", "--length", "30")]
    [InlineData("--words and --no-symbols describe different kinds of secret; pick one", "--words", "6", "--no-symbols")]
    [InlineData("--words and --no-lookalikes describe different kinds of secret; pick one", "--words", "6", "--no-lookalikes")]
    [InlineData("--words and --min-digits describe different kinds of secret; pick one", "--words", "6", "--min-digits", "2")]
    [InlineData("--words and --site describe different kinds of secret; pick one", "--words", "6", "--site", "apple.com")]
    [InlineData("--capitalize only means something with --words", "--capitalize")]
    [InlineData("--number only means something with --words", "--number")]
    [InlineData("--min-digits needs a whole number", "--min-digits", "two")]
    [InlineData("the minimums need at least 22 characters, and the password is 20", "--min-digits", "10", "--min-symbols", "10")]
    [InlineData("a symbol set takes printable punctuation only, and 'a' is not", "--symbols", "!a")]
    [InlineData("every one of the digits is left out", "--exclude", "0123456789")]
    [InlineData("--no-symbols and --symbols contradict each other; pick one", "--no-symbols", "--symbols", "!")]
    [InlineData("--rules and --site each give the rules; pick one", "--rules", "minlength: 10", "--site", "apple.com")]
    [InlineData("--site decides which characters to use, so --no-digits can't go with it", "--site", "apple.com", "--no-digits")]
    [InlineData("no password rules known for 'example.org'; give the site's own with --rules", "--site", "example.org")]
    [InlineData("--rules: a '[' listing characters is never closed with ']'", "--rules", "required: [abc")]
    [InlineData("apple.com's rules: the rules allow 8 to 63 characters, and 70 was asked for", "--site", "apple.com", "--length", "70")]
    [InlineData("--length needs a whole number of characters", "--length", "-4")]
    [InlineData("a generated password must be between 8 and 256 characters", "--length", "7")]
    [InlineData("--words needs a whole number of words", "--words", "six")]
    [InlineData("a generated passphrase must be between 6 and 32 words", "--words", "33")]
    [InlineData("--separator needs a single character", "--words", "6", "--separator", "ab")]
    [InlineData("--separator needs a single character", "--words", "6", "--separator", "")]
    [InlineData("'-' appears inside the words themselves, so it cannot separate them", "--words", "6", "--separator", "-")]
    public void ARecipeMistake_IsAUsageError_NamingIt_WithAnEmptyStdout(string refusal, params string[] args)
    {
        using var harness = new CliHarness();

        Assert.Equal(CliApp.ExitUsageError, harness.Run(["generate", .. args]));
        Assert.Empty(harness.Out);
        Assert.Equal($"keypaste generate: {refusal}" + Environment.NewLine, harness.Err);
    }

    [Fact]
    public void Separator_IsHonoured()
    {
        using var harness = new CliHarness();

        Assert.Equal(CliApp.ExitSuccess, harness.Run("generate", "--words", "7", "--separator", "_"));

        var value = harness.Out.Trim();

        Assert.Equal(7, value.Split('_').Length);
        Assert.DoesNotContain(PasswordGenerator.DefaultSeparator, value);
    }

    [Fact]
    public void AnOperand_IsAUsageError()
    {
        using var harness = new CliHarness();

        Assert.Equal(CliApp.ExitUsageError, harness.Run("generate", "6"));
        Assert.Empty(harness.Out);
    }

    [Fact]
    public void Help_SaysNothingIsStored_NamesTheBounds_AndListsEveryShapingFlag()
    {
        using var harness = new CliHarness();

        Assert.Equal(CliApp.ExitSuccess, harness.Run("generate", "--help"));
        Assert.StartsWith("print a password, or a passphrase with --words; it is not stored", harness.Out, StringComparison.Ordinal);
        Assert.Contains("32", harness.Out, StringComparison.Ordinal);

        foreach (var flag in new[]
        {
            "--length", "--no-upper", "--no-lower", "--no-digits", "--no-symbols", "--symbols", "--exclude", "--no-lookalikes",
            "--min-digits", "--min-symbols", "--rules", "--site", "--words", "--separator", "--capitalize", "--number",
        })
        {
            Assert.Contains(flag, harness.Out, StringComparison.Ordinal);
        }

        Assert.All(harness.Out.Split(Environment.NewLine), line => Assert.True(line.Length <= 80, $"{line.Length} columns: {line}"));
    }

    /// <summary>The words, read from the vendored file rather than from the shipped list.</summary>
    private static HashSet<string> VendoredWords()
    {
        var directory = AppContext.BaseDirectory;
        while (!File.Exists(Path.Combine(directory, "keypaste.slnx")))
        {
            var parent = Path.GetDirectoryName(directory.TrimEnd(Path.DirectorySeparatorChar));
            Assert.False(string.IsNullOrEmpty(parent), "this test must run from inside a checkout");
            directory = parent!;
        }

        return File
            .ReadAllLines(Path.Combine(directory, "third_party", "eff-large-wordlist", "eff_large_wordlist.txt"))
            .Where(line => line.Length > 0)
            .Select(line => line[(line.IndexOf('\t', StringComparison.Ordinal) + 1)..])
            .ToHashSet(StringComparer.Ordinal);
    }
}
