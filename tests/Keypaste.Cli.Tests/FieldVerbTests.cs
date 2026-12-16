using Keypaste.Core;
using Keypaste.Core.Tests;
using Xunit;

namespace Keypaste.Cli.Tests;

/// <summary>
/// An item's fields from the terminal: <c>get --field</c>, <c>set --field</c>, <c>show</c> and
/// <c>rm --field</c>. Values are typed or piped, never arguments, and never listed.
/// </summary>
[Trait("Level", "Integration")]
public sealed class FieldVerbTests : IDisposable
{
    private const string _master = "field-verb-master";
    private const string _secret = "FIELD-SENTINEL-3b7c";
    private const string _plain = "PLAIN-SENTINEL-91aa";

    private static readonly EntryName _stripe = new("api", "Stripe");

    private readonly CliHarness _harness = new();

    public FieldVerbTests()
    {
        _harness.SeedVault(_master, ("api/Stripe", "login-password"));
        _harness.Prompt.PromptsSeen.Clear();
    }

    public void Dispose() => _harness.Dispose();

    private int Run(params string[] args) => _harness.Run([.. args, "--vault", _harness.VaultPath]);

    /// <summary>Writes untyped fields, then types them as keypaste's next open would, so a command's own writes are all that change the file.</summary>
    private void Seed(params FieldWrite[] writes)
    {
        using var vault = ClaimedVault.Open(_harness.VaultPath, _master);
        vault.SetFields(_stripe, writes);
        vault.Save();
        Core.Upgrades.VaultUpgrade.Run(vault);
    }

    private IReadOnlyList<EntryField> Fields()
    {
        using var vault = ClaimedVault.Open(_harness.VaultPath, _master);
        return vault.Fields(_stripe)!;
    }

    private string? Value(string field)
    {
        using var vault = ClaimedVault.Open(_harness.VaultPath, _master);
        return vault.ReadField(_stripe, field);
    }

    private int Revisions()
    {
        using var vault = ClaimedVault.Open(_harness.VaultPath, _master);
        return vault.ReadHistory(_stripe)!.Count;
    }

    private byte[] Bytes() => File.ReadAllBytes(_harness.VaultPath);

    [Fact]
    public void Set_writes_a_new_field_typed_by_its_guess_and_says_so_by_name_only()
    {
        _harness.Prompt.Enqueue(_master, _secret);

        _harness.AssertExit(ExitCode.Success, Run("set", "api/Stripe", "--field", "STRIPE_SECRET_KEY"));

        Assert.Equal([new EntryField("STRIPE_SECRET_KEY", true, false) { Type = FieldType.Secret, IsTypeGuessed = true }], Fields());
        Assert.Equal(_secret, Value("STRIPE_SECRET_KEY"));
        Assert.Equal([CliHarness.MasterPasswordPrompt, "Value for STRIPE_SECRET_KEY: "], _harness.Prompt.PromptsSeen);
        Assert.Contains("set STRIPE_SECRET_KEY on api/Stripe", _harness.Err, StringComparison.Ordinal);
        Assert.DoesNotContain(_secret, _harness.Err + _harness.Out, StringComparison.Ordinal);
    }

    [Fact]
    public void Set_type_writes_a_new_field_of_that_type_and_an_existing_field_keeps_its_own()
    {
        _harness.Prompt.Enqueue(_master, _plain);
        _harness.AssertExit(ExitCode.Success, Run("set", "api/Stripe", "--field", "Region", "--type", "text"));
        Assert.Equal([new EntryField("Region", false, false) { Type = FieldType.Text, IsTypeGuessed = true }], Fields());

        _harness.Prompt.Enqueue(_master, "us");
        _harness.AssertExit(ExitCode.Success, Run("set", "api/Stripe", "--field", "Region"));
        Assert.Equal([new EntryField("Region", false, false) { Type = FieldType.Text, IsTypeGuessed = true }], Fields());
        Assert.Equal("us", Value("Region"));
    }

