using System.Buffers.Text;
using System.Globalization;
using System.Text.Json;
using Keypaste.Cli.Clipboard;
using Keypaste.Cli.Commands;
using Keypaste.Core;
using Keypaste.Core.Audit;
using Keypaste.Core.Home;
using Keypaste.Core.Online;
using Keypaste.Core.Ownership;
using Keypaste.Core.Tests;
using Xunit;

namespace Keypaste.Cli.Tests;

/// <summary>
/// <c>keypaste share</c> against a fake share service: where the link goes, what is said about it,
/// and every refusal that has to happen before a vault is unlocked or anything is uploaded.
/// </summary>
[Trait("Level", "Integration")]
public sealed class ShareVerbTests : IDisposable
{
    private const string _master = "share-master-5e1d";
    private const string _stripeValue = "sk_live_THE-VALUE-THAT-MUST-NOT-PRINT";

    private readonly CliHarness _cli = new();
    private readonly FakeShareServer _server = new();

    public ShareVerbTests()
    {
        _cli.SeedVault(
            _master,
            ("env/acme-api/STRIPE_KEY", _stripeValue),
            ("Banking/Chase", "chase-password-1"),
            ("Work/Chase", "chase-password-2"));
        _cli.Environment[KeypasteHome.EnvironmentVariable] = Home;
        TestAccount.SignIn(Home);
        TestAccount.AgreeToTerms(Home);
        _cli.Prompt.PromptsSeen.Clear();
        _cli.Prompt.SecretPrompts.Clear();
        _cli.Prompt.IssuedSecrets.Clear();
    }

    private string Home => Path.Combine(_cli.Directory, "home");

    public void Dispose()
    {
        _server.Dispose();
        _cli.Dispose();
    }

    private int Share(params string[] args)
    {
        _cli.Prompt.Enqueue(_master);
        return CliApp.Run(["share", .. args, "--vault", _cli.VaultPath], _cli.NewContext(shareTransport: _server));
    }

    /// <summary>A link that opens without a passphrase, for the tests about everything else.</summary>
    private string CreatePrinted(params string[] args)
    {
        _cli.AssertExit(ExitCode.Success, Share(["env/acme-api/STRIPE_KEY", "--reveal", "--no-passphrase", .. args]));
        var link = _cli.Out.Trim();
        Clear();
        return link;
    }

    /// <summary>
    /// A share id as the service makes one, 16 bytes in base64url, beginning with <paramref name="lead"/>; a random id
    /// begins with <c>-</c> one time in 64 and with <c>--</c> one in 4096, so a test that types an id fixes it.
    /// </summary>
    private static string IdStartingWith(params byte[] lead) =>
        Base64Url.EncodeToString([.. lead, .. Enumerable.Range(1, 16 - lead.Length).Select(i => (byte)i)]);

    private void Clear()
    {
        _cli.Stdout.GetStringBuilder().Clear();
        _cli.Stderr.GetStringBuilder().Clear();
    }

