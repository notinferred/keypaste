using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Keypaste.Core.Agents;
using Keypaste.Core.Approval;
using Keypaste.Core.Audit;
using Keypaste.Core.Browser;
using Keypaste.Core.Home;
using Keypaste.Core.Ipc;
using Keypaste.Core.Ownership;
using Keypaste.Core.Requests;
using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>
/// A browser pairing with this computer through a vault's owner over a real pipe: asked at once with the code the extension
/// shows, one request at a time and held back after a refusal, and kept in this computer's pairings file holding the hash of
/// the extension's key and never the key, valid only while an unlocked vault's seal holds it; a check proving only its own
/// build's pairing and key; a removal recorded and refused from its next check; a database hash naming this computer; and a
/// page's list of names across every unlocked vault, whose pick fills at once, asking nobody, and is recorded with the page's origin.
/// </summary>
[Trait("Level", "Integration")]
public sealed partial class SessionBrowsersTests : IDisposable
{
    private const string _master = "correct horse battery staple";

    private static readonly TimeSpan _wait = TimeSpan.FromSeconds(10);

    private bool _offline;
    private readonly string _directory = Directory.CreateTempSubdirectory("keypaste-session-browsers-").FullName;
    private readonly ApproverFixture _fixture = new();
    private readonly OwnerLog _log;
    private readonly SessionLifetime _lifetime = new("session-one");
    private AgentSave? _writeRefusal;
    private Exception? _writeFailure;
    private Action? _duringWrite;
    private (string Vault, string Title)? _shownLogin;
    private Vault _vault;
    private Action? _onBrowserRead;
    private readonly string _key = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));

    public SessionBrowsersTests()
    {
        _log = new OwnerLog(_directory);
        _vault = ClaimedVault.Create(VaultPath, _master);
        _vault.Save();
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private string VaultPath => Path.Combine(_directory, "vault.kdbx");

    public void Dispose()
    {
        _vault.Dispose();
        _lifetime.Dispose();
        _log.Dispose();
        _fixture.Dispose();
        Directory.Delete(_directory, recursive: true);
    }

    [Fact]
    public async Task A_request_to_pair_is_asked_at_once_with_the_code_and_this_computer_keeps_only_the_hash_of_the_key()
    {
        _fixture.Channel.AnswerPairing = _ => new PairingAnswer(ApprovalAnswer.ApprovedOnce, "work laptop");
        await using var owner = Owner.Start(this);
        await using var link = await owner.AttachAsync(BrowserIdentity.ChromeWebStore);

        var reply = await link.PairAsync(Pair(), Token);

        Assert.Equal(new BrowserReply(BrowserOutcome.Done, string.Empty) { Pairing = "work laptop" }, reply);
        var prompt = Assert.Single(_fixture.Channel.PairingPrompts);
        Assert.Equal(PairingCode.Of(_key), prompt.Code);
        Assert.Matches("^[0-9]{3} [0-9]{3}$", prompt.Code);
        Assert.Equal("keypaste's extension from the Chrome Web Store (kabnajpeogcbndlfgibmhiichfkgpdla)", prompt.IdentityText);
        Assert.Null(prompt.NameProblem(prompt.SuggestedName));

        var file = File.ReadAllText(PairingsPath);
        Assert.Contains(BrowserPairings.KeyHash(_key)!, file, StringComparison.Ordinal);
        Assert.Contains("work laptop", file, StringComparison.Ordinal);
        Assert.DoesNotContain(_key, file, StringComparison.Ordinal);
        Assert.Empty(VaultPairings());
        Assert.Equal("work laptop", Assert.Single(owner.Browsers.List()).Pairing.Id);

        var line = Assert.Single(_log.Lines());
        Assert.Equal(AuditTools.Browser, line.GetProperty("tool").GetString());
        Assert.Equal("browser", line.GetProperty("actor").GetString());
        Assert.Equal("pair", line.GetProperty("args").GetProperty("field").GetString());
        Assert.Equal("granted", line.GetProperty("decision").GetString());
        Assert.Equal("prompt", line.GetProperty("method").GetString());
        Assert.Equal("work laptop", line.GetProperty("client").GetProperty("label").GetString());
        Assert.DoesNotContain(_key, _log.Text(), StringComparison.Ordinal);
    }

    [Fact]
    public void The_code_is_the_one_keypaste_s_extension_derives_from_the_same_key()
    {
        // extension/src/background/keepass.js's pairingCode gives "848 873" for the key of bytes 0 to 31.
        Assert.Equal("848 873", PairingCode.Of(Convert.ToBase64String([.. Enumerable.Range(0, 32).Select(b => (byte)b)])));
        Assert.Null(PairingCode.Of(Convert.ToBase64String(new byte[31])));
        Assert.Null(PairingCode.Of("not a key"));
    }

    [Theory]
    [InlineData(null, BrowserOutcome.Done)]
    [InlineData("ask again later", BrowserOutcome.Refused)]
    public async Task A_press_in_the_pages_list_is_answered_with_why_keypaste_did_not_show_it(string? refusal, BrowserOutcome outcome)
    {
        await using var owner = Owner.Start(this, showRefusal: refusal);

        var reply = await owner.Browsers.ShowAsync(new BrowserShowRequest(BrowserShow.Unlock) { VaultName = "Acme" }, BrowserIdentity.ChromeWebStore, "one", Token);

        Assert.Equal(new BrowserReply(outcome, refusal ?? string.Empty), reply);
    }

    [Fact]
    public async Task A_login_is_shown_in_keypaste_only_for_a_page_it_matches()
    {
        var github = AddLogin("web", "GitHub", "dana", "s3cret", "https://github.com");
        await using var owner = Owner.Start(this);
        Task<BrowserReply> Ask(string url, string uuid) =>
            owner.Browsers.ShowAsync(new BrowserShowRequest(BrowserShow.Login) { Url = url, Uuid = uuid }, BrowserIdentity.ChromeWebStore, "one", Token).AsTask();

        Assert.Equal(BrowserOutcome.Refused, (await Ask("https://evil.example/", github)).Outcome);
        Assert.Equal(BrowserOutcome.Refused, (await Ask("https://github.com/", "0123456789abcdef0123456789abcdef")).Outcome);
        Assert.Null(_shownLogin);

        Assert.Equal(BrowserOutcome.Done, (await Ask("https://github.com/login", github)).Outcome);
        Assert.Equal("GitHub", _shownLogin?.Title);

        _shownLogin = null;
        Assert.Equal(BrowserOutcome.Refused, (await Ask("https://github.com/login", github)).Outcome);
        Assert.Null(_shownLogin);
        _fixture.Clock.Advance(OwnerPairings.ShowsLoginEvery);
        _fixture.Clock.RewindWallOnly(TimeSpan.FromHours(1));
        Assert.Equal(BrowserOutcome.Done, (await Ask("https://github.com/login", github)).Outcome);
    }

    [Fact]
    public async Task A_second_request_while_one_is_asked_is_refused_unasked()
    {
        await using var owner = Owner.Start(this);
        await using var first = await owner.AttachAsync(BrowserIdentity.ChromeWebStore);
        await using var second = await owner.AttachAsync(BrowserIdentity.FirefoxAddOns);
        BrowserReply? meanwhile = null;
        _fixture.Channel.AnswerPairing = _ =>
        {
            meanwhile = second.PairAsync(Pair(), Token).AsTask().GetAwaiter().GetResult();
            return new PairingAnswer(ApprovalAnswer.ApprovedOnce, "laptop");
        };

        var asked = await first.PairAsync(Pair(), Token);

        Assert.Equal("laptop", asked?.Pairing);
        Assert.Equal(BrowserOutcome.Refused, meanwhile?.Outcome);
        Assert.Contains("already asking", meanwhile?.Reason, StringComparison.Ordinal);
        Assert.Single(_fixture.Channel.PairingPrompts);
        Assert.Equal(["prompt"], _log.Lines().Select(line => line.GetProperty("method").GetString()));
    }

    [Fact]
    public async Task A_refusal_holds_every_request_back_a_minute_then_twice_as_long_each_time()
    {
        await using var owner = Owner.Start(this);
        await using var link = await owner.AttachAsync(BrowserIdentity.EdgeAddOns);

        var denied = await link.PairAsync(Pair(), Token);
        var heldBack = await link.PairAsync(Pair(), Token);
        _fixture.Clock.Advance(OwnerPairings.FirstHoldBack);
        var deniedAgain = await link.PairAsync(Pair(), Token);
        _fixture.Clock.Advance(OwnerPairings.FirstHoldBack);
        var stillHeldBack = await link.PairAsync(Pair(), Token);
        _fixture.Clock.Advance(OwnerPairings.FirstHoldBack);
        _fixture.Channel.AnswerPairing = _ => new PairingAnswer(ApprovalAnswer.ApprovedOnce, "laptop");
        var paired = await link.PairAsync(Pair(), Token);

        Assert.Equal(BrowserOutcome.Refused, denied?.Outcome);
        Assert.Equal(BrowserOutcome.Refused, heldBack?.Outcome);
        Assert.Contains("connect again in", heldBack?.Reason, StringComparison.Ordinal);
        Assert.Equal(BrowserOutcome.Refused, deniedAgain?.Outcome);
        Assert.Equal(BrowserOutcome.Refused, stillHeldBack?.Outcome);
        Assert.Equal("laptop", paired?.Pairing);
        Assert.Equal(3, _fixture.Channel.PairingPrompts.Count);
        Assert.Equal(["prompt", "prompt", "prompt"], _log.Lines().Select(line => line.GetProperty("method").GetString()));
    }

    [Fact]
    public async Task A_confirmation_nobody_was_shown_holds_nothing_back_and_a_name_in_use_pairs_nothing()
    {
        var answers = new Queue<PairingAnswer>([new(ApprovalAnswer.Busy, null), new(ApprovalAnswer.ApprovedOnce, "laptop"), new(ApprovalAnswer.ApprovedOnce, "laptop")]);
        _fixture.Channel.AnswerPairing = _ => answers.Dequeue();
        await using var owner = Owner.Start(this);
        await using var link = await owner.AttachAsync(BrowserIdentity.EdgeAddOns);

        var busy = await link.PairAsync(Pair(), Token);
        var paired = await link.PairAsync(Pair(), Token);
        var taken = await link.PairAsync(Pair(), Token);

        Assert.Equal(BrowserOutcome.Refused, busy?.Outcome);
        Assert.Equal("laptop", paired?.Pairing);
        Assert.Equal(BrowserOutcome.Refused, taken?.Outcome);
        Assert.Equal(["laptop"], _fixture.Channel.PairingPrompts[^1].TakenNames);
        Assert.Single(owner.Browsers.List());
    }

    [Fact]
    public async Task A_check_proves_only_its_own_build_s_pairing_with_its_key_and_records_each_refusal()
    {
        await using var owner = Owner.Start(this);
        await PairedAsync(owner, "laptop");
        await using var chrome = await owner.AttachAsync(BrowserIdentity.ChromeWebStore);
        await using var edge = await owner.AttachAsync(BrowserIdentity.EdgeAddOns);
        var before = _log.Lines().Count;

        var own = await chrome.CheckAsync(Check("laptop", _key), Token);
        var anotherBuild = await edge.CheckAsync(Check("laptop", _key), Token);
        var anotherKey = await chrome.CheckAsync(Check("laptop", Convert.ToBase64String(RandomNumberGenerator.GetBytes(32))), Token);
        var unknown = await chrome.CheckAsync(Check("desktop", _key), Token);

        Assert.Equal(new BrowserReply(BrowserOutcome.Done, string.Empty) { Pairing = "laptop", NeverSites = new NeverSaveList([]).Fingerprint }, own);
        Assert.Equal(BrowserOutcome.NotPaired, anotherBuild?.Outcome);
        Assert.Equal(BrowserOutcome.NotPaired, anotherKey?.Outcome);
        Assert.Equal(BrowserOutcome.NotPaired, unknown?.Outcome);

        var refusals = _log.Lines().Skip(before).ToList();
        Assert.Equal(3, refusals.Count);
        Assert.All(refusals, line => Assert.Equal("not-paired", line.GetProperty("method").GetString()));
        Assert.All(refusals, line => Assert.Equal("check", line.GetProperty("args").GetProperty("field").GetString()));
        Assert.Equal("fnecgepocmpbfaplbgmoolfkaphlbfpc", refusals[0].GetProperty("client").GetProperty("name").GetString());
        Assert.DoesNotContain(_key, _log.Text(), StringComparison.Ordinal);
        Assert.NotNull(Assert.Single(owner.Browsers.List()).LastUsed);
    }

    [Fact]
    public async Task A_check_keeps_the_extension_s_version_for_Settings_and_asks_one_older_than_expected_to_check_for_an_update()
    {
        await using var owner = Owner.Start(this);
        await PairedAsync(owner, "laptop");
        await using var chrome = await owner.AttachAsync(BrowserIdentity.ChromeWebStore);
        var changes = 0;
        owner.Pairings.Changed += (_, _) => changes++;
        var expected = ExtensionVersions.Shown(ExtensionVersions.Expected);
        var older = new Version(ExtensionVersions.Expected.Major, ExtensionVersions.Expected.Minor, ExtensionVersions.Expected.Build - 1).ToString(3);

        var unseen = Assert.Single(owner.Browsers.List());
        await chrome.CheckAsync(Check("laptop", _key), Token);
        var throughOldRelay = Assert.Single(owner.Browsers.List());
        var unversioned = await chrome.CheckAsync(Check("laptop", _key) with { ExtensionVersion = string.Empty }, Token);
        var tooOld = Assert.Single(owner.Browsers.List());
        var behind = await chrome.CheckAsync(Check("laptop", _key) with { ExtensionVersion = older }, Token);
        var current = await chrome.CheckAsync(Check("laptop", _key) with { ExtensionVersion = expected }, Token);
        var again = await chrome.CheckAsync(Check("laptop", _key) with { ExtensionVersion = expected }, Token);

        Assert.Null(unseen.ExtensionVersion);

        // A relay that forwards no version says nothing of the extension, so it stays unknown rather than old.
        Assert.Null(throughOldRelay.ExtensionVersion);
        Assert.Equal(string.Empty, tooOld.ExtensionVersion);

        // One too old to report has no update check to make, whatever keypaste expects.
        Assert.False(unversioned?.CheckForUpdate);
        Assert.True(behind?.CheckForUpdate);
        Assert.False(current?.CheckForUpdate);
        Assert.False(again?.CheckForUpdate);
        Assert.Equal(expected, Assert.Single(owner.Browsers.List()).ExtensionVersion);
        await chrome.CheckAsync(Check("laptop", _key), Token);
        Assert.Equal(expected, Assert.Single(owner.Browsers.List()).ExtensionVersion);

        // The first version heard and each change re-read Settings; the same version again does not.
        Assert.Equal(3, changes);

        // An extension that looks for an update asks its browser's store, so Offline mode asks for none.
        _offline = true;
        var offline = await chrome.CheckAsync(Check("laptop", _key) with { ExtensionVersion = older }, Token);
        Assert.Equal(BrowserOutcome.Done, offline?.Outcome);
        Assert.False(offline?.CheckForUpdate);
    }

    [Fact]
    public async Task A_check_that_fails_keeps_no_version_and_a_removed_pairing_forgets_its_own()
    {
        await using var owner = Owner.Start(this);
        await PairedAsync(owner, "laptop");
        await using var chrome = await owner.AttachAsync(BrowserIdentity.ChromeWebStore);
        await using var edge = await owner.AttachAsync(BrowserIdentity.EdgeAddOns);

        await edge.CheckAsync(Check("laptop", _key) with { ExtensionVersion = "9.9.9" }, Token);
        var afterRefusal = owner.Pairings.ExtensionVersion("laptop");
        await chrome.CheckAsync(Check("laptop", _key) with { ExtensionVersion = "1.0.3" }, Token);
        owner.Browsers.Remove("laptop");

        Assert.Null(afterRefusal);
        Assert.Null(owner.Pairings.ExtensionVersion("laptop"));
    }

    [Fact]
    public async Task A_pairing_another_program_writes_into_the_file_proves_nothing()
    {
        await using var owner = Owner.Start(this);
        await PairedAsync(owner, "laptop");
        await using var link = await owner.AttachAsync(BrowserIdentity.ChromeWebStore);
        var forged = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));
        var file = JsonNode.Parse(File.ReadAllText(PairingsPath))!;
        var real = file["pairings"]![0]!;

        // One record unsealed under a new name, and the real record's seal carried over to a key the forger holds.
        var added = real.DeepClone();
        added["name"] = "intruder";
        added["key"] = BrowserPairings.KeyHash(forged);
        added["seals"] = new JsonObject();
        var swapped = real.DeepClone();
        swapped["key"] = BrowserPairings.KeyHash(forged);
        file["pairings"] = new JsonArray(added, swapped);
        File.WriteAllText(PairingsPath, file.ToJsonString());

        var intruder = await link.CheckAsync(Check("intruder", forged), Token);
        var impostor = await link.CheckAsync(Check("laptop", forged), Token);

        Assert.Equal(BrowserOutcome.NotPaired, intruder?.Outcome);
        Assert.Equal(BrowserOutcome.NotPaired, impostor?.Outcome);
        Assert.Empty(owner.Browsers.List());
    }

    [Fact]
    public async Task A_file_put_back_from_before_a_removal_proves_nothing()
    {
        await using var owner = Owner.Start(this);
        await PairedAsync(owner, "laptop");
        var before = File.ReadAllText(PairingsPath);
        await using var link = await owner.AttachAsync(BrowserIdentity.ChromeWebStore);

        Assert.True(owner.Browsers.Remove("laptop").Removed);
        File.WriteAllText(PairingsPath, before);
        var check = await link.CheckAsync(Check("laptop", _key), Token);

        Assert.Equal(BrowserOutcome.NotPaired, check?.Outcome);
        Assert.Empty(owner.Browsers.List());
    }

    [Fact]
    public async Task A_pairing_an_earlier_version_kept_in_the_vault_needs_pairing_again_which_retires_it()
    {
        _vault.AddEntry(new VaultEntry
        {
            GroupPath = ReservedGroups.Browsers,
            Title = "laptop",
            Password = BrowserPairings.KeyHash(_key)!,
            Notes = """{"v":1,"identity":"chrome-extension://kabnajpeogcbndlfgibmhiichfkgpdla/","created":"2026-11-01T10:00:00Z"}""",
        });
        _vault.Save();
        await using var owner = Owner.Start(this);
        await using var link = await owner.AttachAsync(BrowserIdentity.ChromeWebStore);

        var check = await link.CheckAsync(Check("laptop", _key), Token);
        Assert.Equal(BrowserOutcome.NotPaired, check?.Outcome);
        Assert.Empty(owner.Browsers.List());

        await PairedAsync(owner, "laptop");

        Assert.Empty(VaultPairings());
        Assert.Equal("laptop", Assert.Single(owner.Browsers.List()).Pairing.Id);
    }

    [Fact]
    public async Task One_pairing_serves_every_vault_unlocked_beside_it_and_a_check_seals_it_into_one_that_was_not()
    {
        using var other = ClaimedVault.Create(Path.Combine(_directory, "other.kdbx"), _master);
        other.Save();
        List<PairingVault> besides = [];
        await using var owner = Owner.Start(this, () => besides);
        await PairedAsync(owner, "laptop");
        var pairings = BrowserPairings.In(Path.Combine(_directory, "home"));

        Assert.Equal(PairingCheck.Unknown, pairings.Verify([other], "laptop", BrowserIdentity.ChromeWebStore, _key, out _));
        Assert.Equal(PairingCheck.Valid, pairings.Verify([other, _vault], "laptop", BrowserIdentity.ChromeWebStore, _key, out _));

        besides.Add(new PairingVault(other, edit => OwnersWrite.To(other, edit)));
        await using var link = await owner.AttachAsync(BrowserIdentity.ChromeWebStore);
        Assert.Equal(BrowserOutcome.Done, (await link.CheckAsync(Check("laptop", _key), Token))?.Outcome);

        Assert.Equal(PairingCheck.Valid, pairings.Verify([other], "laptop", BrowserIdentity.ChromeWebStore, _key, out var pairing));
        Assert.Equal("laptop", pairing?.Id);

        Assert.True(owner.Browsers.Remove("laptop").Removed);
        Assert.Equal(PairingCheck.Unknown, pairings.Verify([other], "laptop", BrowserIdentity.ChromeWebStore, _key, out _));
    }

    [Fact]
    public async Task Removing_a_pairing_records_it_and_refuses_its_next_check()
    {
        await using var owner = Owner.Start(this);
        await PairedAsync(owner, "laptop");
        var removedNames = new List<string>();
        owner.Browsers.Removed += (_, name) => removedNames.Add(name);
        await using var link = await owner.AttachAsync(BrowserIdentity.ChromeWebStore);

        var removal = owner.Browsers.Remove("laptop");
        var again = owner.Browsers.Remove("laptop");
        var check = await link.CheckAsync(Check("laptop", _key), Token);

        Assert.Equal(new PairingRemoval(true, string.Empty), removal);
        Assert.False(again.Removed);
        Assert.Equal(["laptop"], removedNames);
        Assert.DoesNotContain("laptop", File.ReadAllText(PairingsPath), StringComparison.Ordinal);
        Assert.Empty(owner.Browsers.List());
        Assert.Equal(BrowserOutcome.NotPaired, check?.Outcome);

        var lines = _log.Lines();
        Assert.Equal("removed", lines[^2].GetProperty("method").GetString());
        Assert.Equal("granted", lines[^2].GetProperty("decision").GetString());
        Assert.Equal("laptop", lines[^2].GetProperty("client").GetProperty("label").GetString());
        Assert.Equal("person", lines[^2].GetProperty("actor").GetString());
        Assert.Equal("browser", lines[^1].GetProperty("actor").GetString());
        Assert.Equal("not-paired", lines[^1].GetProperty("method").GetString());
    }

    [Fact]
    public async Task The_database_hash_names_this_computer_and_a_browser_s_attachment_is_told_it()
    {
        await using var owner = Owner.Start(this);
        await using var link = await owner.ConnectAsync();

        var attached = await link.AttachAsync(new AttachRequest(VaultPath) { Browser = BrowserIdentity.ChromeWebStore.Caller }, Token);

        var home = JsonNode.Parse(File.ReadAllText(PairingsPath))!["home"]!.GetValue<string>();
        Assert.Matches("^[0-9a-f]{32}$", home);
        Assert.Equal(Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes("keypaste\n" + home))), attached?.DatabaseHash);
        Assert.Equal(attached?.DatabaseHash, owner.Browsers.DatabaseHash());
    }

    [Fact]
    public async Task A_lock_while_the_person_is_asked_saves_nothing()
    {
        _fixture.Channel.AnswerPairing = _ =>
        {
            _lifetime.End();
            return new PairingAnswer(ApprovalAnswer.ApprovedOnce, "laptop");
        };
        await using var owner = Owner.Start(this);
        await using var link = await owner.AttachAsync(BrowserIdentity.ChromeWebStore);

        var reply = await link.PairAsync(Pair(), Token);

        Assert.Equal(BrowserOutcome.Locked, reply?.Outcome);
        Assert.DoesNotContain("laptop", File.Exists(PairingsPath) ? File.ReadAllText(PairingsPath) : string.Empty, StringComparison.Ordinal);
        Assert.Equal("vault-locked", _log.Lines()[^1].GetProperty("method").GetString());
    }

    /// <summary>
    /// A new login from a page's list starts with the page's origin alone, so no path, query or token the address carried reaches the
    /// item, and is titled with the origin's site, so a sign-in subdomain is named as the site it belongs to.
    /// </summary>
    [Theory]
    [InlineData("https://github.com/login?return_to=%2Fsettings&token=abc#top", "https://github.com", "github.com")]
    [InlineData("https://www.github.com/login", "https://www.github.com", "github.com")]
    [InlineData("https://accounts.google.co.uk/signin", "https://accounts.google.co.uk", "google.co.uk")]
    [InlineData("http://intranet.example.com:8080/sign-in", "http://intranet.example.com:8080", "example.com")]
    [InlineData("https://maya.github.io/admin", "https://maya.github.io", "maya.github.io")]
    [InlineData("http://192.168.1.1/login", "http://192.168.1.1", "192.168.1.1")]
    [InlineData("http://nas:5000/", "http://nas:5000", "nas")]
    [InlineData("https://maya@github.com/login", "", "")]
    [InlineData("chrome://settings/passwords", "", "")]
    [InlineData("", "", "")]
    public void A_new_login_starts_with_its_pages_origin_titled_with_its_site(string url, string website, string title) =>
        Assert.Equal(new NewLoginPage(website, title), NewLoginPage.Of(url));

    [Theory]
    [InlineData("", "the name cannot be empty")]
    [InlineData(" laptop", "the name cannot begin or end with whitespace")]
    [InlineData("work/laptop", "the name cannot contain '/'")]
    [InlineData("work‮laptop", "the name cannot contain invisible or unassigned characters")]
    [InlineData("taken", "Another pairing has this name.")]
    public void A_name_must_be_plain_short_and_new(string name, string problem) =>
        Assert.Equal(problem, PairingNames.Problem(name, ["taken"]));

    [Fact]
    public void A_suggested_name_is_new_and_names_the_browser_and_this_computer()
    {
        Assert.Equal("Chrome on laptop", PairingNames.Suggested(BrowserIdentity.ChromeWebStore, "laptop", []));
        Assert.Equal("Firefox on laptop 2", PairingNames.Suggested(BrowserIdentity.FirefoxAddOns, "laptop", ["Firefox on laptop"]));
        Assert.Equal("Edge", PairingNames.Suggested(BrowserIdentity.EdgeAddOns, "  ", []));
        Assert.NotNull(PairingNames.Problem(new string('x', PairingNames.MaximumLength + 1), []));
    }

    [Fact]
    public async Task A_list_names_the_page_s_logins_with_no_password_asks_nobody_and_writes_one_line()
    {
        var github = AddLogin("web", "GitHub", "dana", "{USERNAME}-s3cret", "https://github.com");
        AddLogin("web", "Bank", "dana", "bank-s3cret", "https://bank.example");
        await using var owner = Owner.Start(this);
        await using var link = await PairedLinkAsync(owner);
        var before = _log.Lines().Count;

        var reply = await link.ListAsync(List("https://github.com/login?next=/secret#frag"), Token);

        Assert.Equal(BrowserOutcome.Done, reply?.Outcome);
        Assert.Equal("github.com", reply!.Site);
        Assert.Equal(new BrowserLoginName(github, "GitHub", "dana"), Assert.Single(reply.Names), new NameComparer());
        Assert.Empty(reply.Names[0].Vault);
        Assert.Empty(reply.LockedVaults);
        Assert.Empty(reply.Warning);
        Assert.DoesNotContain("s3cret", System.Text.Encoding.UTF8.GetString(ApproverProtocol.Encode(reply)), StringComparison.Ordinal);
        Assert.Equal(0, _fixture.Channel.Asked);

        var line = Assert.Single(_log.Lines().Skip(before));
        Assert.Equal(("list", "granted", "exposure"), (line.GetProperty("args").GetProperty("field").GetString(), line.GetProperty("decision").GetString(), line.GetProperty("method").GetString()));
        Assert.EndsWith("no password, on https://github.com:443; marked those that may have a one-time code", line.GetProperty("reason").GetString(), StringComparison.Ordinal);
        Assert.DoesNotContain("next=", _log.Text(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("https://github.com.evil.example/login")]
    [InlineData("https://githubb.com/")]
    [InlineData("https://github.io/")]
    [InlineData("https://example.org/login")]
    public async Task A_lookalike_another_site_or_a_public_suffix_lists_nothing_and_writes_no_line(string page)
    {
        AddLogin(string.Empty, "GitHub", "dana", "s3cret", "https://github.com");
        await using var owner = Owner.Start(this);
        await using var link = await PairedLinkAsync(owner);
        var before = _log.Lines().Count;

        var reply = await link.ListAsync(List(page), Token);

        Assert.Equal(BrowserOutcome.Done, reply?.Outcome);
        Assert.Empty(reply!.Names);
        Assert.Equal(before, _log.Lines().Count);
    }

    [Fact]
    public async Task A_pick_on_the_first_visit_fills_at_once_asks_nobody_and_is_recorded_with_its_origin()
    {
        var github = AddLogin("web", "GitHub", "dana", "{USERNAME}-s3cret", "https://github.com");
        await using var owner = Owner.Start(this);
        await using var link = await PairedLinkAsync(owner);
        var before = _log.Lines().Count;
        var pairingsAsked = _fixture.Channel.PairingPrompts.Count;

        var first = await link.ReleaseAsync(Release("https://github.com/login?next=/secret", github), Token);
        var again = await link.ReleaseAsync(Release("https://github.com/", github), Token);

        var login = Assert.Single(first!.Logins);
        Assert.Equal(("dana", "dana-s3cret", "GitHub"), (login.Login, login.Password, login.Name));
        Assert.Equal("dana-s3cret", Assert.Single(again!.Logins).Password);
        Assert.Equal((0, pairingsAsked), (_fixture.Channel.Asked, _fixture.Channel.PairingPrompts.Count));

        var lines = _log.Lines().Skip(before).ToList();
        Assert.Equal(2, lines.Count);
        Assert.All(lines, line =>
        {
            Assert.Equal(("fill", "granted", "picked"), (line.GetProperty("args").GetProperty("field").GetString(), line.GetProperty("decision").GetString(), line.GetProperty("method").GetString()));
            Assert.Equal(github, line.GetProperty("args").GetProperty("item").GetString(), ignoreCase: true);
            Assert.Equal("web/GitHub", line.GetProperty("args").GetProperty("entry").GetString());
            Assert.EndsWith("on https://github.com:443", line.GetProperty("reason").GetString(), StringComparison.Ordinal);
        });
        Assert.DoesNotContain("s3cret", _log.Text(), StringComparison.Ordinal);
        Assert.DoesNotContain("next=", _log.Text(), StringComparison.Ordinal);
    }

    /// <summary>A fill is recorded in the audit log, not as the person's use of the item, which only their own copy counts (GL-098).</summary>
    [Fact]
    public async Task A_fill_counts_no_use_of_the_item()
    {
        var github = AddLogin("web", "GitHub", "dana", "s3cret", "https://github.com");
        await using var owner = Owner.Start(this);
        await using var link = await PairedLinkAsync(owner);

        Assert.Single((await link.ReleaseAsync(Release("https://github.com/", github), Token))!.Logins);

        Assert.Empty(_vault.ReadUses());
        Assert.False(_vault.UsesPending);
    }

    [Fact]
    public async Task A_subdomain_lists_its_site_s_login_and_a_pick_there_fills_at_once()
    {
        var github = AddLogin(string.Empty, "GitHub", "dana", "s3cret", "https://github.com");
        await using var owner = Owner.Start(this);
        await using var link = await PairedLinkAsync(owner);

        var listed = await link.ListAsync(List("https://gist.github.com/login"), Token);
        var picked = await link.ReleaseAsync(Release("https://gist.github.com/login", github), Token);

        Assert.Equal("gist.github.com", listed!.Site);
        Assert.Single(listed.Names);
        Assert.Single(picked!.Logins);
        Assert.Equal(0, _fixture.Channel.Asked);
        Assert.EndsWith("on https://gist.github.com:443", _log.Lines()[^1].GetProperty("reason").GetString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task No_password_reaches_the_browser_before_a_pick()
    {
        AddLogin(string.Empty, "GitHub", "dana", "s3cret", "https://github.com");
        await using var owner = Owner.Start(this);
        await using var link = await PairedLinkAsync(owner);

        var reply = await link.ListAsync(List("https://github.com/"), Token);

        Assert.Single(reply!.Names);
        Assert.DoesNotContain("s3cret", System.Text.Encoding.UTF8.GetString(ApproverProtocol.Encode(reply)), StringComparison.Ordinal);
        Assert.DoesNotContain(_log.Lines(), line => line.GetProperty("args").GetProperty("field").GetString() == "fill");
    }

    [Theory]
    [InlineData("http://github.com/login", "http://github.com", null, "This page's connection is not secure.", "http://github.com:80")]
    [InlineData("https://nas/", "https://nas", null, "Anyone on this network can answer to nas.", "https://nas:443")]
    [InlineData("https://github.com/login", "https://github.com", "https://collector.example/post", "This form sends what you fill to collector.example, another site.", "https://github.com:443")]
    public async Task A_page_the_list_warns_about_says_so_before_the_pick_which_then_fills_at_once(string page, string address, string? submitUrl, string warning, string origin)
    {
        var item = AddLogin(string.Empty, "Site", "dana", "s3cret", address);
        await using var owner = Owner.Start(this);
        await using var link = await PairedLinkAsync(owner);

        var listed = await link.ListAsync(List(page, submitUrl), Token);
        var picked = await link.ReleaseAsync(Release(page, item, submitUrl), Token);

        Assert.Equal(warning, listed!.Warning);
        Assert.Single(picked!.Logins);
        Assert.Equal(0, _fixture.Channel.Asked);
        Assert.Equal("granted", _log.Lines()[^1].GetProperty("decision").GetString());
        Assert.EndsWith($"on {origin}", _log.Lines()[^1].GetProperty("reason").GetString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_expired_or_trashed_item_is_never_listed_and_a_pick_of_the_expired_one_is_refused_and_recorded()
    {
        var expired = AddLogin(string.Empty, "Old", "dana", "s3cret", "https://github.com", expires: _fixture.Clock.GetUtcNow().AddDays(-1));
        AddLogin(string.Empty, "Trashed", "dana", "s3cret", "https://github.com");
        _vault.RemoveEntry(new EntryName(string.Empty, "Trashed"), out _);
        _vault.Save();
        await using var owner = Owner.Start(this);
        await using var link = await PairedLinkAsync(owner);
        var before = _log.Lines().Count;

        var listed = await link.ListAsync(List("https://github.com/"), Token);
        var picked = await link.ReleaseAsync(Release("https://github.com/", expired), Token);

        Assert.Empty(listed!.Names);
        Assert.Empty(picked!.Logins);
        var line = Assert.Single(_log.Lines().Skip(before));
        Assert.Equal(expired, line.GetProperty("args").GetProperty("item").GetString(), ignoreCase: true);
        Assert.Equal("blocked", line.GetProperty("method").GetString());
        Assert.StartsWith("expired ", line.GetProperty("reason").GetString(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("KeePassXC's hide on the item", "KeePassXC hides it from browsers")]
    [InlineData("KeePassXC's hide on its group", "KeePassXC hides it from browsers")]
    [InlineData("KeePassXC's hide on the item, its group saying false", "KeePassXC hides it from browsers")]
    [InlineData("KeePassXC's hide on its group, the item saying false", "KeePassXC hides it from browsers")]
    [InlineData("Strongbox's AutoFill exclusion", "Strongbox keeps it out of AutoFill")]
    [InlineData("Strongbox's AutoFill exclusion as 1", "Strongbox keeps it out of AutoFill")]
    public async Task An_item_another_app_hides_from_browsers_is_never_listed_and_a_pick_of_it_releases_nothing(string hiddenBy, string reason)
    {
        var hidden = AddLogin("web", "Hidden", "dana", "s3cret", "https://github.com");
        EditElsewhere(database =>
        {
            var entry = database.RootGroup.GetEntries(true).Single(found => found.Strings.ReadSafe(KeePassLib.PwDefs.TitleField) == "Hidden");

            switch (hiddenBy)
            {
                case "KeePassXC's hide on the item":
                    entry.CustomData.Set("BrowserHideEntry", "true");
                    break;
                case "KeePassXC's hide on its group":
                    entry.ParentGroup.CustomData.Set("BrowserHideEntry", "true");
                    break;
                case "KeePassXC's hide on the item, its group saying false":
                    entry.CustomData.Set("BrowserHideEntry", "true");
                    entry.ParentGroup.CustomData.Set("BrowserHideEntry", "false");
                    break;
                case "KeePassXC's hide on its group, the item saying false":
                    entry.CustomData.Set("BrowserHideEntry", "false");
                    entry.ParentGroup.CustomData.Set("BrowserHideEntry", "true");
                    break;
                case "Strongbox's AutoFill exclusion as 1":
                    entry.CustomData.Set("KPEX_DoNotSuggestForAutoFill", "1");
                    break;
                default:
                    entry.CustomData.Set("KPEX_DoNotSuggestForAutoFill", "True");
                    break;
            }
        });
        await using var owner = Owner.Start(this);
        await using var link = await PairedLinkAsync(owner);
        var before = _log.Lines().Count;

        var listed = await link.ListAsync(List("https://github.com/"), Token);
        var picked = await link.ReleaseAsync(Release("https://github.com/", hidden), Token);

        Assert.Empty(listed!.Names);
        Assert.Equal(BrowserOutcome.Refused, picked?.Outcome);
        Assert.Empty(picked!.Logins);
        var line = Assert.Single(_log.Lines().Skip(before));
        Assert.Equal(hidden, line.GetProperty("args").GetProperty("item").GetString(), ignoreCase: true);
        Assert.Equal(("denied", "blocked"), (line.GetProperty("decision").GetString(), line.GetProperty("method").GetString()));
        Assert.StartsWith(reason, line.GetProperty("reason").GetString(), StringComparison.Ordinal);
        Assert.DoesNotContain("s3cret", _log.Text(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("false")]
    [InlineData("0")]
    public async Task Strongboxs_AutoFill_exclusion_set_false_keeps_nothing_out(string value)
    {
        var github = AddLogin(string.Empty, "GitHub", "dana", "s3cret", "https://github.com");
        EditElsewhere(database => database.RootGroup.GetEntries(true).Single(found => found.Strings.ReadSafe(KeePassLib.PwDefs.TitleField) == "GitHub").CustomData.Set("KPEX_DoNotSuggestForAutoFill", value));
        await using var owner = Owner.Start(this);
        await using var link = await PairedLinkAsync(owner);

        var listed = await link.ListAsync(List("https://github.com/"), Token);
        var picked = await link.ReleaseAsync(Release("https://github.com/", github), Token);

        Assert.Single(listed!.Names);
        Assert.Equal("s3cret", Assert.Single(picked!.Logins).Password);
    }

    [Fact]
    public async Task A_keepassdx_url_field_lists_the_login_on_its_site_and_a_pick_there_fills_at_once()
    {
        var github = AddLogin(string.Empty, "GitHub", "dana", "s3cret", "https://example.org");
        EditElsewhere(database => database.RootGroup.GetEntries(true).Single(found => found.Strings.ReadSafe(KeePassLib.PwDefs.TitleField) == "GitHub").Strings.Set("URL_1", new KeePassLib.Security.ProtectedString(false, "https://github.com")));
        await using var owner = Owner.Start(this);
        await using var link = await PairedLinkAsync(owner);

        var listed = await link.ListAsync(List("https://gist.github.com/login"), Token);
        var picked = await link.ReleaseAsync(Release("https://gist.github.com/login", github), Token);
        var lookalike = await link.ListAsync(List("https://github.com.evil.example/login"), Token);

        Assert.Single(listed!.Names);
        Assert.Equal("s3cret", Assert.Single(picked!.Logins).Password);
        Assert.Empty(lookalike!.Names);
    }

    [Fact]
    public async Task A_pick_of_an_item_on_a_page_it_does_not_match_releases_nothing()
    {
        var github = AddLogin(string.Empty, "GitHub", "dana", "s3cret", "https://github.com");
        await using var owner = Owner.Start(this);
        await using var link = await PairedLinkAsync(owner);

        var lookalike = await link.ReleaseAsync(Release("https://github.com.evil.example/", github), Token);
        var tenant = await link.ReleaseAsync(Release("https://githubb.com/", github), Token);

        Assert.Equal(BrowserOutcome.Refused, lookalike?.Outcome);
        Assert.Equal(BrowserOutcome.Refused, tenant?.Outcome);
        Assert.Empty(lookalike!.Logins);
        Assert.Empty(tenant!.Logins);
        Assert.All(_log.Lines().TakeLast(2), line => Assert.Equal(("denied", "out-of-scope"), (line.GetProperty("decision").GetString(), line.GetProperty("method").GetString())));
    }

    [Fact]
    public async Task Two_items_of_one_title_are_told_apart_by_uuid()
    {
        var work = AddLogin("web", "GitHub", "dana-work", "work-s3cret", "https://github.com");
        AddLogin("web", "GitHub", "dana", "home-s3cret", "https://github.com");
        await using var owner = Owner.Start(this);
        await using var link = await PairedLinkAsync(owner);

        var listed = await link.ListAsync(List("https://github.com/"), Token);
        var reply = await link.ReleaseAsync(Release("https://github.com/", work), Token);

        Assert.Equal(2, listed!.Names.Count);
        Assert.Equal("work-s3cret", Assert.Single(reply!.Logins).Password);
        Assert.Equal(work, _log.Lines()[^1].GetProperty("args").GetProperty("item").GetString(), ignoreCase: true);
    }

    [Fact]
    public async Task A_pick_after_its_pairing_is_removed_fills_nothing()
    {
        var github = AddLogin(string.Empty, "GitHub", "dana", "s3cret", "https://github.com");
        await using var owner = Owner.Start(this);
        await using var link = await PairedLinkAsync(owner);
        Assert.True(owner.Browsers.Remove("laptop").Removed);

        var reply = await link.ReleaseAsync(Release("https://github.com/", github), Token);

        Assert.NotEqual(BrowserOutcome.Done, reply?.Outcome);
        Assert.DoesNotContain(_log.Lines(), line => line.GetProperty("args").GetProperty("field").GetString() == "fill" && line.GetProperty("decision").GetString() == "granted");
    }

    [Fact]
    public async Task A_pick_after_the_vault_locks_fills_nothing()
    {
        var github = AddLogin(string.Empty, "GitHub", "dana", "s3cret", "https://github.com");
        await using var owner = Owner.Start(this);
        await using var link = await PairedLinkAsync(owner);
        _lifetime.End();

        var reply = await link.ReleaseAsync(Release("https://github.com/", github), Token);

        Assert.NotEqual(BrowserOutcome.Done, reply?.Outcome);
        Assert.Empty(reply!.Logins);
        Assert.DoesNotContain(_log.Lines(), line => line.GetProperty("decision").GetString() == "granted" && line.GetProperty("args").GetProperty("field").GetString() == "fill");
    }

    [Fact]
    public async Task A_release_whose_line_cannot_be_written_is_refused()
    {
        var github = AddLogin(string.Empty, "GitHub", "dana", "s3cret", "https://github.com");
        await using var owner = Owner.Start(this);
        await using var link = await PairedLinkAsync(owner);
        _log.Log.Dispose();

        var reply = await link.ReleaseAsync(Release("https://github.com/", github), Token);

        Assert.NotEqual(BrowserOutcome.Done, reply?.Outcome);
        Assert.Empty(reply!.Logins);
    }

    [Fact]
    public async Task A_list_spans_every_unlocked_vault_names_each_and_the_locked_ones_and_a_pick_is_decided_by_its_own_vault()
    {
        AddLogin(string.Empty, "GitHub", "dana", "s3cret", "https://github.com");
        using var other = new SecondVault(this, "acme");
        var acme = other.AddLogin("GitHub", "dana@acme", "acme-s3cret", "https://github.com");
        await using var owner = Owner.Start(this, () => [new PairingVault(_vault, edit => Write(_lifetime, edit)), other.Pairing], () => ["Old"]);
        other.Serve(owner);
        await using var link = await PairedLinkAsync(owner);

        var listed = await link.ListAsync(List("https://github.com/login"), Token);

        Assert.Equal([("GitHub", "dana", "vault"), ("GitHub", "dana@acme", "acme")], listed!.Names.Select(name => (name.Title, name.Username, name.Vault)));
        Assert.Equal(["Old"], listed.LockedVaults);

        var picked = await link.ReleaseAsync(Release("https://github.com/login", acme), Token);

        Assert.Equal("acme-s3cret", Assert.Single(picked!.Logins).Password);
        Assert.Equal("session-acme", _log.Lines()[^1].GetProperty("session").GetString());

        other.Lifetime.End();
        var afterLock = await link.ListAsync(List("https://github.com/login"), Token);
        var lockedPick = await link.ReleaseAsync(Release("https://github.com/login", acme), Token);

        Assert.Equal(["vault"], afterLock!.Names.Select(name => name.Vault));
        Assert.Empty(lockedPick!.Logins);
    }

    /// <summary>A fill of a login in the vault another program saved waits for its reload, and fills what the reloaded vault holds.</summary>
    [Fact]
    public async Task A_fill_waits_while_its_vault_waits_to_be_reloaded_then_fills_the_reloaded_password()
    {
        var github = AddLogin(string.Empty, "GitHub", "dana", "s3cret", "https://github.com");
        await using var owner = Owner.Start(this);
        await using var link = await PairedLinkAsync(owner);
        ForeignEdit.InFile(VaultPath, _master, database => SetPassword(database, "n3w-s3cret"));

        var filling = link.ReleaseAsync(Release("https://github.com/", github), Token).AsTask();
        await owner.HoldsAsync(1);
        Assert.Equal((UnlockWaitKind.Browser, "laptop"), (owner.Line.WaitingForReload[0].Kind, owner.Line.WaitingForReload[0].Requester));
        Assert.False(filling.IsCompleted);
        Reload();
        _fixture.Clock.Advance(TimeSpan.FromSeconds(1));

        Assert.Equal("n3w-s3cret", Assert.Single((await filling.WaitAsync(_wait, Token))!.Logins).Password);
        Assert.DoesNotContain("denied", _log.Lines().Select(line => line.GetProperty("decision").GetString()));
    }

    [Fact]
    public async Task A_fill_nobody_reloads_for_is_refused_unfilled_and_recorded_with_its_page()
    {
        var github = AddLogin(string.Empty, "GitHub", "dana", "s3cret", "https://github.com");
        await using var owner = Owner.Start(this);
        await using var link = await PairedLinkAsync(owner);
        ForeignEdit.InFile(VaultPath, _master, database => SetPassword(database, "n3w-s3cret"));

        var filling = link.ReleaseAsync(Release("https://github.com/", github), Token).AsTask();
        await owner.HoldsAsync(1);
        _fixture.Clock.Advance(WaitingToUnlock.Expiry);
        var reply = await filling.WaitAsync(_wait, Token);

        Assert.Equal((BrowserOutcome.Refused, "another program saved the vault, and nobody reloaded it in keypaste in time"), (reply!.Outcome, reply.Reason));
        Assert.Empty(reply.Logins);
        var line = _log.Lines()[^1];
        Assert.Equal(("denied", "vault-changed", "fill"), (line.GetProperty("decision").GetString(), line.GetProperty("method").GetString(), line.GetProperty("args").GetProperty("field").GetString()));
        Assert.Equal("another program saved the vault, and nobody reloaded it in keypaste in time, on https://github.com:443", line.GetProperty("reason").GetString());
    }

    /// <summary>A fill or a code a reload or a merge overtakes is refused with that reason, recorded, and never said to be a lock.</summary>
    [Theory]
    [InlineData(SessionWithdrawal.Reload, "the vault was reloaded from its file")]
    [InlineData(SessionWithdrawal.Merge, "the vault was merged with another program's save")]
    public async Task A_fill_or_code_overtaken_by_a_reload_is_refused_for_the_reload_and_not_for_a_lock(SessionWithdrawal withdrawal, string reason)
    {
        var github = AddLogin(string.Empty, "GitHub", "dana", "s3cret", "https://github.com");
        _vault.SetTotp(_vault.EntryNameOf(github.ToUpperInvariant())!, _base32Secret);
        _vault.Save();
        await using var owner = Owner.Start(this);
        await using var link = await PairedLinkAsync(owner);
        _onBrowserRead = () => _lifetime.Withdraw(withdrawal);

        var fill = await link.ReleaseAsync(Release("https://github.com/", github), Token);
        var fillLine = _log.Lines()[^1];
        var code = await link.CodeAsync(Code("https://github.com/", github), Token);
        var codeLine = _log.Lines()[^1];

        Assert.Equal((BrowserOutcome.Refused, $"{reason} before the login was filled", 0), (fill!.Outcome, fill.Reason, fill.Logins.Count));
        Assert.Equal((BrowserOutcome.Refused, $"{reason} before the code was filled", string.Empty), (code!.Outcome, code.Reason, code.Code));
        Assert.Equal(("denied", "vault-changed"), (fillLine.GetProperty("decision").GetString(), fillLine.GetProperty("method").GetString()));
        Assert.StartsWith(fill.Reason, fillLine.GetProperty("reason").GetString(), StringComparison.Ordinal);
        Assert.Equal(("denied", "vault-changed"), (codeLine.GetProperty("decision").GetString(), codeLine.GetProperty("method").GetString()));
        Assert.StartsWith(code.Reason, codeLine.GetProperty("reason").GetString(), StringComparison.Ordinal);
    }

    /// <summary>One vault waiting for its reload holds up only what is asked of it: another vault's fill and a page's list go on.</summary>
    [Fact]
    public async Task A_vault_waiting_for_its_reload_holds_up_no_other_vaults_fill_and_no_list_another_answers()
    {
        var github = AddLogin(string.Empty, "GitHub", "dana", "s3cret", "https://github.com");
        using var other = new SecondVault(this, "acme");
        var acme = other.AddLogin("GitHub", "dana@acme", "acme-s3cret", "https://github.com");
        await using var owner = Owner.Start(this, () => [new PairingVault(_vault, edit => Write(_lifetime, edit)), other.Pairing]);
        other.Serve(owner);
        await using var link = await PairedLinkAsync(owner);
        ForeignEdit.InFile(VaultPath, _master, database => SetPassword(database, "n3w-s3cret"));

        var picked = await link.ReleaseAsync(Release("https://github.com/login", acme), Token).AsTask().WaitAsync(_wait, Token);
        var listed = await link.ListAsync(List("https://github.com/login"), Token).AsTask().WaitAsync(_wait, Token);

        Assert.Equal("acme-s3cret", Assert.Single(picked!.Logins).Password);
        Assert.Equal(["acme"], listed!.Names.Select(name => name.Vault));

        Reload();
        ForeignEdit.InFile(other.Path_, _master, database => SetPassword(database, "acme-n3w"));
        var filling = link.ReleaseAsync(Release("https://github.com/login", acme), Token).AsTask();
        await owner.HoldsAsync(1);
        var own = await CheckedLinkAsync(owner);
        await using (own)
        {
            Assert.Equal("n3w-s3cret", Assert.Single((await own.ReleaseAsync(Release("https://github.com/login", github), Token).AsTask().WaitAsync(_wait, Token))!.Logins).Password);
        }

        other.Reload();
        _fixture.Clock.Advance(TimeSpan.FromSeconds(1));
        var filled = await filling.WaitAsync(_wait, Token);
        Assert.Equal((BrowserOutcome.Done, string.Empty), (filled!.Outcome, filled.Reason));
        Assert.Equal("acme-n3w", Assert.Single(filled.Logins).Password);
    }

    /// <summary>Changes the GitHub login's password as another KeePass app does.</summary>
    private static void SetPassword(KeePassLib.PwDatabase database, string password)
    {
        var entry = database.RootGroup.GetEntries(true).Single(found => found.Strings.ReadSafe(KeePassLib.PwDefs.TitleField) == "GitHub");
        entry.Strings.Set(KeePassLib.PwDefs.PasswordField, new KeePassLib.Security.ProtectedString(true, password));
    }

    /// <summary>What a page lists and gets of a login is the same whether its notes are readable or hidden, and holds none of them.</summary>
    [Fact]
    public async Task A_list_and_a_pick_are_the_same_whether_the_login_s_notes_are_hidden()
    {
        const string note = "SENTINEL-NOTE-5e21";
        var uuid = AddLogin("dev", "GitHub", "ada", "hunter2", "https://github.com");
        var item = new EntryName("dev", "GitHub");
        Assert.True(_vault.SetFields(item, [new FieldWrite("Runbook", note, Type: FieldType.Note)]));
        await using var owner = Owner.Start(this);
        await using var link = await PairedLinkAsync(owner);
        List<string> answers = [];

        foreach (var hidden in new[] { false, true })
        {
            _vault.SetNoteHidden(item, "Runbook", hidden);
            _vault.Save();
            var listed = await link.ListAsync(List("https://github.com/login"), Token);
            var filled = await link.ReleaseAsync(Release("https://github.com/login", uuid), Token);
            Assert.True(filled is { Outcome: BrowserOutcome.Done }, filled?.Reason);
            answers.Add($"{string.Join(";", listed!.Names)} {string.Join(";", filled!.Logins)}");
        }

        Assert.Equal(answers[0], answers[1]);
        Assert.DoesNotContain(note, answers[0], StringComparison.Ordinal);
    }

    /// <summary>Adds a login and returns its UUID as the vault's rules keep one, in lower case.</summary>
    private string AddLogin(string group, string title, string username, string password, string url, DateTimeOffset? expires = null)
    {
        _vault.AddEntry(new VaultEntry { GroupPath = group, Title = title, Username = username, Password = password, Url = url });

        if (expires is { } at)
        {
            _vault.SetExpiryUnchecked(new EntryName(group, title), at);
        }

        _vault.Save();
        return Lower(_vault.ReadEntries().Last(entry => entry.Title == title && entry.Username == username).Uuid!);
    }

    /// <summary>Edits the file as another KeePass app saves it, then reloads the vault the owner serves from it.</summary>
    private void EditElsewhere(Action<KeePassLib.PwDatabase> edit)
    {
        ForeignEdit.InFile(VaultPath, _master, edit);
        Reload();
    }

    private void Reload()
    {
        Swap(_vault.Reload());
    }

    private void Swap(Vault other)
    {
        var replaced = _vault;
        _vault = other;
        replaced.Dispose();
    }

    private string Uuid(string title) => Lower(_vault.ReadEntries().First(entry => entry.Title == title).Uuid!);

    private static string Lower(string hex) => hex.ToLowerInvariant();

    private BrowserListRequest List(string url, string? submitUrl = null) =>
        new("laptop", _key, url) { SubmitUrl = submitUrl, Vault = VaultPath, Session = "session-one" };

    private BrowserReleaseRequest Release(string url, string item, string? submitUrl = null) =>
        new("laptop", _key, url, item) { SubmitUrl = submitUrl, Vault = VaultPath, Session = "session-one" };

    /// <summary>A browser paired as <c>laptop</c> whose connection a check bound to that pairing.</summary>
    private async Task<BrowserLink> PairedLinkAsync(Owner owner)
    {
        await PairedAsync(owner, "laptop");
        return await CheckedLinkAsync(owner);
    }

    private async Task<BrowserLink> CheckedLinkAsync(Owner owner)
    {
        var link = await owner.AttachAsync(BrowserIdentity.ChromeWebStore);
        Assert.Equal(BrowserOutcome.Done, (await link.CheckAsync(Check("laptop", _key), Token))?.Outcome);
        return link;
    }

    private BrowserPairRequest Pair() => new(_key) { Vault = VaultPath, Session = "session-one" };

    private BrowserCheckRequest Check(string pairing, string key) => new(pairing, key) { Vault = VaultPath, Session = "session-one" };

    private string PairingsPath => Path.Combine(_directory, "home", BrowserPairings.FileName);

    /// <summary>The pairing records an earlier version kept inside the vault, as its file holds them.</summary>
    private List<VaultEntry> VaultPairings()
    {
        using var reopened = ClaimedVault.Open(VaultPath, _master);
        return [.. reopened.ReadEntries(includeReserved: true).Where(entry => entry.GroupPath == ReservedGroups.Browsers)];
    }

    private async Task PairedAsync(Owner owner, string name)
    {
        _fixture.Channel.AnswerPairing = _ => new PairingAnswer(ApprovalAnswer.ApprovedOnce, name);
        await using var link = await owner.AttachAsync(BrowserIdentity.ChromeWebStore);
        Assert.Equal(name, (await link.PairAsync(Pair(), Token))?.Pairing);
    }

    /// <summary>Whether a write merges another program's save, as the app's does, rather than fail on it.</summary>
    private bool _isMerging;

    private AgentSave Write(SessionLifetime asked, Func<Vault, bool> apply)
    {
        var during = _duringWrite;
        _duringWrite = null;
        during?.Invoke();

        return _writeFailure is { } failure ? throw failure
        : _writeRefusal is { } refusal ? refusal
        : !ReferenceEquals(asked, _lifetime) || !_lifetime.IsLive ? new AgentSave(AgentSaveOutcome.Locked, "the vault is locked")
        : _isMerging ? OwnersWrite.Merging(_vault, apply, Swap)
        : OwnersWrite.To(_vault, apply);
    }

    /// <summary>An owner of the test's vault on its own pipe, pairing through <see cref="SessionBrowsers"/>.</summary>
    private sealed class Owner : IAsyncDisposable
    {
        private readonly ServedOwner _served;
        private readonly string _vault;

        private Owner(ServedOwner served, SessionBrowsers browsers, string vault)
        {
            _served = served;
            Browsers = browsers;
            _vault = vault;
        }

        internal SessionBrowsers Browsers { get; }

        internal string PipeName => _served.PipeName;

        internal OwnerPairings Pairings { get; private init; } = null!;

        internal WaitingToUnlock Line => _served.Authority.Line;

        /// <summary>Waits until that many requests wait in the line for a reload.</summary>
        internal Task HoldsAsync(int count) =>
            Eventually.HoldsAsync(() => Line.WaitingForReload.Count == count, _wait, () => $"{Line.WaitingForReload.Count} waiting for a reload, not {count}");

        internal static Owner Start(SessionBrowsersTests test, Func<IReadOnlyList<PairingVault>>? besides = null, Func<IReadOnlyList<string>>? locked = null, string? showRefusal = null)
        {
            var identity = VaultIdentity.Of(test._directory, test.VaultPath);
            var pairings = new OwnerPairings(BrowserPairings.In(Path.Combine(test._directory, "home")), besides, locked, (_, _, _, _, _) => Task.FromResult(showRefusal), (path, login, _) =>
            {
                test._shownLogin = (path, login.Title);
                return Task.FromResult(showRefusal);
            });
            var browsers = new SessionBrowsers(
                identity,
                test._lifetime,
                test._fixture.Gate,
                lifetime =>
                {
                    test._onBrowserRead?.Invoke();
                    return ReferenceEquals(lifetime, test._lifetime) && lifetime.IsLive ? test._vault : null;
                },
                test.Write,
                () => test._log.Log,
                pairings,
                test._fixture.Clock,
                narrate: null,
                notKept: null)
            { IsOffline = () => test._offline };
            var authority = new SessionAuthority(
                identity,
                () => test._lifetime.IsLive ? test._lifetime : null,
                test._fixture.Handler,
                () => test._log.Log,
                new SessionEnvironments(test._fixture.Gate, lifetime => ReferenceEquals(lifetime, test._lifetime) && lifetime.IsLive ? test._vault : null, test._fixture.Clock),
                clock: test._fixture.Clock,
                browsers: browsers);
            browsers.Removed += (_, pairing) => authority.Unbind(pairing);

            return new(ServedOwner.Serve(authority), browsers, test.VaultPath) { Pairings = pairings };
        }

        internal async Task<BrowserLink> ConnectAsync()
        {
            var link = await BrowserLink.TryConnectAsync(_served.PipeName, _wait, Token);
            Assert.NotNull(link);
            return link;
        }

        internal async Task<BrowserLink> AttachAsync(BrowserIdentity browser)
        {
            var link = await ConnectAsync();
            var attached = await link.AttachAsync(new AttachRequest(_vault) { Browser = browser.Caller }, Token);
            Assert.True(attached?.Attached, attached?.Reason);
            return link;
        }

        public ValueTask DisposeAsync() => _served.DisposeAsync();
    }

    /// <summary>A second vault unlocked in the same owner process, with its own unlock, rules and browsers.</summary>
    private sealed class SecondVault : IDisposable
    {
        private readonly SessionBrowsersTests _test;
        private readonly string _path;
        private Vault _vault;

        internal string Path_ => _path;

        internal void Reload()
        {
            var reloaded = _vault.Reload();
            _vault.Dispose();
            _vault = reloaded;
        }

        internal SecondVault(SessionBrowsersTests test, string name)
        {
            _test = test;
            _path = Path.Combine(test._directory, name + ".kdbx");
            _vault = ClaimedVault.Create(_path, _master);
            _vault.Save();
        }

        internal SessionLifetime Lifetime { get; } = new("session-acme");

        internal PairingVault Pairing => new(_vault, edit => OwnersWrite.To(_vault, edit));

        internal string AddLogin(string title, string username, string password, string url)
        {
            _vault.AddEntry(new VaultEntry { Title = title, Username = username, Password = password, Url = url });
            _vault.Save();
            return Lower(_vault.ReadEntries().Last(entry => entry.Title == title && entry.Username == username).Uuid!);
        }

        /// <summary>Serves this vault's browsers beside the owner's, as the app's second open vault does.</summary>
        internal void Serve(Owner owner) =>
            _ = new SessionBrowsers(
                VaultIdentity.Of(_test._directory, _path),
                Lifetime,
                _test._fixture.Gate,
                lifetime => ReferenceEquals(lifetime, Lifetime) && lifetime.IsLive ? _vault : null,
                (_, edit) => OwnersWrite.To(_vault, edit),
                () => _test._log.Log,
                owner.Pairings,
                _test._fixture.Clock,
                narrate: null,
                notKept: null);

        public void Dispose()
        {
            Lifetime.Dispose();
            _vault.Dispose();
        }
    }

    /// <summary>Compares a listed name by what the list shows.</summary>
    private sealed class NameComparer : IEqualityComparer<BrowserLoginName>
    {
        public bool Equals(BrowserLoginName? x, BrowserLoginName? y) =>
            x is not null && y is not null && string.Equals(x.Uuid, y.Uuid, StringComparison.OrdinalIgnoreCase) && x.Title == y.Title && x.Username == y.Username;

        public int GetHashCode(BrowserLoginName obj) => obj.Title.GetHashCode(StringComparison.Ordinal);
    }
}