    /// <summary>Without <c>--type</c> a new field takes the guesser's type, marked guessed, and only a type a person can be shown is left unprotected.</summary>
    [Theory]
    [InlineData("SUPPORT_EMAIL", "help@acme.dev", FieldType.Email, false)]
    [InlineData("Renews", "2027-01-31", FieldType.Date, false)]
    [InlineData("GITHUB_2FA", "JBSWY3DPEHPK3PXP", FieldType.OneTimeCode, true)]
    [InlineData("DEPLOY_TOKEN", "abc123", FieldType.Secret, true)]
    public void Set_without_a_type_takes_the_guess_marked_guessed(string field, string value, FieldType type, bool isProtected)
    {
        _harness.Prompt.Enqueue(_master, value);

        _harness.AssertExit(ExitCode.Success, Run("set", "api/Stripe", "--field", field));

        Assert.Equal([new EntryField(field, isProtected, false) { Type = type, IsTypeGuessed = true }], Fields());
    }

    /// <summary>A type named on the command line that is looser than keypaste's guess stays a guess until confirmed in the app; one as strict or stricter is kept as given.</summary>
    [Theory]
    [InlineData("API_TOKEN", "sk-proj-0123456789abcdefghij", "text", FieldType.Text, false, true)]
    [InlineData("SUPPORT_EMAIL", "help@acme.dev", "email", FieldType.Email, false, false)]
    [InlineData("SUPPORT_EMAIL", "help@acme.dev", "secret", FieldType.Secret, true, false)]
    [InlineData("STRIPE_KEY", "{REF:P@I:46C9B1FFBD4ABC4BBB260C6190BAD20C}", "reference", FieldType.Reference, true, false)]
    public void Set_type_looser_than_the_guess_stays_a_guess(string field, string value, string token, FieldType type, bool isProtected, bool guessed)
    {
        _harness.Prompt.Enqueue(_master, value);

        _harness.AssertExit(ExitCode.Success, Run("set", "api/Stripe", "--field", field, "--type", token));

        Assert.Equal([new EntryField(field, isProtected, false) { Type = type, IsTypeGuessed = guessed }], Fields());
    }

    /// <summary>A value that does not fit the type named is refused, naming no value, and nothing is written.</summary>
    [Theory]
    [InlineData("date", "next tuesday", "is not a date written yyyy-MM-dd")]
    [InlineData("checkbox", "maybe", "is not true or false")]
    [InlineData("otp", "not a setup key!", "is not a one-time code's setup key")]
    [InlineData("reference", "sk-pasted-value", "is not a whole reference")]
    public void Set_type_refuses_a_value_that_does_not_fit(string type, string value, string said)
    {
        _harness.Prompt.Enqueue(_master, value);
        var before = Bytes();

        _harness.AssertExit(ExitCode.UsageError, Run("set", "api/Stripe", "--field", "X", "--type", type));

        Assert.Equal(before, Bytes());
        Assert.Contains(said, _harness.Err, StringComparison.Ordinal);
        Assert.DoesNotContain(value, _harness.Err, StringComparison.Ordinal);
    }

    [Fact]
    public void Set_three_fields_is_one_revision_asking_for_each_value_in_turn()
    {
        _harness.Prompt.Enqueue(_master, "1", "2", "3");

        _harness.AssertExit(ExitCode.Success, Run("set", "api/Stripe", "--field", "A", "--field", "B", "--field", "C"));

        Assert.Equal(1, Revisions());
        Assert.Equal("1", Value("A"));
        Assert.Equal("2", Value("B"));
        Assert.Equal("3", Value("C"));
        Assert.Equal([CliHarness.MasterPasswordPrompt, "Value for A: ", "Value for B: ", "Value for C: "], _harness.Prompt.PromptsSeen);
    }

    [Fact]
    public void Set_asks_twice_for_each_value_when_a_person_is_typing_and_a_mismatch_writes_nothing()
    {
        _harness.Prompt.Interactive = true;
        _harness.Prompt.Enqueue(_master, "one", "one", "two", "different");
        var before = Bytes();

        _harness.AssertExit(ExitCode.UsageError, Run("set", "api/Stripe", "--field", "A", "--field", "B"));

        Assert.Equal(before, Bytes());
        Assert.Contains("nothing was saved", _harness.Err, StringComparison.Ordinal);
    }