    private static string[] Lines(string text) => text.Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries);

    private string Audit()
    {
        var path = KeypasteHome.AuditPath(Home);
        if (!File.Exists(path))
        {
            return string.Empty;
        }

        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    [Fact]
    public void A_share_and_its_revoke_name_the_items_uuid_on_their_lines_and_its_listing()
    {
        string uuid;
        using (var vault = ClaimedVault.Open(_cli.VaultPath, _master))
        {
            uuid = vault.Find(new EntryName("env/acme-api", "STRIPE_KEY"))!.Uuid!;
        }

        _server.NextIds.Enqueue(IdStartingWith(0x37, 0x91));
        Assert.True(ShareLink.TryParse(CreatePrinted(), out var id, out _));

        _cli.AssertExit(ExitCode.Success, Share("ls", "--json", "--offline"));
        using (var json = JsonDocument.Parse(_cli.Out))
        {
            Assert.Equal(uuid, Assert.Single(json.RootElement.EnumerateArray()).GetProperty("item").GetString());
        }

        Clear();
        _cli.AssertExit(ExitCode.Success, Share("revoke", id));

        Assert.True(AuditReader.TryRead(KeypasteHome.AuditPath(Home), out var lines, out _, out var error), error);
        Assert.Equal([("share-created", uuid), ("share-revoked", uuid)], lines.Select(line => (line.Method, line.Item)));
    }

    private string LocalExpiry(TimeSpan ttl) =>
        TimeZoneInfo.ConvertTime(_server.Now + ttl, TimeZoneInfo.Local).ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);

    [Fact]
    public void Share_CopiesTheLink_AndPrintsTheRule_AndAGeneratedPassphraseNeverLoggedOrInTheLink()
    {
        string? copied = null;
        _cli.ClearStrategy.DuringWait = () => copied = _cli.Clipboard.Content;

        var exit = Share("env/acme-api/STRIPE_KEY");

        _cli.AssertExit(ExitCode.Success, exit);
        Assert.NotNull(copied);
        Assert.True(ShareLink.TryParse(copied, out var id, out var key));
        Assert.StartsWith("https://share.keypaste.com/#", copied, StringComparison.Ordinal);
        var line = Assert.Single(Lines(_cli.Err), line => line.StartsWith("  passphrase: ", StringComparison.Ordinal));
        Assert.EndsWith(" · send it another way than the link", line, StringComparison.Ordinal);
        var passphrase = line["  passphrase: ".Length..line.IndexOf(" · ", StringComparison.Ordinal)];
        Assert.Equal(6, passphrase.Split('.').Length);
        Assert.False(ShareCrypto.TryOpen(_server.Shares[id].Envelope, key, ReadOnlySpan<char>.Empty, out _, out _));
        Assert.True(ShareCrypto.TryOpen(_server.Shares[id].Envelope, key, passphrase, out var payload, out _));
        Assert.Equal(_stripeValue, Assert.Single(payload.Fields).Value);
        Assert.DoesNotContain(passphrase, copied, StringComparison.Ordinal);
        Assert.DoesNotContain(passphrase, Audit(), StringComparison.Ordinal);
        Assert.DoesNotContain(passphrase, _server.Transcript, StringComparison.Ordinal);
        Assert.DoesNotContain(_cli.Prompt.SecretPrompts, prompt => prompt.Contains("assphrase", StringComparison.Ordinal));

        Assert.Empty(_cli.Out);
        Assert.Contains($"  ✓ link copied · 1 view · expires {LocalExpiry(TimeSpan.FromHours(24))}", _cli.Err, StringComparison.Ordinal);
        // Spaced, because a generated passphrase on stderr may hold a word such as "deviation".
        Assert.DoesNotContain(" via ", _cli.Err, StringComparison.Ordinal);
        Assert.DoesNotContain(key, _cli.Err, StringComparison.Ordinal);
        Assert.Equal(TimeSpan.FromSeconds(GetCommand.DefaultTimeoutSeconds), _cli.ClearStrategy.RequestedDelay);
        Assert.True(_cli.ClearStrategy.Cleared);

        Assert.Contains("\"method\":\"share-created\"", Audit(), StringComparison.Ordinal);
        Assert.Contains("\"actor\":\"terminal\"", Audit(), StringComparison.Ordinal);
        Assert.DoesNotContain(key, Audit(), StringComparison.Ordinal);
    }

    /// <summary>The link carries the key, so a clipboard whose system cannot say whether it still holds the link is cleared anyway.</summary>
    [Fact]
    public void Share_WhenTheSystemCannotSayWhatTheClipboardHolds_TheLinkIsStillCleared()
    {
        _cli.Clipboard.CannotSay = true;

        _cli.AssertExit(ExitCode.Success, Share("env/acme-api/STRIPE_KEY"));

        Assert.True(_cli.ClearStrategy.Cleared);
        Assert.Null(_cli.Clipboard.Content);
    }

    [Fact]
    public void Share_ALinkThatCouldNotBeCleared_IsStillMadeAndSaysTheCopyMayStillBeThere()
    {
        _cli.Clipboard.RefusedClears = 1;

        _cli.AssertExit(ExitCode.Success, Share("env/acme-api/STRIPE_KEY"));

        Assert.Contains("keypaste share: could not clear the clipboard", _cli.Err, StringComparison.Ordinal);
        Assert.Contains("The copy may still be on it", _cli.Err, StringComparison.Ordinal);
    }

    [Fact]
    public void Share_Print_PutsOnlyTheLinkOnStdout()
    {
        var exit = Share("STRIPE_KEY", "--reveal", "--views", "3", "--ttl", "1h", "--to", "sam@acme.dev");

        _cli.AssertExit(ExitCode.Success, exit);
        var lines = _cli.Out.Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries);
        var link = Assert.Single(lines);
        Assert.True(ShareLink.TryParse(link, out _, out var key));
        Assert.Equal(0, _cli.Clipboard.SetCount);
        Assert.Contains($"  ✓ link created · 3 views · expires {LocalExpiry(TimeSpan.FromHours(1))}", _cli.Err, StringComparison.Ordinal);
        Assert.DoesNotContain(key, _cli.Err, StringComparison.Ordinal);
        Assert.Contains("\"views\":3", _server.Requests[0].Body, StringComparison.Ordinal);
        Assert.Contains("\"ttl_seconds\":3600", _server.Requests[0].Body, StringComparison.Ordinal);
        Assert.DoesNotContain("sam@acme.dev", _server.Transcript, StringComparison.Ordinal);
    }

    private static string TermsLine => $"  keypaste's online services have terms of use, version {Core.Terms.TermsOfUse.Carried.Version}: https://keypaste.com/terms";

    private void ForgetTheTerms() => File.Delete(KeypasteHome.SettingsPath(Home));

    [Fact]
    public void A_share_on_keypaste_com_without_the_terms_shows_where_they_are_asks_once_and_records_the_agreement()
    {
        ForgetTheTerms();
        _cli.Prompt.Interactive = true;
        _cli.Prompt.Enqueue("y", _master);

        _cli.AssertExit(ExitCode.Success, CliApp.Run(["share", "env/acme-api/STRIPE_KEY", "--reveal", "--vault", _cli.VaultPath], _cli.NewContext(shareTransport: _server)));

        var terms = Core.Terms.TermsOfUse.Carried;
        Assert.Contains($"  {terms.Status}: https://keypaste.com/terms", Lines(_cli.Err));
        Assert.Contains(terms.OpeningParagraphs[0], _cli.Err, StringComparison.Ordinal);
        Assert.Equal("Agree to them? [y/N] ", _cli.Prompt.PromptsSeen[0]);
        Assert.True(terms.AreAgreedIn(Core.Settings.AppSettings.Load(KeypasteHome.SettingsPath(Home))));
        Assert.True(ShareLink.TryParse(Assert.Single(Lines(_cli.Out)), out var id, out var key));
        var remembered = File.ReadAllText(KeypasteHome.SettingsPath(Home));
        Assert.DoesNotContain(key, remembered, StringComparison.Ordinal);
        Assert.DoesNotContain(id, remembered, StringComparison.Ordinal);

        Clear();
        _cli.Prompt.PromptsSeen.Clear();
        _cli.AssertExit(ExitCode.Success, Share("env/acme-api/STRIPE_KEY", "--reveal"));
        Assert.DoesNotContain("terms of use", _cli.Err, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Agree to them? [y/N] ", _cli.Prompt.PromptsSeen);
    }

    [Fact]
    public void Declining_the_terms_uploads_nothing_and_records_nothing()
    {
        ForgetTheTerms();
        _cli.Prompt.Interactive = true;
        _cli.Prompt.Enqueue("n");

        _cli.AssertExit(ExitCode.Refused, CliApp.Run(["share", "env/acme-api/STRIPE_KEY", "--reveal", "--vault", _cli.VaultPath], _cli.NewContext(shareTransport: _server)));

        Assert.Contains("keypaste share: the terms of use were not agreed to, so nothing was sent", _cli.Err, StringComparison.Ordinal);
        Assert.Empty(_server.Requests);
        Assert.Empty(_cli.Out);
        Assert.False(File.Exists(KeypasteHome.SettingsPath(Home)));
    }

    [Fact]
    public void A_piped_share_without_the_terms_is_refused_before_the_vault_is_unlocked()
    {
        ForgetTheTerms();

        _cli.AssertExit(ExitCode.UsageError, CliApp.Run(["share", "env/acme-api/STRIPE_KEY", "--reveal", "--vault", _cli.VaultPath], _cli.NewContext(shareTransport: _server)));

        Assert.Contains(TermsLine, Lines(_cli.Err));
        Assert.Contains("keypaste share: agree to the terms of use first, in a terminal or in the keypaste app", _cli.Err, StringComparison.Ordinal);
        Assert.Empty(_cli.Prompt.SecretPrompts);
        Assert.Empty(_server.Requests);
    }

    [Fact]
    [System.Runtime.Versioning.UnsupportedOSPlatform("windows")]
    public void An_agreement_that_cannot_be_kept_holds_for_the_share_and_asks_again_next_time()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Unix file modes do not exist on Windows");
        Assert.SkipWhen(string.Equals(Environment.UserName, "root", StringComparison.Ordinal), "the test runs as root, which may write anywhere");

        // The files a share itself writes are there already, so only app.toml can't be made.
        CreatePrinted();
        ForgetTheTerms();
        _cli.Prompt.Interactive = true;
        File.SetUnixFileMode(Home, UnixFileMode.UserRead | UnixFileMode.UserExecute);

        try
        {
            for (var share = 0; share < 2; share++)
            {
                Clear();
                _cli.Prompt.Enqueue("y", _master);
                _cli.AssertExit(ExitCode.Success, CliApp.Run(["share", "env/acme-api/STRIPE_KEY", "--reveal", "--vault", _cli.VaultPath], _cli.NewContext(shareTransport: _server)));
                Assert.Contains("  agreed for this command; keypaste could not keep it in app.toml, so it asks again next time", Lines(_cli.Err));
                Assert.True(ShareLink.TryParse(Assert.Single(Lines(_cli.Out)), out _, out _));
            }
        }
        finally
        {
            File.SetUnixFileMode(Home, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
    }

    [Theory]
    [InlineData("[[internet]]\noffline_mode = 1\n", ExitCode.Refused, "Offline mode is on; turn it off in keypaste's Settings")]
    [InlineData("this is = not [[ a settings file\n", ExitCode.UsageError, "app.toml can't be read, and it may say Offline mode is on, so nothing was sent; `keypaste doctor` says what is wrong with it")]
    public void Offline_mode_refuses_a_share_an_open_and_a_sign_in_before_anything_is_asked_for(string file, int exit, string why)
    {
        var link = CreatePrinted();
        _server.Requests.Clear();
        File.WriteAllText(KeypasteHome.SettingsPath(Home), file);
        _cli.Prompt.PromptsSeen.Clear();
        _cli.Prompt.SecretPrompts.Clear();

        foreach (var (args, said) in new (string[], string)[]
                 {
                     (["share", "env/acme-api/STRIPE_KEY", "--reveal", "--vault", _cli.VaultPath], "keypaste share: "),
                     (["share", "open", link, "--reveal", "--yes"], "keypaste share open: "),
                 })
        {
            Clear();
            _cli.AssertExit(exit, CliApp.Run(args, _cli.NewContext(shareTransport: _server)));
            Assert.Equal(said + why + Environment.NewLine, _cli.Err);
            Assert.Empty(_cli.Out);
        }

        Assert.True(new AccountStore(Home).Forget());
        Clear();
        _cli.AssertExit(exit, CliApp.Run(["account", "login"], _cli.NewContext(shareTransport: _server)));
        Assert.Equal($"keypaste account: {why}{Environment.NewLine}", _cli.Err);

        Assert.Empty(_cli.Prompt.PromptsSeen);
        Assert.Empty(_cli.Prompt.SecretPrompts);
        Assert.Empty(_server.Requests);
        Assert.Equal(file, File.ReadAllText(KeypasteHome.SettingsPath(Home)));
    }

    [Fact]
    public void Offline_mode_lists_the_links_from_the_vault_and_says_why_and_revokes_none()
    {
        var link = CreatePrinted();
        Assert.True(ShareLink.TryParse(link, out var id, out _));
        _server.Requests.Clear();
        File.AppendAllText(KeypasteHome.SettingsPath(Home), "\n[[internet]]\noffline_mode = 1\n");

        Clear();
        _cli.AssertExit(ExitCode.Success, Share("ls"));
        Assert.Contains("  Offline mode is on; turn it off in keypaste's Settings, so this is what this computer knows", Lines(_cli.Err));
        Assert.Contains("STRIPE_KEY", _cli.Out, StringComparison.Ordinal);

        Clear();
        _cli.AssertExit(ExitCode.InternalError, Share("revoke", id[..8]));
        Assert.Contains("Offline mode is on; turn it off in keypaste's Settings; the link still opens", _cli.Err, StringComparison.Ordinal);
        Assert.Empty(_server.Requests);
    }

    [Fact]
    public void A_share_to_another_service_asks_for_no_keypaste_terms()
    {
        ForgetTheTerms();

        _cli.AssertExit(ExitCode.Success, Share("env/acme-api/STRIPE_KEY", "--reveal", "--endpoint", "https://share.example.org"));

        Assert.DoesNotContain("terms of use", _cli.Err, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Share_ClipboardFailure_WithdrawsTheLink()
    {
        _cli.Clipboard.SetStatus = ClipboardStatus.NoDisplay;

        var exit = Share("env/acme-api/STRIPE_KEY");

        Assert.Equal(ExitCode.InternalError, exit);
        Assert.Contains("keypaste share: no clipboard tool found; pass --reveal to get the link on stdout", _cli.Err, StringComparison.Ordinal);
        Assert.Equal([HttpMethod.Post, HttpMethod.Delete], _server.Requests.Select(r => r.Method));
        Assert.Empty(_server.Shares);
        Assert.Empty(_cli.Out);

        Clear();
        _cli.AssertExit(ExitCode.Success, Share("ls", "--offline", "--json"));
        Assert.Equal("[]", _cli.Out.Trim());
    }

    [Fact]
    public void Share_Passphrase_PromptsTwice_AndMismatchRefuses()
    {
        _cli.Prompt.Interactive = true;
        _cli.Prompt.Enqueue(_master, "a long enough passphrase", "a long enough passphrase");

        var exit = CliApp.Run(["share", "env/acme-api/STRIPE_KEY", "--passphrase", "--reveal", "--vault", _cli.VaultPath], _cli.NewContext(shareTransport: _server));

        _cli.AssertExit(ExitCode.Success, exit);
        Assert.Equal([CliHarness.MasterPasswordPrompt, "Passphrase: ", "Repeat passphrase: "], _cli.Prompt.SecretPrompts);
        Assert.Contains("  passphrase: send it separately", _cli.Err, StringComparison.Ordinal);
        Assert.True(ShareLink.TryParse(_cli.Out.Trim(), out var id, out var key));
        Assert.True(ShareCrypto.TryOpen(_server.Shares[id].Envelope, key, "a long enough passphrase", out _, out _));
        Assert.False(ShareCrypto.TryOpen(_server.Shares[id].Envelope, key, ReadOnlySpan<char>.Empty, out _, out _));
        Assert.All(_cli.Prompt.IssuedSecrets, buffer => Assert.True(buffer.IsZeroed));

        Clear();
        _cli.Prompt.Enqueue(_master, "a long enough passphrase", "another long passphrase");
        exit = CliApp.Run(["share", "env/acme-api/STRIPE_KEY", "--passphrase", "--reveal", "--vault", _cli.VaultPath], _cli.NewContext(shareTransport: _server));

        Assert.Equal(ExitCode.UsageError, exit);
        Assert.Contains("the passphrases do not match", _cli.Err, StringComparison.Ordinal);
        Assert.Single(_server.Requests);

        Clear();
        _cli.Prompt.Enqueue(_master, "nineteen characters", "nineteen characters");
        exit = CliApp.Run(["share", "env/acme-api/STRIPE_KEY", "--passphrase", "--reveal", "--vault", _cli.VaultPath], _cli.NewContext(shareTransport: _server));

        Assert.Equal(ExitCode.UsageError, exit);
        Assert.Contains("at least 20 characters; `keypaste generate --words 6` makes one", _cli.Err, StringComparison.Ordinal);
        Assert.Single(_server.Requests);
    }

    [Fact]
    public void Share_AmbiguousTitle_ListsPaths()
    {
        var exit = Share("Chase");

        Assert.Equal(ExitCode.UsageError, exit);
        Assert.Contains("more than one item is called 'Chase'", _cli.Err, StringComparison.Ordinal);
        Assert.Contains("  Banking/Chase", _cli.Err, StringComparison.Ordinal);
        Assert.Contains("  Work/Chase", _cli.Err, StringComparison.Ordinal);
        Assert.Empty(_server.Requests);

        Clear();
        Assert.Equal(ExitCode.NotFound, Share("Nothing"));
        Assert.Contains("no item 'Nothing'", _cli.Err, StringComparison.Ordinal);

        Clear();
        _cli.AssertExit(ExitCode.Success, Share("Banking/Chase", "--reveal"));
        Assert.Single(_server.Requests);
    }

    [Theory]
    [InlineData("kp://acme-api/dev/STRIPE_KEY")]
    [InlineData("kp:///env/acme-api/STRIPE_KEY")]
    public void Share_AReference_SharesTheValueItNames(string reference)
    {
        using (var vault = ClaimedVault.Open(_cli.VaultPath, _master))
        {
            ProjectVariables.Set(vault, "acme-api", "STRIPE_KEY", _stripeValue);
            vault.Save();
        }

        var exit = Share(reference, "--reveal", "--no-passphrase");

        _cli.AssertExit(ExitCode.Success, exit);
        Assert.True(ShareLink.TryParse(_cli.Out.Trim(), out var id, out var key));
        Assert.True(ShareCrypto.TryOpen(_server.Shares[id].Envelope, key, ReadOnlySpan<char>.Empty, out var payload, out _));
        Assert.Equal(_stripeValue, Assert.Single(payload.Fields).Value);
    }

    [Theory]
    [InlineData("Banking/Chase", "--field", "Recovery codes")]
    [InlineData("Banking/Chase", "--field", "otp")]
    [InlineData("kp:///Banking/Chase#Recovery%20codes")]
    public void Share_ACustomFieldThatNeverLeaves_UploadsNothing(params string[] args)
    {
        SeedCustomFields();

        Assert.Equal(ExitCode.UsageError, Share([.. args, "--reveal"]));
        Assert.Empty(_server.Requests);
    }

    private void SeedCustomFields()
    {
        using var vault = ClaimedVault.Open(_cli.VaultPath, _master);
        Assert.True(vault.SetFields(
            new Keypaste.Model.EntryName("Banking", "Chase"),
            [new Keypaste.Model.FieldWrite("OPENAI_API_KEY", "sk-proj-SHARED-FIELD-SENTINEL"), new Keypaste.Model.FieldWrite("Recovery codes", "RECOVERY-SENTINEL")]));
        vault.Save();
    }

    [Theory]
    [InlineData(ExitCode.UsageError, "kp://acme-api/dev/STRIPE_KEY", "--field", "notes")]
    [InlineData(ExitCode.UsageError, "kp://acme-api")]
    [InlineData(ExitCode.UsageError, "kp://acme-api/STRIPE_KEY")]
    [InlineData(ExitCode.NotFound, "kp://acme-api/staging/STRIPE_KEY")]
    [InlineData(ExitCode.UsageError, "kp:///.keypaste/shares/anything")]
    public void Share_AReferenceThatNamesNothingShareable_IsRefused(int expected, params string[] args)
    {
        Assert.Equal(expected, Share([.. args, "--reveal"]));
        Assert.Empty(_server.Requests);
    }

    [Fact]
    public void Share_ReservedEntry_IsRefused()
    {
        Assert.Equal(ExitCode.UsageError, Share(".keypaste/shares/anything", "--reveal"));
        Assert.Contains("keypaste's own records cannot be shared", _cli.Err, StringComparison.Ordinal);
        Assert.Empty(_server.Requests);
    }

    [Theory]
    [InlineData("http://share.example.org")]
    [InlineData("https://share.example.org/path")]
    [InlineData("not a url")]
    public void Share_BadEndpoint_RefusesBeforeUnlocking(string endpoint)
    {
        var exit = Share("env/acme-api/STRIPE_KEY", "--endpoint", endpoint);

        Assert.Equal(ExitCode.UsageError, exit);
        Assert.Contains("--endpoint must be an https origin", _cli.Err, StringComparison.Ordinal);
        Assert.Empty(_cli.Prompt.PromptsSeen);
        Assert.Empty(_server.Requests);
    }

    /// <summary>A link on keypaste.com needs a keypaste account, so a person who is signed out is told before being asked to unlock.</summary>
    [Fact]
    public void Share_SignedOut_IsRefusedBeforeThePasswordPrompt()
    {
        Assert.True(new AccountStore(Home).Forget());

        var exit = Share("env/acme-api/STRIPE_KEY");

        Assert.Equal(ExitCode.UsageError, exit);
        Assert.Equal(
            "keypaste share: sharing to keypaste.com needs a free keypaste account; run `keypaste account login`" + Environment.NewLine,
            _cli.Err);
        Assert.Empty(_cli.Prompt.PromptsSeen);
        Assert.Empty(_server.Requests);
        Assert.Empty(Audit());
    }

    /// <summary>The person's path in a terminal: refused, signed in, sharing, then signed out and asked again.</summary>
    [Fact]
    public void A_person_signs_in_shares_and_signs_out()
    {
        int Account(params string[] args) => CliApp.Run(["account", .. args], _cli.NewContext(shareTransport: _server));
        Assert.True(new AccountStore(Home).Forget());
        _server.AccountRequired = true;
        _server.ConfirmAtOnce = true;

        _cli.AssertExit(ExitCode.UsageError, Share("env/acme-api/STRIPE_KEY", "--reveal"));
        Assert.Contains("run `keypaste account login`", _cli.Err, StringComparison.Ordinal);

        Clear();
        _cli.Prompt.Forget();
        _cli.AssertExit(ExitCode.Success, Account("login", "new@acme.dev"));
        var link = CreatePrinted();
        Assert.True(ShareLink.TryParse(link, out var id, out _));
        Assert.NotNull(_server.Shares[id].Account);

        _cli.AssertExit(ExitCode.Success, Account("logout"));
        Clear();
        _cli.AssertExit(ExitCode.UsageError, Share("env/acme-api/STRIPE_KEY", "--reveal"));
        Assert.Contains("run `keypaste account login`", _cli.Err, StringComparison.Ordinal);
    }

    [Fact]
    public void Share_SignedOut_WithAnEndpoint_NeedsNoAccount()
    {
        Assert.True(new AccountStore(Home).Forget());

        var link = CreatePrinted("--endpoint", "https://share.example.org");

        Assert.StartsWith("https://share.example.org/#", link, StringComparison.Ordinal);
        Assert.DoesNotContain("Authorization", _server.Transcript, StringComparison.Ordinal);
    }

    /// <summary>A token the service no longer takes signs this computer out, and the link is not made.</summary>
    [Fact]
    public void Share_WithATokenTheServiceRefuses_SaysSo_AndSignsOut()
    {
        _server.AccountRequired = true;
        _server.Tokens.Clear();

        var exit = Share("env/acme-api/STRIPE_KEY");

        Assert.Equal(ExitCode.UsageError, exit);
        Assert.Contains("keypaste share: sharing to keypaste.com needs a free keypaste account; run `keypaste account login`", _cli.Err, StringComparison.Ordinal);
        Assert.Empty(_server.Shares);
        Assert.Null(new AccountStore(Home).Read());
        Assert.Null(_cli.Clipboard.Content);
    }

    [Fact]
    public void Share_SignedIn_SendsTheTokenToKeypasteCom()
    {
        _server.AccountRequired = true;

        CreatePrinted();

        Assert.Contains($"Authorization: Bearer {TestAccount.Token}", _server.Requests[0].Headers, StringComparison.Ordinal);
    }

    [Fact]
    public void Share_EndpointOption_IsNamedOnTheSuccessLine()
    {
        var link = CreatePrinted("--endpoint", "https://share.example.org");

        Assert.StartsWith("https://share.example.org/#", link, StringComparison.Ordinal);
        Assert.Equal("https://share.example.org/v1/share", _server.Requests[0].Uri.ToString());

        _cli.Environment[ShareEndpoint.EnvironmentVariable] = "http://127.0.0.1:8787";
        _cli.AssertExit(ExitCode.Success, Share("env/acme-api/STRIPE_KEY", "--reveal"));
        Assert.StartsWith("http://127.0.0.1:8787/#", _cli.Out, StringComparison.Ordinal);
        Assert.Contains(" · via 127.0.0.1:8787", _cli.Err, StringComparison.Ordinal);

        Clear();
        _cli.AssertExit(ExitCode.Success, Share("env/acme-api/STRIPE_KEY", "--reveal", "--endpoint", "https://share.example.org"));
        Assert.Contains(" · via share.example.org", _cli.Err, StringComparison.Ordinal);
    }

    [Fact]
    public void Share_WhileTheVaultIsHeld_IsRefused()
    {
        Assert.True(VaultClaim.TryAcquire(Home, _cli.VaultPath, OwnerKind.DesktopApp, out var claim, out var refusal), refusal);
        using (claim)
        {
            Assert.Equal(ExitCode.InternalError, Share("env/acme-api/STRIPE_KEY"));
            Assert.Equal(ExitCode.InternalError, Share("revoke", "--expired"));
        }

        Assert.Contains("this vault is already unlocked in", _cli.Err, StringComparison.Ordinal);
        Assert.Empty(_cli.Prompt.PromptsSeen);
        Assert.Empty(_server.Requests);
    }

    [Fact]
    public void ShareLs_Table_And_Json()
    {
        var first = CreatePrinted("--to", "sam@acme.dev", "--views", "3");
        var second = CreatePrinted("--ttl", "7d");
        Assert.True(ShareLink.TryParse(first, out var firstId, out _));
        Assert.True(ShareLink.TryParse(second, out var secondId, out _));
        _server.OpenAll(secondId);

        _cli.AssertExit(ExitCode.Success, Share("ls"));

        var lines = _cli.Out.Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(3, lines.Length);
        Assert.Matches(@"^  ID\s+WHAT\s+TO\s+RULE\s+STATUS$", lines[0]);
        var firstRow = Assert.Single(lines, l => l.Contains(firstId[..8], StringComparison.Ordinal));
        Assert.Matches(@"env/acme-api/STRIPE_KEY\s+sam@acme\.dev\s+3 views · 24h\s+3 views left$", firstRow);
        var secondRow = Assert.Single(lines, l => l.Contains(secondId[..8], StringComparison.Ordinal));
        Assert.Matches(@"env/acme-api/STRIPE_KEY\s+-\s+1 view · 7d\s+gone$", secondRow);
        Assert.DoesNotContain(firstId, _cli.Out, StringComparison.Ordinal);

        Clear();
        _cli.AssertExit(ExitCode.Success, Share("ls", "--json"));

        using var json = JsonDocument.Parse(_cli.Out);
        var rows = json.RootElement.EnumerateArray().ToDictionary(row => row.GetProperty("id").GetString()!);
        var open = rows[firstId];
        Assert.Equal("env/acme-api/STRIPE_KEY", open.GetProperty("what").GetString());
        Assert.Equal("password", open.GetProperty("field").GetString());
        Assert.Equal("sam@acme.dev", open.GetProperty("to").GetString());
        Assert.Equal(3, open.GetProperty("views").GetInt32());
        Assert.Equal(86400, open.GetProperty("ttl_seconds").GetInt32());
        Assert.False(open.GetProperty("passphrase").GetBoolean());
        Assert.Equal("open", open.GetProperty("status").GetString());
        Assert.Equal(3, open.GetProperty("views_left").GetInt32());
        Assert.Equal("gone", rows[secondId].GetProperty("status").GetString());
        Assert.Equal(JsonValueKind.Null, rows[secondId].GetProperty("to").ValueKind);
        Assert.Equal(JsonValueKind.Null, rows[secondId].GetProperty("views_left").ValueKind);

        Clear();
        var requests = _server.Requests.Count;
        _cli.AssertExit(ExitCode.Success, Share("ls", "--offline"));
        Assert.Equal(requests, _server.Requests.Count);
        Assert.Contains("unknown", _cli.Out, StringComparison.Ordinal);
    }

    [Fact]
    public void ShareRevoke_Prefix()
    {
        _server.NextIds.Enqueue(IdStartingWith(0x37, 0x91));
        var link = CreatePrinted();
        Assert.True(ShareLink.TryParse(link, out var id, out _));

        Assert.Equal(ExitCode.UsageError, Share("revoke", id[..5]));
        Assert.Contains("at least the first 6 characters", _cli.Err, StringComparison.Ordinal);

        Clear();
        Assert.Equal(ExitCode.NotFound, Share("revoke", "zzzzzzzz"));

        Clear();
        _cli.AssertExit(ExitCode.Success, Share("revoke", id[..8]));
        Assert.Contains($"  ✓ revoked {id[..8]} · the link no longer opens", _cli.Err, StringComparison.Ordinal);
        Assert.Empty(_server.Shares);
        Assert.Equal(HttpMethod.Delete, _server.Requests[^1].Method);
        Assert.Contains("\"method\":\"share-revoked\"", Audit(), StringComparison.Ordinal);

        Clear();
        _cli.AssertExit(ExitCode.Success, Share("ls", "--offline", "--json"));
        Assert.Equal("[]", _cli.Out.Trim());
    }

    [Fact]
    public void ShareRevoke_IdStartingWithDoubleDash_IsRefusedAsAnOption_AndRevokedAfterDoubleDash()
    {
        var id = IdStartingWith(0xFB, 0xEF);
        Assert.StartsWith("--", id, StringComparison.Ordinal);
        _server.NextIds.Enqueue(id);
        CreatePrinted();

        Assert.Equal(ExitCode.UsageError, Share("revoke", id[..8]));
        Assert.Contains(
            $"keypaste share revoke: unknown option '{id[..8]}'; to give an argument that starts with --, put it last, after --",
            _cli.Err,
            StringComparison.Ordinal);
        Assert.NotEmpty(_server.Shares);

        Clear();
        _cli.Prompt.Enqueue(_master);
        var exit = CliApp.Run(["share", "revoke", "--vault", _cli.VaultPath, "--", id[..8]], _cli.NewContext(shareTransport: _server));

        _cli.AssertExit(ExitCode.Success, exit);
        Assert.Contains($"revoked {id[..8]}", _cli.Err, StringComparison.Ordinal);
        Assert.Empty(_server.Shares);
    }

    [Fact]
    public void ShareRevoke_IdStartingWithOneDash_IsAnOperandAsWritten()
    {
        var id = IdStartingWith(0xF8, 0x10);
        Assert.Matches("^-[^-]", id);
        _server.NextIds.Enqueue(id);
        CreatePrinted();

        _cli.AssertExit(ExitCode.Success, Share("revoke", id[..8]));

        Assert.Contains($"revoked {id[..8]}", _cli.Err, StringComparison.Ordinal);
        Assert.Empty(_server.Shares);
    }

    [Fact]
    public void ShareRevoke_Expired_IsLocalOnly()
    {
        var shortLived = CreatePrinted("--ttl", "1h");
        var longLived = CreatePrinted("--ttl", "7d");
        Assert.True(ShareLink.TryParse(shortLived, out var shortId, out _));
        Assert.True(ShareLink.TryParse(longLived, out var longId, out _));
        _cli.Clock.Now = _server.Now.AddHours(2);
        var requests = _server.Requests.Count;

        _cli.AssertExit(ExitCode.Success, Share("revoke", "--expired"));

        Assert.Contains("  ✓ forgot 1 expired link", _cli.Err, StringComparison.Ordinal);
        Assert.Equal(requests, _server.Requests.Count);

        Clear();
        _cli.AssertExit(ExitCode.Success, Share("ls", "--offline", "--json"));
        Assert.DoesNotContain(shortId, _cli.Out, StringComparison.Ordinal);
        Assert.Contains(longId, _cli.Out, StringComparison.Ordinal);

        Clear();
        Assert.Equal(ExitCode.UsageError, Share("revoke", longId, "--expired"));
    }

    [Fact]
    public void ShareRevoke_Expired_WritesOneLinePerLinkRemoved_NamingItsItem_AndNoSecret()
    {
        string uuid;
        using (var vault = ClaimedVault.Open(_cli.VaultPath, _master))
        {
            uuid = vault.Find(new EntryName("env/acme-api", "STRIPE_KEY"))!.Uuid!;
        }

        Assert.True(ShareLink.TryParse(CreatePrinted("--ttl", "1h"), out var firstId, out var firstKey));
        Assert.True(ShareLink.TryParse(CreatePrinted("--ttl", "1h"), out var secondId, out var secondKey));
        Assert.True(ShareLink.TryParse(CreatePrinted("--ttl", "7d"), out var keptId, out _));
        _cli.Clock.Now = _server.Now.AddHours(2);

        _cli.AssertExit(ExitCode.Success, Share("revoke", "--expired"));

        Assert.True(AuditReader.TryRead(KeypasteHome.AuditPath(Home), out var lines, out _, out var error), error);
        var revoked = lines.Where(line => line.Method == "share-revoked").ToList();
        Assert.Equal(2, revoked.Count);
        Assert.All(revoked, line =>
        {
            Assert.Equal(uuid, line.Item);
            Assert.Equal("env/acme-api/STRIPE_KEY", line.Entry);
        });

        Assert.Contains(revoked, line => line.Reason.Contains(firstId, StringComparison.Ordinal));
        Assert.Contains(revoked, line => line.Reason.Contains(secondId, StringComparison.Ordinal));
        Assert.DoesNotContain(revoked, line => line.Reason.Contains(keptId, StringComparison.Ordinal));

        var written = Audit();
        Assert.DoesNotContain(firstKey, written, StringComparison.Ordinal);
        Assert.DoesNotContain(secondKey, written, StringComparison.Ordinal);
    }

    [Fact]
    public void ShareRevoke_Expired_WithAnAuditLogThatCannotBeWritten_ForgetsTheLinksAndSaysSo()
    {
        Assert.True(ShareLink.TryParse(CreatePrinted("--ttl", "1h"), out var id, out _));
        _cli.Clock.Now = _server.Now.AddHours(2);

        using (new FileStream(KeypasteHome.AuditPath(Home) + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None))
        {
            Assert.Equal(ExitCode.InternalError, Share("revoke", "--expired"));
        }

        Assert.Contains("the audit log could not be written", _cli.Err, StringComparison.Ordinal);

        Clear();
        _cli.AssertExit(ExitCode.Success, Share("ls", "--offline", "--json"));
        Assert.DoesNotContain(id, _cli.Out, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("--ttl", "4m")]
    [InlineData("--ttl", "8d")]
    [InlineData("--ttl", "24")]
    [InlineData("--ttl", "20000000d")]
    [InlineData("--ttl", "300000000h")]
    [InlineData("--views", "0")]
    [InlineData("--views", "11")]
    [InlineData("--field", "secret")]
    public void Share_LimitsOutsideTheRules_AreUsageErrors(string option, string value)
    {
        Assert.Equal(ExitCode.UsageError, Share("env/acme-api/STRIPE_KEY", option, value));
        Assert.Empty(_cli.Prompt.PromptsSeen);
        Assert.Empty(_server.Requests);
    }

    [Fact]
    public void Share_PassphraseAndNoPassphrase_Together_IsAUsageError()
    {
        Assert.Equal(ExitCode.UsageError, Share("env/acme-api/STRIPE_KEY", "--passphrase", "--no-passphrase"));
        Assert.Contains("give --passphrase or --no-passphrase, not both", _cli.Err, StringComparison.Ordinal);
        Assert.Empty(_server.Requests);
    }

    [Fact]
    public void Share_TtlAndExpires_Together_IsAUsageError()
    {
        Assert.Equal(ExitCode.UsageError, Share("env/acme-api/STRIPE_KEY", "--ttl", "1h", "--expires", "2h"));
        Assert.Contains("not both", _cli.Err, StringComparison.Ordinal);
    }

    [Fact]
    public void Share_IsDispatchedByTheApp()
    {
        Assert.Equal(ExitCode.UsageError, _cli.Run("share"));
        Assert.Contains("see keypaste share --help", _cli.Err, StringComparison.Ordinal);
    }

    /// <summary>Opens as a script does, agreeing to spend the view up front.</summary>
    private int Open(params string[] args) =>
        CliApp.Run(["share", "open", .. args, "--yes"], _cli.NewContext(shareTransport: _server));

    private int OpenAsking(params string[] args) =>
        CliApp.Run(["share", "open", .. args], _cli.NewContext(shareTransport: _server));

    [Fact]
    public void Open_reveal_says_the_opens_left_and_spends_nothing_when_refused()
    {
        var link = CreatePrinted("--views", "3");
        _cli.Prompt.Interactive = true;
        _cli.Prompt.Enqueue("n");

        _cli.AssertExit(ExitCode.Refused, OpenAsking(link, "--reveal"));

        Assert.Contains("  this link opens 3 more times; opening it uses one", _cli.Err, StringComparison.Ordinal);
        Assert.Contains("Open it? [y/N] ", _cli.Prompt.PromptsSeen);
        Assert.Contains("Cancelled. No view was used.", _cli.Err, StringComparison.Ordinal);
        Assert.Empty(_server.Opened);
        Assert.Empty(_cli.Out);

        Clear();
        _cli.Prompt.Interactive = false;
        _cli.AssertExit(ExitCode.UsageError, OpenAsking(link, "--reveal"));
        Assert.Contains("pass --yes when stdin is not a terminal", _cli.Err, StringComparison.Ordinal);
        Assert.Empty(_server.Opened);

        Clear();
        _cli.Prompt.Interactive = true;
        _cli.Prompt.Enqueue("y");
        _cli.AssertExit(ExitCode.Success, OpenAsking(link, "--reveal"));
        Assert.Contains($"password  {_stripeValue}", _cli.Out, StringComparison.Ordinal);
        Assert.Contains("2 views left", _cli.Err, StringComparison.Ordinal);
        Assert.Equal(1, Assert.Single(_server.Opened.Values));
    }

    [Fact]
    public void Open_asks_for_the_passphrase_after_the_open_and_a_mistyped_one_again_without_a_second_view()
    {
        _cli.AssertExit(ExitCode.Success, Share("env/acme-api/STRIPE_KEY", "--reveal", "--views", "2"));
        var link = _cli.Out.Trim();
        var line = Lines(_cli.Err).Single(line => line.StartsWith("  passphrase: ", StringComparison.Ordinal));
        var passphrase = line["  passphrase: ".Length..line.IndexOf(" · ", StringComparison.Ordinal)];
        Clear();
        _cli.Prompt.Interactive = true;
        _cli.Prompt.Enqueue("y", "not the passphrase at all", passphrase);

        _cli.AssertExit(ExitCode.Success, OpenAsking(link, "--reveal"));

        Assert.Equal([CliHarness.MasterPasswordPrompt, "Passphrase: ", "Passphrase: "], _cli.Prompt.SecretPrompts);
        Assert.Contains(ShareOpener.WrongPassphraseMessage, _cli.Err, StringComparison.Ordinal);
        Assert.Contains($"password  {_stripeValue}", _cli.Out, StringComparison.Ordinal);
        Assert.Equal(1, Assert.Single(_server.Opened.Values));
        Assert.All(_cli.Prompt.IssuedSecrets, buffer => Assert.True(buffer.IsZeroed));
    }

    /// <summary>A passphrase link keypaste 1.0.0 made still has its check in the free check, so a wrong passphrase spends no view.</summary>
    [Fact]
    public void A_passphrase_link_1_0_0_made_is_checked_before_its_view_is_spent()
    {
        var sealedShare = ShareCrypto.Seal(new SharePayload("STRIPE_KEY", [new ShareField("password", _stripeValue, FieldType.Secret)], _server.Now), "correct horse battery staple now");
        const string id = "AAAAAAAAAAAAAAAAAAAAAA";
        _server.Shares[id] = new FakeShareServer.Share(sealedShare.Envelope, 1, _server.Now.AddHours(1), new string('0', 64));
        var link = ShareLink.Format(ShareEndpoint.Default, id, sealedShare.Key);

        _cli.Prompt.Enqueue("wrong horse battery staple now");
        _cli.AssertExit(ExitCode.AuthFailed, Open(link, "--reveal"));
        Assert.Contains("that passphrase does not open this link; no view was used", _cli.Err, StringComparison.Ordinal);
        Assert.Empty(_server.Opened);

        Clear();
        _cli.Prompt.Enqueue("correct horse battery staple now");
        _cli.AssertExit(ExitCode.Success, Open(link, "--reveal"));
        Assert.Contains($"password  {_stripeValue}", _cli.Out, StringComparison.Ordinal);
        Assert.Equal(1, _server.Opened[id]);
    }

    [Fact]
    public void A_piped_open_reads_the_passphrase_once_and_a_wrong_one_says_its_view_was_used()
    {
        _cli.AssertExit(ExitCode.Success, Share("env/acme-api/STRIPE_KEY", "--reveal", "--views", "2"));
        var link = _cli.Out.Trim();
        var line = Lines(_cli.Err).Single(line => line.StartsWith("  passphrase: ", StringComparison.Ordinal));
        var passphrase = line["  passphrase: ".Length..line.IndexOf(" · ", StringComparison.Ordinal)];
        Clear();

        _cli.Prompt.Enqueue("not the passphrase at all", passphrase);
        _cli.AssertExit(ExitCode.AuthFailed, Open(link, "--reveal"));
        Assert.Contains("that passphrase does not open this link; opening it used one of its views", _cli.Err, StringComparison.Ordinal);
        Assert.Empty(_cli.Out);

        Clear();
        _cli.AssertExit(ExitCode.Success, Open(link, "--reveal", "--json"));
        Assert.Contains(_stripeValue, _cli.Out, StringComparison.Ordinal);
        Assert.Equal(2, Assert.Single(_server.Opened.Values));
    }

    [Fact]
    public void Open_without_reveal_or_add_spends_no_view()
    {
        var link = CreatePrinted();

        _cli.AssertExit(ExitCode.UsageError, Open(link));

        Assert.Contains("spends one of the link's views", _cli.Err, StringComparison.Ordinal);
        Assert.Empty(_server.Opened);
    }

    [Fact]
    public void Open_reveal_prints_what_the_link_holds_and_spends_one_view()
    {
        var link = CreatePrinted();

        _cli.AssertExit(ExitCode.Success, Open(link, "--reveal"));

        Assert.Contains($"password  {_stripeValue}", _cli.Out, StringComparison.Ordinal);
        Assert.Contains("opened STRIPE_KEY", _cli.Err, StringComparison.Ordinal);
        Assert.Equal(1, Assert.Single(_server.Opened.Values));

        Clear();
        _cli.AssertExit(ExitCode.NotFound, Open(link, "--reveal"));
        Assert.Contains(ShareClient.GoneMessage, _cli.Err, StringComparison.Ordinal);
    }

    [Fact]
    public void Open_add_unlocks_the_vault_first_then_adds_the_whole_item()
    {
        var link = CreatePrinted("--field", "item");

        _cli.Prompt.Enqueue(_master);
        _cli.AssertExit(ExitCode.Success, Open(link, "--add", "--title", "Stripe from Sam", "--vault", _cli.VaultPath));

        Assert.DoesNotContain(_stripeValue, _cli.Out + _cli.Err, StringComparison.Ordinal);
        using var vault = ClaimedVault.Open(_cli.VaultPath, _master);
        Assert.Equal(_stripeValue, vault.Find(new EntryName(string.Empty, "Stripe from Sam"))!.Password);
    }

    // BACKLOG "Share receipts in the CLI": share open sent no account, so the sender's receipt read "not signed in".
    [Fact]
    public void Open_signed_in_says_the_sender_sees_who_opened_it_and_opens_as_the_account()
    {
        var link = CreatePrinted("--field", "item");
        _cli.Prompt.Interactive = true;
        _cli.Prompt.Enqueue(_master, "y");

        _cli.AssertExit(ExitCode.Success, OpenAsking(link, "--add", "--reveal", "--vault", _cli.VaultPath));

        Assert.Contains($"  opening tells its sender you received it as {TestAccount.Email}, and when", _cli.Err, StringComparison.Ordinal);
        Assert.Equal("Open it? [y/N] ", _cli.Prompt.PromptsSeen[^1]);
        Assert.Contains($"  from {TestAccount.Email}", _cli.Err, StringComparison.Ordinal);
        Assert.Contains($"Authorization: Bearer {TestAccount.Token}", _server.Requests.Single(request => request.Uri.AbsolutePath.EndsWith("/open", StringComparison.Ordinal)).Headers, StringComparison.Ordinal);
        Assert.Equal(TestAccount.Email, Assert.Single(Assert.Single(_server.Opens.Values)).By);
        using var vault = ClaimedVault.Open(_cli.VaultPath, _master);
        var added = vault.ReadEntries().Single(entry => entry.GroupPath.Length == 0 && entry.Title == "STRIPE_KEY");
        Assert.Contains(ShareReceipt.SharedTag, vault.Tags(EntryName.Of(added))!);
        Assert.StartsWith($"Shared by {TestAccount.Email} on ", added.Notes, StringComparison.Ordinal);
    }

    [Fact]
    public void Open_not_signed_in_says_nothing_of_an_account_and_opens_without_one()
    {
        var link = CreatePrinted();
        Assert.True(new AccountStore(Home).Forget());

        _cli.AssertExit(ExitCode.Success, Open(link, "--reveal"));

        Assert.DoesNotContain("opening tells its sender", _cli.Err, StringComparison.Ordinal);
        Assert.DoesNotContain("Authorization", _server.Requests.Single(request => request.Uri.AbsolutePath.EndsWith("/open", StringComparison.Ordinal)).Headers, StringComparison.Ordinal);
        Assert.Null(Assert.Single(Assert.Single(_server.Opens.Values)).By);
    }

    [Fact]
    public void Open_with_yes_opens_as_the_account_without_asking()
    {
        var link = CreatePrinted();

        _cli.AssertExit(ExitCode.Success, Open(link, "--reveal"));

        Assert.DoesNotContain("Open it? [y/N] ", _cli.Prompt.PromptsSeen);
        Assert.Contains($"opening tells its sender you received it as {TestAccount.Email}", _cli.Err, StringComparison.Ordinal);
        Assert.Equal(TestAccount.Email, Assert.Single(Assert.Single(_server.Opens.Values)).By);
    }

    [Fact]
    public void Open_with_an_expired_sign_in_opens_nothing_and_says_to_sign_in_again()
    {
        var link = CreatePrinted();
        _server.Tokens.Remove(TestAccount.Token);

        _cli.AssertExit(ExitCode.UsageError, Open(link, "--reveal"));

        Assert.Contains("keypaste share open: your keypaste sign-in has expired", _cli.Err, StringComparison.Ordinal);
        Assert.Empty(_server.Opened);
        Assert.Empty(_cli.Out);
        Assert.Null(new AccountStore(Home).Read());
    }

    [Fact]
    public void Print_still_prints_the_link_and_says_its_new_name()
    {
        _cli.AssertExit(ExitCode.Success, Share("env/acme-api/STRIPE_KEY", "--print", "--no-passphrase"));

        Assert.True(ShareLink.TryParse(_cli.Out.Trim(), out _, out _));
        Assert.Contains("keypaste share: --print is now --reveal", _cli.Err, StringComparison.Ordinal);
    }

    [Fact]
    public void Revoke_json_names_the_link_it_ended()
    {
        Assert.True(ShareLink.TryParse(CreatePrinted(), out var id, out _));

        _cli.AssertExit(ExitCode.Success, Share("revoke", id, "--json"));

        using var done = JsonDocument.Parse(_cli.Out);
        Assert.Equal("share revoke", done.RootElement.GetProperty("action").GetString());
        Assert.Equal(id, done.RootElement.GetProperty("id").GetString());
        Assert.True(done.RootElement.GetProperty("revoked").GetBoolean());
    }

    [Fact]
    public void Share_json_names_the_link_only_with_reveal()
    {
        _cli.AssertExit(ExitCode.Success, Share("env/acme-api/STRIPE_KEY", "--reveal", "--no-passphrase", "--json"));

        using (var shown = JsonDocument.Parse(_cli.Out))
        {
            Assert.True(ShareLink.TryParse(shown.RootElement.GetProperty("link").GetString()!, out var id, out _));
            Assert.Equal(id, shown.RootElement.GetProperty("id").GetString());
            Assert.False(shown.RootElement.GetProperty("copied").GetBoolean());
        }

        Clear();
        _cli.AssertExit(ExitCode.Success, Share("env/acme-api/STRIPE_KEY", "--no-passphrase", "--json"));

        using var copied = JsonDocument.Parse(_cli.Out);
        Assert.False(copied.RootElement.TryGetProperty("link", out _), $"a copied link must not be printed; stdout was {_cli.Out}");
        Assert.True(copied.RootElement.GetProperty("copied").GetBoolean());
    }

    [Fact]
    public void Open_from_a_server_that_names_no_sender_prints_no_sender_line()
    {
        var link = CreatePrinted();
        _server.BeforeIdentities = true;

        _cli.AssertExit(ExitCode.Success, Open(link, "--reveal"));

        Assert.Contains("opened STRIPE_KEY", _cli.Err, StringComparison.Ordinal);
        Assert.DoesNotContain("from ", _cli.Err, StringComparison.Ordinal);
    }

    [Fact]
    public void Open_add_with_a_wrong_master_password_spends_no_view()
    {
        var link = CreatePrinted();

        _cli.Prompt.Enqueue("not-the-master");
        Assert.NotEqual(ExitCode.Success, Open(link, "--add", "--vault", _cli.VaultPath));

        Assert.Empty(_server.Opened);
    }

    [Fact]
    public void Open_a_link_made_elsewhere_needs_its_host_named()
    {
        const string link = "https://share.example.org/#AAAAAAAAAAAAAAAAAAAAAA.AQIDBAUGBwgJCgsMDQ4PEBESExQVFhcYGRobHB0eHyA";

        _cli.AssertExit(ExitCode.UsageError, Open(link, "--reveal"));

        Assert.Contains("pass --from share.example.org", _cli.Err, StringComparison.Ordinal);
        Assert.DoesNotContain(_server.Requests, request => request.Uri.Host == "share.example.org");
    }

    [Fact]
    public void Open_refuses_what_is_not_a_share_link()
    {
        _cli.AssertExit(ExitCode.UsageError, Open("https://example.org/", "--reveal"));
        Assert.Contains(ShareAddress.LinkRule, _cli.Err, StringComparison.Ordinal);
    }

    [Fact]
    public void Open_says_to_update_for_a_link_a_newer_keypaste_made_and_asks_no_service()
    {
        _cli.AssertExit(ExitCode.UsageError, Open($"https://share.keypaste.com/#{new string('A', 22)}.{new string('A', 43)}.3", "--reveal"));
        Assert.Equal("keypaste share open: this link was made by a newer keypaste; update keypaste to open it", _cli.Err.Trim());
        Assert.Empty(_server.Requests);
    }
}