    [Fact]
    public void Set_type_naming_an_existing_field_is_refused_before_any_value_is_asked()
    {
        Seed(new FieldWrite("KEY", "k"));
        _harness.Prompt.PromptsSeen.Clear();
        _harness.Prompt.Enqueue(_master, "new");
        var before = Bytes();

        _harness.AssertExit(ExitCode.UsageError, Run("set", "api/Stripe", "--field", "KEY", "--type", "text"));

        Assert.Equal(before, Bytes());
        Assert.Equal([CliHarness.MasterPasswordPrompt], _harness.Prompt.PromptsSeen);
        Assert.Contains("keeps its type", _harness.Err, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("otp")]
    [InlineData("Password")]
    [InlineData("password")]
    [InlineData("TOTP Seed")]
    [InlineData("KPXC_X")]
    [InlineData(" edge")]
    [InlineData("")]
    public void A_refused_name_is_a_usage_error_before_the_vault_opens(string name)
    {
        var before = Bytes();

        _harness.AssertExit(ExitCode.UsageError, Run("set", "api/Stripe", "--field", name));
        _harness.AssertExit(ExitCode.UsageError, Run("rm", "api/Stripe", "--field", name));

        Assert.Equal(before, Bytes());
        Assert.Empty(_harness.Prompt.PromptsSeen);
    }

    [Theory]
    [InlineData("--field", "A", "--field", "A")]
    [InlineData("--type", "secret")]
    [InlineData("--field", "A", "--type", "hidden")]
    [InlineData("--field", "A", "--type", "file")]
    [InlineData("--field", "A", "--type", "passkey")]
    [InlineData("--field", "A", "--generate")]
    public void Malformed_set_lines_are_usage_errors_before_the_vault_opens(params string[] extra)
    {
        _harness.AssertExit(ExitCode.UsageError, Run(["set", "api/Stripe", .. extra]));

        Assert.Empty(_harness.Prompt.PromptsSeen);
    }

    [Fact]
    public void Set_field_on_an_entry_that_is_not_there_is_not_found_and_creates_nothing()
    {
        _harness.Prompt.Enqueue(_master, "v");
        var before = Bytes();

        _harness.AssertExit(ExitCode.NotFound, Run("set", "api/Nobody", "--field", "KEY"));

        Assert.Equal(before, Bytes());
    }

    [Fact]
    public void Get_field_copies_by_default_and_prints_only_when_asked()
    {
        Seed(new FieldWrite("STRIPE_SECRET_KEY", _secret));

        string? copied = null;
        _harness.ClearStrategy.DuringWait = () => copied = _harness.Clipboard.Content;

        _harness.Prompt.Enqueue(_master);
        _harness.AssertExit(ExitCode.Success, Run("get", "api/Stripe", "--field", "STRIPE_SECRET_KEY"));
        Assert.Equal(_secret, copied);
        Assert.Equal(TimeSpan.FromSeconds(15), _harness.ClearStrategy.RequestedDelay);
        Assert.True(_harness.ClearStrategy.Cleared);
        Assert.DoesNotContain(_secret, _harness.Out, StringComparison.Ordinal);

        _harness.Prompt.Enqueue(_master);
        _harness.AssertExit(ExitCode.Success, Run("get", "api/Stripe", "--field", "STRIPE_SECRET_KEY", "--reveal"));
        Assert.Equal(_secret + Environment.NewLine, _harness.Out);
    }

    [Theory]
    [InlineData("")]
    [InlineData("title")]
    public void Get_field_refuses_an_empty_name_and_the_title_before_the_vault_opens(string name)
    {
        _harness.AssertExit(ExitCode.UsageError, Run("get", "api/Stripe", "--field", name));

        Assert.Empty(_harness.Prompt.PromptsSeen);
        Assert.Null(_harness.Clipboard.Content);
    }

    /// <summary><c>--field</c> takes any field, a standard one in any case, as <c>get</c> reads the password without it.</summary>
    [Theory]
    [InlineData("password", "login-password")]
    [InlineData("Password", "login-password")]
    [InlineData("username", "stripe-user")]
    [InlineData("url", "https://stripe.example")]
    [InlineData("URL", "https://stripe.example")]
    [InlineData("notes", "a note")]
    public void Get_field_reads_a_standard_field(string name, string expected)
    {
        using (var vault = ClaimedVault.Open(_harness.VaultPath, _master))
        {
            vault.UpdateEntry(vault.Find(_stripe)! with { Username = "stripe-user", Url = "https://stripe.example", Notes = "a note" });
            vault.Save();
        }

        _harness.Prompt.Enqueue(_master);
        _harness.AssertExit(ExitCode.Success, Run("get", "api/Stripe", "--field", name, "--reveal"));

        Assert.Equal(expected + Environment.NewLine, _harness.Out);
    }

    [Fact]
    public void Get_field_of_an_empty_standard_field_is_not_found()
    {
        _harness.Prompt.Enqueue(_master);

        _harness.AssertExit(ExitCode.NotFound, Run("get", "api/Stripe", "--field", "username", "--reveal"));

        Assert.Contains("keypaste get: 'api/Stripe' has no field 'username'", _harness.Err, StringComparison.Ordinal);
        Assert.Empty(_harness.Out);
    }

    [Fact]
    public void Get_field_that_is_not_there_is_not_found()
    {
        _harness.Prompt.Enqueue(_master);

        _harness.AssertExit(ExitCode.NotFound, Run("get", "api/Stripe", "--field", "ABSENT"));

        Assert.Contains("has no field 'ABSENT'", _harness.Err, StringComparison.Ordinal);
        Assert.Null(_harness.Clipboard.Content);
    }

    [Fact]
    public void Show_names_fields_and_their_types_and_never_a_value()
    {
        Seed(new FieldWrite("Region", _plain, Type: FieldType.Text), new FieldWrite("STRIPE_SECRET_KEY", _secret, Type: FieldType.Secret));

        _harness.Prompt.Enqueue(_master);
        _harness.AssertExit(ExitCode.Success, Run("show", "api/Stripe"));
        Assert.Contains("  Region             ********  text" + Environment.NewLine, _harness.Out, StringComparison.Ordinal);
        Assert.Contains("  STRIPE_SECRET_KEY  ********  secret" + Environment.NewLine, _harness.Out, StringComparison.Ordinal);

        _harness.Stdout.GetStringBuilder().Clear();
        _harness.Prompt.Enqueue(_master);
        _harness.AssertExit(ExitCode.Success, Run("show", "api/Stripe", "--json"));
        Assert.Contains(
            """{"name":"Region","type":"text","release":"value","standard":false,"readonly":false},{"name":"STRIPE_SECRET_KEY","type":"secret","release":"value","standard":false,"readonly":false}""",
            _harness.Out,
            StringComparison.Ordinal);

        Assert.DoesNotContain(_secret, _harness.Out + _harness.Err, StringComparison.Ordinal);
        Assert.DoesNotContain(_plain, _harness.Out + _harness.Err, StringComparison.Ordinal);
    }

    [Fact]
    public void Show_marks_KeePassXC_attributes_read_only()
    {
        var path = Path.Combine(_harness.Directory, "foreign.kdbx");
        Keypaste.Core.Internal.KeePassInterop.WriteForeignUnchecked(path, System.Text.Encoding.UTF8.GetBytes(_master), null, "AES-KDF", "AES-256");

        _harness.Prompt.Enqueue(_master);
        _harness.AssertExit(ExitCode.Success, _harness.Run("show", "Banking/Checking", "--vault", path));

        Assert.Contains("one-time code, read-only" + Environment.NewLine, _harness.Out, StringComparison.Ordinal);
    }

    [Fact]
    public void Rm_field_removes_one_field_in_one_revision_asking_nothing()
    {
        Seed(new FieldWrite("KEY", _secret), new FieldWrite("OTHER", "o"));
        var revisions = Revisions();

        _harness.Prompt.Enqueue(_master);
        _harness.AssertExit(ExitCode.Success, Run("rm", "api/Stripe", "--field", "KEY"));

        Assert.Equal([new EntryField("OTHER", true, false) { Type = FieldType.Secret, IsTypeGuessed = true }], Fields());
        Assert.Equal(revisions + 1, Revisions());
        Assert.StartsWith("  ✓ removed KEY from api/Stripe · its value stays in history" + Environment.NewLine, _harness.Err, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("rm", "api/Stripe", "--field")]
    [InlineData("rm", "api/Stripe", "--field", "KEY", "--attachment", "a.txt")]
    public void Malformed_field_lines_are_usage_errors_before_the_vault_opens(params string[] args)
    {
        _harness.AssertExit(ExitCode.UsageError, Run(args));

        Assert.Empty(_harness.Prompt.PromptsSeen);
    }

    [Fact]
    public void Rm_field_on_an_item_that_is_not_there_is_not_found()
    {
        _harness.Prompt.Enqueue(_master);
        _harness.AssertExit(ExitCode.NotFound, Run("rm", "api/Nobody", "--field", "KEY"));
        Assert.Contains("keypaste rm: no item 'api/Nobody'", _harness.Err, StringComparison.Ordinal);
    }
}
