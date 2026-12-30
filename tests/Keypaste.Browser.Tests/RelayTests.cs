using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Keypaste.Core.Browser;
using Keypaste.Core.Install;
using Keypaste.Core.Ownership;
using Keypaste.Core.Tests;
using Keypaste.FakeBrowser;
using Keypaste.Messages.Ipc;
using Keypaste.Messages.Requests;
using Keypaste.Model;
using Xunit;

namespace Keypaste.Browser.Tests;

/// <summary>
/// The relay as KeePassXC-Browser meets it, with a fake owner on a real pipe behind it: framing and its bound, the key exchange
/// and the nonces, the errors it answers itself, what reaches the owner, and the lock signals.
/// </summary>
[Trait("Level", "Integration")]
public sealed class RelayTests
{
    private const string _pairing = "keypaste on this computer";
    private const string _uuid = "0123456789abcdef0123456789abcdef";

    private static readonly TimeSpan _wait = TimeSpan.FromSeconds(10);

    // The extension's messageTimeout for status checks, after which it says keypaste can't be reached.
    private static readonly TimeSpan _extensionStatusTimer = TimeSpan.FromMilliseconds(500);

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_message_is_its_length_in_native_byte_order_then_its_bytes_and_so_is_the_reply()
    {
        await using var rig = new RelayRig();
        var request = Encoding.UTF8.GetBytes(new JsonObject
        {
            ["action"] = "change-public-keys",
            ["publicKey"] = rig.Browser.PublicKey,
            ["nonce"] = ExtensionClient.NewNonce(),
            ["clientID"] = ExtensionClient.NewNonce(),
        }.ToJsonString());
        var header = new byte[sizeof(uint)];
        MemoryMarshal.Write(header, (uint)request.Length);

        // The length and the message arrive apart, as a pipe may deliver them.
        await rig.ToRelay.WriteAsync(header, Token);
        await rig.ToRelay.FlushAsync(Token);
        await rig.ToRelay.WriteAsync(request, Token);
        await rig.ToRelay.FlushAsync(Token);

        var replyHeader = new byte[sizeof(uint)];
        await rig.FromRelay.ReadExactlyAsync(replyHeader, Token);
        var reply = new byte[MemoryMarshal.Read<uint>(replyHeader)];
        await rig.FromRelay.ReadExactlyAsync(reply, Token);

        Assert.True(BitConverter.IsLittleEndian, "every target keypaste builds is little-endian");
        Assert.Equal(new byte[] { (byte)reply.Length, (byte)(reply.Length >> 8), 0, 0 }, replyHeader);
        Assert.Equal("change-public-keys", (string?)JsonNode.Parse(reply)!["action"]);
    }

    [Fact]
    public async Task A_message_over_a_mebibyte_ends_the_relay_before_any_of_it_is_read()
    {
        await using var rig = new RelayRig();
        var header = new byte[sizeof(uint)];
        MemoryMarshal.Write(header, (uint)NativeMessages.MaximumBytes + 1);

        await rig.ToRelay.WriteAsync(header, Token);
        await rig.ToRelay.FlushAsync(Token);

        Assert.Equal(1, await rig.Running.WaitAsync(_wait, Token));
        Assert.Contains($"{NativeMessages.MaximumBytes + 1} bytes", rig.Error.ToString(), StringComparison.Ordinal);

        rig.CloseOutput();
        Assert.Null(await rig.Browser.ReceiveAsync(Token));
        Assert.Empty(rig.Owner.Heard);
    }

    [Fact]
    public async Task A_message_of_a_mebibyte_is_read_and_answered()
    {
        await using var rig = new RelayRig();
        var head = "{\"action\":\"delete-entry\",\"padding\":\""u8;
        var tail = "\"}"u8;
        var message = new byte[NativeMessages.MaximumBytes];
        head.CopyTo(message);
        message.AsSpan(head.Length, message.Length - head.Length - tail.Length).Fill((byte)'a');
        tail.CopyTo(message.AsSpan(message.Length - tail.Length));

        var sending = NativeMessages.WriteAsync(rig.ToRelay, message, Token);
        var reply = await rig.Browser.ReceiveAsync(Token);
        await sending;

        Assert.Equal("6", (string?)reply!["errorCode"]);
    }

    [Fact]
    public async Task Each_key_exchange_reports_version_2_6_0_a_fresh_host_key_and_the_nonce_incremented()
    {
        await using var rig = new RelayRig();
        var nonce = ExtensionClient.NewNonce();

        var first = await rig.Browser.ChangePublicKeysAsync(nonce, Token);
        var firstKey = rig.Browser.HostKey;
        var second = await rig.Browser.ChangePublicKeysAsync(Token);

        Assert.Equal("2.6.0", (string?)first["version"]);
        Assert.Equal("true", (string?)first["success"]);
        Assert.Equal(ExtensionClient.Incremented(nonce), (string?)first["nonce"]);
        Assert.NotNull(firstKey);
        Assert.NotEqual(Convert.ToBase64String(firstKey), (string?)second["publicKey"]);
        Assert.Equal("2.6.0", (string?)second["version"]);
        Assert.Empty(rig.Owner.Heard);
    }

    [Theory]
    [InlineData("000000000000000000000000000000000000000000000000", "010000000000000000000000000000000000000000000000")]
    [InlineData("ff0000000000000000000000000000000000000000000000", "000100000000000000000000000000000000000000000000")]
    [InlineData("ffff00000000000000000000000000000000000000000000", "000001000000000000000000000000000000000000000000")]
    [InlineData("fe01000000000000000000000000000000000000000000ff", "ff01000000000000000000000000000000000000000000ff")]
    [InlineData("ffffffffffffffffffffffffffffffffffffffffffffffff", "000000000000000000000000000000000000000000000000")]
    public void A_nonce_is_incremented_as_a_little_endian_number_that_wraps(string nonce, string incremented) =>
        Assert.Equal(Convert.FromHexString(incremented), NonceLedger.Incremented(Convert.FromHexString(nonce)));

    [Fact]
    public async Task An_answer_is_sealed_under_the_request_s_nonce_incremented()
    {
        await using var rig = await RelayRig.KeyedAsync();
        var nonce = ExtensionClient.NewNonce();

        var answer = await rig.Browser.RequestAsync("test-associate", Pairing(Key()), nonce, triggerUnlock: false, Token);

        Assert.Equal(ExtensionClient.Incremented(nonce), (string?)answer.Reply["nonce"]);
        Assert.NotNull(answer.Message);
        Assert.Equal(ExtensionClient.Incremented(nonce), (string?)answer.Message["nonce"]);
        Assert.Equal("2.6.0", (string?)answer.Message["version"]);
        Assert.Equal("true", (string?)answer.Message["success"]);
    }

    /// <summary>
    /// A request under a nonce the session used, its own or a reply's, or whose reply would come under one, is refused before it
    /// is opened, since a box key is the same both ways and its answer would reuse a nonce under it.
    /// </summary>
    [Fact]
    public async Task A_nonce_the_session_used_is_refused_with_error_4_and_reaches_no_owner()
    {
        await using var rig = await RelayRig.KeyedAsync();
        var before = ExtensionClient.NewNonce();
        var nonce = ExtensionClient.Incremented(before);
        var key = Key();

        var first = await rig.Browser.RequestAsync("test-associate", Pairing(key), nonce, triggerUnlock: false, Token);
        var repeated = await rig.Browser.RequestAsync("test-associate", Pairing(key), nonce, triggerUnlock: false, Token);
        var underTheReply = await rig.Browser.RequestAsync("test-associate", Pairing(key), ExtensionClient.Incremented(nonce), triggerUnlock: false, Token);
        var replyingUnderIt = await rig.Browser.RequestAsync("test-associate", Pairing(key), before, triggerUnlock: false, Token);

        Assert.NotNull(first.Message);
        Assert.All(new[] { repeated, underTheReply, replyingUnderIt }, answer =>
        {
            Assert.Equal("4", answer.ErrorCode);
            Assert.Null(answer.Reply["nonce"]);
        });
        Assert.IsType<BrowserCheckRequest>(Assert.Single(rig.Owner.Asked));
    }

    [Fact]
    public async Task Undecryptable_input_is_answered_with_error_4_and_reaches_no_owner()
    {
        await using var rig = await RelayRig.KeyedAsync();
        using var stranger = NaclBox.NewKeyPair();
        var strangersNonce = ExtensionClient.NewNonce();
        var strangers = Convert.ToBase64String(NaclBox.Seal(
            Encoding.UTF8.GetBytes("{\"action\":\"get-databasehash\"}"), Convert.FromBase64String(strangersNonce), stranger.PublicKey, stranger.SecretKey));
        var notJsonNonce = ExtensionClient.NewNonce();
        var notJson = rig.Browser.Seal(Encoding.UTF8.GetBytes("get-databasehash"), notJsonNonce);
        var shortNonce = Convert.ToBase64String(RandomNumberGenerator.GetBytes(NaclBox.NonceLength - 1));

        JsonObject[] requests =
        [
            Request("get-databasehash", strangers, strangersNonce),
            Request("get-databasehash", "not base64 at all", ExtensionClient.NewNonce()),
            Request("get-databasehash", rig.Browser.Seal(new JsonObject { ["action"] = "get-databasehash" }, ExtensionClient.NewNonce()), shortNonce),
            Request("get-databasehash", notJson, notJsonNonce),
            new JsonObject { ["action"] = "get-databasehash", ["nonce"] = ExtensionClient.NewNonce() },
        ];

        foreach (var request in requests)
        {
            await rig.Browser.SendAsync(request, Token);
            var reply = await rig.Browser.ReceiveAsync(Token);

            Assert.Equal("4", (string?)reply!["errorCode"]);
            Assert.Equal("Cannot decrypt message", (string?)reply["error"]);
        }

        Assert.Empty(rig.Owner.Heard);
    }

    [Fact]
    public async Task Before_a_key_exchange_a_sealed_request_is_answered_with_error_3()
    {
        await using var rig = new RelayRig();

        await rig.Browser.SendAsync(Request("get-databasehash", "AAAA", ExtensionClient.NewNonce()), Token);
        var reply = await rig.Browser.ReceiveAsync(Token);

        Assert.Equal("3", (string?)reply!["errorCode"]);
        Assert.Empty(rig.Owner.Heard);
    }

    [Theory]
    [InlineData("delete-entry", "6")]
    [InlineData("request-autotype", "6")]
    [InlineData("create-new-group", "17")]
    [InlineData("get-database-groups", "16")]
    [InlineData("get-database-entries", "19")]
    [InlineData("passkeys-get", "22")]
    [InlineData("passkeys-register", "22")]
    public async Task Each_action_keypaste_refuses_is_answered_with_KeePassXC_s_code_and_reaches_no_owner(string action, string code)
    {
        await using var rig = await RelayRig.KeyedAsync();

        var answer = await rig.Browser.RequestAsync(action, null, Token);

        Assert.Equal(code, answer.ErrorCode);
        Assert.Equal(action, (string?)answer.Reply["action"]);
        Assert.Null(answer.Reply["nonce"]);
        Assert.Empty(rig.Owner.Heard);
    }

    [Fact]
    public async Task HTTP_authentication_is_refused_with_error_15_and_reaches_no_owner()
    {
        await using var rig = await RelayRig.KeyedAsync();
        await CheckAsync(rig, Key());

        var answer = await rig.Browser.RequestAsync("get-logins", new JsonObject { ["url"] = "https://github.com/", ["httpAuth"] = "true" }, Token);

        Assert.Equal("15", answer.ErrorCode);
        Assert.IsType<BrowserCheckRequest>(Assert.Single(rig.Owner.Asked));
    }

    [Fact]
    public async Task An_action_the_protocol_does_not_have_is_answered_with_error_12_and_a_message_that_is_not_JSON_with_13()
    {
        await using var rig = await RelayRig.KeyedAsync();

        var unknown = await rig.Browser.RequestAsync("get-logins-count", null, Token);
        await NativeMessages.WriteAsync(rig.ToRelay, "not json"u8.ToArray(), Token);
        var notJson = await rig.Browser.ReceiveAsync(Token);
        await NativeMessages.WriteAsync(rig.ToRelay, Array.Empty<byte>(), Token);
        var empty = await rig.Browser.ReceiveAsync(Token);

        Assert.Equal("12", unknown.ErrorCode);
        Assert.Equal("13", (string?)notJson!["errorCode"]);
        Assert.Equal("13", (string?)empty!["errorCode"]);
        Assert.Empty(rig.Owner.Heard);
    }

    [Fact]
    public async Task A_sealed_request_whose_message_names_another_action_is_answered_with_error_12()
    {
        await using var rig = await RelayRig.KeyedAsync();
        var nonce = ExtensionClient.NewNonce();

        await rig.Browser.SendAsync(Request("get-databasehash", rig.Browser.Seal(new JsonObject { ["action"] = "lock-database" }, nonce), nonce), Token);
        var reply = await rig.Browser.ReceiveAsync(Token);

        Assert.Equal("12", (string?)reply!["errorCode"]);
        Assert.Empty(rig.Owner.Heard);
    }

    [Fact]
    public async Task With_nothing_holding_the_vault_a_request_is_answered_with_error_1_and_puts_one_row_up_only_when_the_extension_asks_to_unlock()
    {
        await using var rig = await RelayRig.KeyedAsync(owner: false);
        var waiting = new WaitingToUnlock(TimeProvider.System);
        using var app = LockedAppEndpoint.Listen(rig.LockedAppName, rig.Identity, waiting, _ => { }, _ => { });

        var quiet = await rig.Browser.RequestAsync("get-databasehash", null, Token);
        Assert.Equal(0, await RowsBeforeOursAsync(rig.LockedAppName, waiting));

        var asking = await rig.Browser.RequestAsync("get-databasehash", null, ExtensionClient.NewNonce(), triggerUnlock: true, Token);

        Assert.Equal("1", quiet.ErrorCode);
        Assert.Equal("1", asking.ErrorCode);
        Assert.Equal("Database not opened", (string?)asking.Reply["error"]);
        Assert.Equal(1, await RowsBeforeOursAsync(rig.LockedAppName, waiting));
        var row = Assert.Single(waiting.Waiting);
        Assert.Equal(("Chrome", "unlock keypaste", UnlockWaitKind.Agent), (row.Requester, row.Asked, row.Kind));
        Assert.False(row.WakesTheUnlock, "a browser nothing proved woke the unlock (T-69)");
    }

    [Fact]
    public async Task A_request_to_a_locked_keypaste_that_asks_to_unlock_is_held_until_the_unlock_and_then_finishes_itself()
    {
        await using var rig = await RelayRig.KeyedAsync(owner: false);
        var key = Key();
        var unlocks = new BrowserUnlocks(Paired(rig, key), new WaitingToUnlock(TimeProvider.System), TimeProvider.System);
        var held = new TaskCompletionSource<BrowserUnlockHeld>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var app = BrowserUnlockEndpoint.Listen(rig.UnlockName, rig.Identity, unlocks, shown => held.TrySetResult(shown), _ => { });
        rig.Owner.ListReply = new BrowserListReply(BrowserOutcome.Done, string.Empty) { Site = "github.com", Names = [new BrowserLoginName("0123456789abcdef0123456789abcdef", "GitHub", "ada")] };

        var asking = rig.Browser.RequestAsync("get-logins", new JsonObject { ["url"] = "https://github.com/login", ["id"] = _pairing, ["key"] = key }, ExtensionClient.NewNonce(), triggerUnlock: true, Token);
        var shown = await held.Task.WaitAsync(_wait, Token);
        Assert.Empty(rig.Owner.Heard);
        rig.Owner.Listen();
        unlocks.Waiting.Unlocked(rig.VaultPath);
        var list = await asking.WaitAsync(_wait, Token);

        Assert.Equal(("fill github.com", _pairing), (shown.Asked, shown.Pairing));
        Assert.Null(list.ErrorCode);
        Assert.Equal("GitHub", (string?)list.Message!["entries"]![0]!["name"]);
        Assert.Equal(new BrowserCheckRequest(_pairing, key) { Vault = rig.VaultPath, Session = "session-one" }, rig.Owner.Asked[0]);
        Assert.Equal(new BrowserListRequest(_pairing, key, "https://github.com/login") { Vault = rig.VaultPath, Session = "session-one" }, rig.Owner.Asked[1]);
        Assert.Equal(2, rig.Owner.Asked.Count);
    }

    [Fact]
    public async Task A_press_to_unlock_lets_the_app_come_in_front_once_before_it_hears_of_the_request_T7()
    {
        await using var rig = await RelayRig.KeyedAsync(owner: false);
        var key = Key();
        var unlocks = new BrowserUnlocks(Paired(rig, key), new WaitingToUnlock(TimeProvider.System), TimeProvider.System);
        var held = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var app = BrowserUnlockEndpoint.Listen(rig.UnlockName, rig.Identity, unlocks, _ =>
        {
            rig.Steps.Enqueue("held");
            held.TrySetResult();
        }, _ => { });

        var asking = rig.Browser.RequestAsync("get-logins", new JsonObject { ["url"] = "https://github.com/login", ["id"] = _pairing, ["key"] = key }, ExtensionClient.NewNonce(), triggerUnlock: true, Token);
        await held.Task.WaitAsync(_wait, Token);
        rig.Owner.Listen();
        unlocks.Waiting.Unlocked(rig.VaultPath);
        await asking.WaitAsync(_wait, Token);

        // The relay asked how the unlock stands meanwhile, which passes nothing.
        Assert.Equal(["passed", "held"], rig.Steps);
    }

    [Fact]
    public async Task A_request_nobody_pressed_to_unlock_for_never_lets_the_app_come_in_front_T7()
    {
        await using var rig = await RelayRig.KeyedAsync(owner: false);
        var key = Key();
        var unlocks = new BrowserUnlocks(Paired(rig, key), new WaitingToUnlock(TimeProvider.System), TimeProvider.System);
        using var app = BrowserUnlockEndpoint.Listen(rig.UnlockName, rig.Identity, unlocks, _ => rig.Steps.Enqueue("held"), _ => { });
        using var locked = LockedAppEndpoint.Listen(rig.LockedAppName, rig.Identity, new WaitingToUnlock(TimeProvider.System), _ => { }, _ => { });

        await rig.Browser.RequestAsync("get-databasehash", null, Token);
        await rig.Browser.RequestAsync("get-logins", new JsonObject { ["url"] = "https://github.com/login", ["id"] = _pairing, ["key"] = key }, ExtensionClient.NewNonce(), triggerUnlock: false, Token);

        Assert.Empty(rig.Steps);

        await rig.Browser.RequestAsync("get-databasehash", null, ExtensionClient.NewNonce(), triggerUnlock: true, Token);

        Assert.Equal(["passed"], rig.Steps);
    }

    [Fact]
    public async Task With_keypaste_closed_a_click_that_asks_to_unlock_starts_the_app_beside_the_relay_once_and_finishes_once_unlocked_S0008c()
    {
        var key = Key();
        var held = new TaskCompletionSource<BrowserUnlockHeld>(TaskCreationOptions.RunContinuationsAsynchronously);
        BrowserUnlocks? unlocks = null;
        RelayRig? opened = null;
        using var app = new FakeAppStarter(() =>
        {
            unlocks = new BrowserUnlocks(Paired(opened!, key), new WaitingToUnlock(TimeProvider.System), TimeProvider.System);
            return BrowserUnlockEndpoint.Listen(opened!.UnlockName, opened.Identity, unlocks, shown => held.TrySetResult(shown), _ => { });
        });
        await using var rig = await RelayRig.KeyedAsync(app, owner: false);
        opened = rig;
        rig.Owner.ListReply = new BrowserListReply(BrowserOutcome.Done, string.Empty) { Site = "github.com", Names = [new BrowserLoginName("0123456789abcdef0123456789abcdef", "GitHub", "ada")] };

        var asking = rig.Browser.RequestAsync("get-logins", new JsonObject { ["url"] = "https://github.com/login", ["id"] = _pairing, ["key"] = key }, ExtensionClient.NewNonce(), triggerUnlock: true, Token);
        await held.Task.WaitAsync(_wait, Token);
        Assert.Equal([rig.VaultPath], app.Vaults);
        rig.Owner.Listen();
        unlocks!.Waiting.Unlocked(rig.VaultPath);
        var list = await asking.WaitAsync(_wait, Token);

        Assert.Null(list.ErrorCode);
        Assert.Equal("GitHub", (string?)list.Message!["entries"]![0]!["name"]);
        Assert.Equal(1, app.Starts);
    }

    [Fact]
    public async Task After_keypaste_was_ended_by_force_a_click_waits_for_the_app_it_starts_and_finishes_once_unlocked()
    {
        var key = Key();
        var held = new TaskCompletionSource<BrowserUnlockHeld>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var app = new FakeAppStarter(() => null);
        await using var rig = await RelayRig.KeyedAsync(app, owner: false);
        using var left = new LeftSocket(rig.UnlockName);
        rig.Owner.ListReply = new BrowserListReply(BrowserOutcome.Done, string.Empty) { Site = "github.com", Names = [new BrowserLoginName("0123456789abcdef0123456789abcdef", "GitHub", "ada")] };

        var asking = rig.Browser.RequestAsync("get-logins", new JsonObject { ["url"] = "https://github.com/login", ["id"] = _pairing, ["key"] = key }, ExtensionClient.NewNonce(), triggerUnlock: true, Token);
        await Eventually.HoldsAsync(() => app.Starts == 1, _wait, "the app was not started");

        // As long as a real app takes to open, which outlasts every try at the socket left behind.
        await Task.Delay(TimeSpan.FromSeconds(1), Token);
        Assert.False(asking.IsCompleted, "the page was answered before the started app listened");
        var unlocks = new BrowserUnlocks(Paired(rig, key), new WaitingToUnlock(TimeProvider.System), TimeProvider.System);
        using var opened = BrowserUnlockEndpoint.Listen(rig.UnlockName, rig.Identity, unlocks, shown => held.TrySetResult(shown), _ => { });
        await held.Task.WaitAsync(_wait, Token);
        rig.Owner.Listen();
        unlocks.Waiting.Unlocked(rig.VaultPath);
        var list = await asking.WaitAsync(_wait, Token);

        Assert.Null(list.ErrorCode);
        Assert.Equal("GitHub", (string?)list.Message!["entries"]![0]!["name"]);
    }

    [Fact]
    public async Task With_keypaste_closed_a_start_that_fails_is_answered_as_not_open_and_a_request_that_asks_no_unlock_starts_nothing_S0008c()
    {
        using var app = new FakeAppStarter(() => null, fails: "no such file");
        await using var rig = await RelayRig.KeyedAsync(app, owner: false);
        var key = Key();

        var quiet = await rig.Browser.RequestAsync("get-logins", new JsonObject { ["url"] = "https://github.com/login", ["id"] = _pairing, ["key"] = key }, ExtensionClient.NewNonce(), triggerUnlock: false, Token);
        Assert.Equal(0, app.Starts);

        var answer = await rig.Browser.RequestAsync("get-logins", new JsonObject { ["url"] = "https://github.com/login", ["id"] = _pairing, ["key"] = key }, ExtensionClient.NewNonce(), triggerUnlock: true, Token);

        Assert.Equal(1, app.Starts);
        Assert.Equal("1", answer.ErrorCode);
        Assert.NotNull(quiet.ErrorCode);
        Assert.Empty(rig.Owner.Heard);
    }

    [Fact]
    public async Task After_an_uninstall_a_click_that_asks_to_unlock_starts_nothing_and_is_answered_as_not_open_T81()
    {
        using var app = new FakeAppStarter(() => throw new InvalidOperationException("the app was started"));
        await using var rig = await RelayRig.KeyedAsync(app, owner: false);
        UninstalledMark.Leave(rig.Home, DateTimeOffset.UnixEpoch);

        var answer = await rig.Browser.RequestAsync("get-logins", new JsonObject { ["url"] = "https://github.com/login", ["id"] = _pairing, ["key"] = Key() }, ExtensionClient.NewNonce(), triggerUnlock: true, Token);

        Assert.Equal(0, app.Starts);
        Assert.Equal("1", answer.ErrorCode);
        Assert.Empty(rig.Owner.Heard);
    }

    [Fact]
    public async Task A_held_request_whose_unlock_is_refused_is_answered_as_not_open_and_reaches_no_owner()
    {
        await using var rig = await RelayRig.KeyedAsync(owner: false);
        var key = Key();
        var unlocks = new BrowserUnlocks(Paired(rig, key), new WaitingToUnlock(TimeProvider.System), TimeProvider.System);
        var held = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var app = BrowserUnlockEndpoint.Listen(rig.UnlockName, rig.Identity, unlocks, _ => held.TrySetResult(), _ => { });

        var asking = rig.Browser.RequestAsync("generate-password", new JsonObject { ["url"] = "https://shop.example/", ["id"] = _pairing, ["key"] = key }, ExtensionClient.NewNonce(), triggerUnlock: true, Token);
        await held.Task.WaitAsync(_wait, Token);
        unlocks.Refused();
        var answer = await asking.WaitAsync(_wait, Token);

        Assert.Equal("1", answer.ErrorCode);
        Assert.Empty(rig.Owner.Heard);
    }

    [Fact]
    public async Task A_request_naming_its_pairing_on_an_unlocked_keypaste_is_checked_at_once_and_one_the_owner_does_not_hold_is_error_8()
    {
        await using var rig = await RelayRig.KeyedAsync();
        var key = Key();

        var proven = await rig.Browser.RequestAsync("get-logins", new JsonObject { ["url"] = "https://github.com/", ["id"] = _pairing, ["key"] = key }, ExtensionClient.NewNonce(), triggerUnlock: true, Token);
        rig.Owner.CheckReply = new BrowserReply(BrowserOutcome.NotPaired, "no pairing of this browser has that id");
        await rig.Browser.RequestAsync("test-associate", Pairing(Key()), Token);
        var unknown = await rig.Browser.RequestAsync("get-logins", new JsonObject { ["url"] = "https://github.com/", ["id"] = _pairing, ["key"] = Key() }, ExtensionClient.NewNonce(), triggerUnlock: true, Token);

        Assert.Null(proven.ErrorCode);
        Assert.Equal(new BrowserCheckRequest(_pairing, key) { Vault = rig.VaultPath, Session = "session-one" }, rig.Owner.Asked[0]);
        Assert.Equal("8", unknown.ErrorCode);
    }

    [Fact]
    public async Task A_status_check_tells_the_extension_keypaste_is_locked_apart_from_not_running()
    {
        await using var rig = await RelayRig.KeyedAsync(owner: false);

        var notRunning = await rig.Browser.RequestAsync("get-databasehash", null, Token);
        using (BrowserUnlockEndpoint.Listen(rig.UnlockName, rig.Identity, new BrowserUnlocks(BrowserPairings.In(rig.Home), new WaitingToUnlock(TimeProvider.System), TimeProvider.System), _ => { }, _ => { }))
        {
            var locked = await rig.Browser.RequestAsync("get-databasehash", null, Token);

            Assert.Equal(("1", "locked"), (locked.ErrorCode, (string?)locked.Reply["keypaste"]));
        }

        Assert.Equal(("1", "not-running"), (notRunning.ErrorCode, (string?)notRunning.Reply["keypaste"]));
    }

    [Fact]
    public async Task A_held_request_is_finished_only_by_the_unlock_done_for_it_not_by_a_vault_unlocked_otherwise_before_it_was_refused()
    {
        await using var rig = await RelayRig.KeyedAsync(owner: false);
        var key = Key();
        var unlocks = new BrowserUnlocks(Paired(rig, key), new WaitingToUnlock(TimeProvider.System), TimeProvider.System);
        var held = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var answered = new CountingClock();
        using var app = BrowserUnlockEndpoint.Listen(rig.UnlockName, rig.Identity, unlocks, _ => held.TrySetResult(), _ => { }, answered);

        var asking = rig.Browser.RequestAsync("get-logins", new JsonObject { ["url"] = "https://github.com/login", ["id"] = _pairing, ["key"] = key }, ExtensionClient.NewNonce(), triggerUnlock: true, Token);
        await held.Task.WaitAsync(_wait, Token);
        rig.Owner.Listen();

        // The app has answered two more of the relay's asks of where its request stands since the owner listened, each still waiting.
        var since = answered.Timers;
        Eventually.Holds(() => answered.Timers >= since + 2, _wait, () => $"the relay stopped asking where its request stands; {EndOf(asking)}");
        Assert.False(asking.IsCompleted, $"the relay finished a request on an unlock that was not done for it; {EndOf(asking)}");
        unlocks.Refused();
        var answer = await asking.WaitAsync(_wait, Token);

        Assert.Equal("1", answer.ErrorCode);
        Assert.Empty(rig.Owner.Asked);
    }

    /// <summary>A busy app can leave a check of where the request stands unanswered: the relay asks again, and the request finishes once the person unlocks.</summary>
    /// <remarks>Never two in a row, which would leave a slow machine no room for a miss of its own before the third ends the wait.</remarks>
    [Theory]
    [InlineData("-")]
    [InlineData("-+-+-")]
    public async Task A_held_request_outlasts_checks_a_busy_app_leaves_unanswered(string checks)
    {
        await using var rig = await RelayRig.KeyedAsync(owner: false);
        using var app = new BusyApp(rig, checks);
        rig.Owner.ListReply = new BrowserListReply(BrowserOutcome.Done, string.Empty) { Site = "github.com", Names = [new BrowserLoginName("0123456789abcdef0123456789abcdef", "GitHub", "ada")] };

        var asking = await app.HoldAsync();
        Eventually.Holds(() => app.Left == 0 || asking.IsCompleted, _wait, () => $"the relay stopped asking where its request stands; {EndOf(asking)}");
        rig.Owner.Listen();
        app.Unlocks.Waiting.Unlocked(rig.VaultPath);
        var list = await asking.WaitAsync(_wait, Token);

        Assert.Null(list.ErrorCode);
        Assert.Equal("GitHub", (string?)list.Message!["entries"]![0]!["name"]);
    }

    /// <summary>A check left unanswered is no unlock: with a vault open for something else, the request is finished neither then nor once the person refuses it.</summary>
    [Fact]
    public async Task A_held_request_refused_after_an_unanswered_check_reaches_no_owner()
    {
        await using var rig = await RelayRig.KeyedAsync(owner: false);
        using var app = new BusyApp(rig, "-");

        var asking = await app.HoldAsync();
        rig.Owner.Listen();
        Eventually.Holds(() => app.Left == 0, _wait, () => $"the relay never asked where its request stands; {EndOf(asking)}");
        app.Unlocks.Refused();
        var answer = await asking.WaitAsync(_wait, Token);

        Assert.Equal("1", answer.ErrorCode);
        Assert.Empty(rig.Owner.Asked);
    }

    /// <summary>An app that answers nobody is gone after three checks in a row, and a vault open then finishes nothing.</summary>
    [Fact]
    public async Task A_held_request_ends_after_three_unanswered_checks_and_reaches_no_owner()
    {
        await using var rig = await RelayRig.KeyedAsync(owner: false);
        using var app = new BusyApp(rig, "----");

        var asking = await app.HoldAsync();
        rig.Owner.Listen();
        var answer = await asking.WaitAsync(_wait, Token);

        Assert.Equal("1", answer.ErrorCode);
        Assert.Equal(1, app.Left);
        Assert.Empty(rig.Owner.Asked);
    }

    [Fact]
    public async Task A_held_request_whose_app_quits_ends_and_reaches_no_owner()
    {
        await using var rig = await RelayRig.KeyedAsync(owner: false);
        using var app = new BusyApp(rig, "+");

        var asking = await app.HoldAsync();
        rig.Owner.Listen();
        Eventually.Holds(() => app.Left == 0, _wait, () => $"the relay never asked where its request stands; {EndOf(asking)}");
        app.Dispose();
        var answer = await asking.WaitAsync(_wait, Token);

        Assert.Equal("1", answer.ErrorCode);
        Assert.Empty(rig.Owner.Asked);
    }

    [Fact]
    public async Task A_status_check_says_locked_only_when_the_app_has_every_vault_locked()
    {
        await using var rig = await RelayRig.KeyedAsync(owner: false);

        using (BrowserUnlockEndpoint.Listen(rig.UnlockName, rig.Identity, new BrowserUnlocks(BrowserPairings.In(rig.Home), new WaitingToUnlock(TimeProvider.System), TimeProvider.System, () => false), _ => { }, _ => { }))
        {
            var unlockedApp = await rig.Browser.RequestAsync("get-databasehash", null, Token);

            Assert.Equal(("1", "not-running"), (unlockedApp.ErrorCode, (string?)unlockedApp.Reply["keypaste"]));
        }
    }

    [Fact]
    public async Task A_request_naming_a_pairing_this_computer_does_not_list_opens_no_unlock()
    {
        await using var rig = await RelayRig.KeyedAsync(owner: false);
        var unlocks = new BrowserUnlocks(Paired(rig, Key()), new WaitingToUnlock(TimeProvider.System), TimeProvider.System);
        var shown = 0;
        using var app = BrowserUnlockEndpoint.Listen(rig.UnlockName, rig.Identity, unlocks, _ => Interlocked.Increment(ref shown), _ => { });

        var answer = await rig.Browser.RequestAsync("get-logins", new JsonObject { ["url"] = "https://github.com/login", ["id"] = _pairing, ["key"] = Key() }, ExtensionClient.NewNonce(), triggerUnlock: true, Token);

        Assert.Equal("1", answer.ErrorCode);
        Assert.Equal(0, shown);
        Assert.Null(unlocks.Held);
    }

    /// <summary>
    /// One owner answers for every vault unlocked in its process, so with the first vault locked the relay reaches another's
    /// owner and the list it gets names the locked vault rather than saying keypaste is locked.
    /// </summary>
    [Fact]
    public async Task With_the_first_vault_locked_the_list_comes_from_another_vaults_owner_and_names_the_locked_one()
    {
        await using var rig = await RelayRig.KeyedAsync(owner: true, "Acme");
        rig.Owner.Session = null;
        var acme = rig.Others["Acme"];
        acme.Session = "session-acme";
        acme.ListReply = new BrowserListReply(BrowserOutcome.Done, string.Empty)
        {
            Site = "github.com",
            Names = [new BrowserLoginName("0123456789abcdef0123456789abcdef", "GitHub", "ada") { Vault = "Acme" }],
            LockedVaults = ["vault"],
        };
        var key = Key();
        await CheckAsync(rig, key);

        var list = await rig.Browser.RequestAsync("get-logins", new JsonObject { ["url"] = "https://github.com/login" }, Token);

        Assert.Null(list.ErrorCode);
        Assert.Equal("Acme", (string?)Assert.Single(list.Message!["entries"]!.AsArray())!["vault"]);
        Assert.Equal("vault", (string?)list.Message["lockedVaults"]![0]);
        Assert.Equal(
            new BrowserListRequest(_pairing, key, "https://github.com/login") { Vault = rig.Vaults[1].Path, Session = "session-acme" },
            Assert.IsType<BrowserListRequest>(acme.Asked[^1]));
        Assert.Empty(rig.Owner.Asked);
    }

    [Fact]
    public async Task With_the_first_vault_unlocked_no_other_vaults_owner_is_asked()
    {
        await using var rig = await RelayRig.KeyedAsync(owner: true, "Acme");
        var key = Key();
        await CheckAsync(rig, key);

        await rig.Browser.RequestAsync("get-logins", new JsonObject { ["url"] = "https://github.com/login" }, Token);

        Assert.IsType<BrowserListRequest>(rig.Owner.Asked[^1]);
        Assert.Empty(rig.Others["Acme"].Heard);
    }

    [Fact]
    public async Task With_every_vault_locked_a_request_is_answered_as_not_open_and_puts_one_row_on_the_first_vaults_app()
    {
        await using var rig = await RelayRig.KeyedAsync(owner: true, "Acme");
        rig.Owner.Session = null;
        rig.Others["Acme"].Session = null;
        var waiting = new WaitingToUnlock(TimeProvider.System);
        using var app = LockedAppEndpoint.Listen(rig.LockedAppName, rig.Identity, waiting, _ => { }, _ => { });

        var asking = await rig.Browser.RequestAsync("get-databasehash", null, ExtensionClient.NewNonce(), triggerUnlock: true, Token);

        Assert.Equal("1", asking.ErrorCode);
        Assert.Single(rig.Owner.Heard);
        Assert.Single(rig.Others["Acme"].Heard);
        Assert.Equal(1, await RowsBeforeOursAsync(rig.LockedAppName, waiting));
    }

    /// <summary>
    /// A locked or closed app has no owner listening on any vault's pipe, and a status check answered after the extension's
    /// timer would be shown as keypaste unreachable rather than locked.
    /// </summary>
    [Fact]
    public async Task With_no_owner_listening_on_any_vault_each_status_check_is_answered_as_not_open_before_the_extension_gives_up()
    {
        await using var rig = await RelayRig.KeyedAsync(owner: false, "Acme");
        await rig.Others["Acme"].StopAsync();

        async Task<TimeSpan> RefusedAfterAsync(string action, JsonObject? fields)
        {
            var (answer, waited) = await TimedAsync(rig, action, fields);
            Assert.Equal("1", answer.ErrorCode);
            return waited;
        }

        var hashWaited = await QuickerOfTwoAsync(() => RefusedAfterAsync("get-databasehash", null));
        var checkWaited = await QuickerOfTwoAsync(() => RefusedAfterAsync("test-associate", Pairing(Key())));

        Assert.True(hashWaited < _extensionStatusTimer, $"get-databasehash waited {(int)hashWaited.TotalMilliseconds} ms on the owners' pipes, past the extension's timer");
        Assert.True(checkWaited < _extensionStatusTimer, $"test-associate waited {(int)checkWaited.TotalMilliseconds} ms on the owners' pipes, past the extension's timer");
    }

    [Fact]
    public async Task With_the_first_two_vaults_owners_not_listening_a_status_check_is_answered_by_the_third_vaults_owner_before_the_extension_gives_up()
    {
        // Waiting on each of two silent pipes as long as a request does would take twice the extension's timer, well past timing noise.
        // A relay asks the owner it reached last first, so each measurement has a relay of its own.
        static async Task<TimeSpan> ToldAfterAsync()
        {
            await using var rig = await RelayRig.KeyedAsync(owner: false, "Beta", "Acme");
            await rig.Others["Beta"].StopAsync();
            var hash = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32));
            rig.Others["Acme"].Session = "session-acme";
            rig.Others["Acme"].DatabaseHash = hash;

            var (told, waited) = await TimedAsync(rig, "get-databasehash", null);

            Assert.Equal(hash, (string?)told.Message!["hash"]);
            Assert.Equal(
                new AttachRequest(rig.Vaults[2].Path) { Browser = BrowserIdentity.ChromeWebStore.Caller },
                Assert.IsType<AttachRequest>(Assert.Single(rig.Others["Acme"].Heard)));
            return waited;
        }

        var waited = await QuickerOfTwoAsync(ToldAfterAsync);

        Assert.True(waited < _extensionStatusTimer, $"get-databasehash waited {(int)waited.TotalMilliseconds} ms on the owners' pipes, past the extension's timer");
    }

    [Fact]
    public async Task An_owner_that_says_it_is_locked_is_answered_as_not_open()
    {
        await using var rig = await RelayRig.KeyedAsync();
        rig.Owner.Session = null;

        var answer = await rig.Browser.RequestAsync("lock-database", null, Token);

        Assert.Equal("1", answer.ErrorCode);
        Assert.Empty(rig.Owner.Asked);
    }

    [Fact]
    public async Task The_relay_attaches_as_the_browser_it_was_started_for_and_nothing_else()
    {
        await using var rig = await RelayRig.KeyedAsync();

        var hash = await rig.Browser.RequestAsync("get-databasehash", null, Token);

        Assert.Equal("2", hash.ErrorCode);
        var attached = Assert.IsType<AttachRequest>(Assert.Single(rig.Owner.Heard));
        Assert.Equal(new AttachRequest(rig.VaultPath) { Browser = BrowserIdentity.ChromeWebStore.Caller }, attached);
    }

    /// <summary>
    /// The hash the owner tells the attachment answers <c>get-databasehash</c> sealed, and comes with each pairing and check, as
    /// KeePassXC's answers carry it, so the extension keeps keypaste's pairing in a slot of its own.
    /// </summary>
    [Fact]
    public async Task The_hash_the_owner_tells_answers_get_databasehash_and_comes_with_each_pairing_and_check()
    {
        await using var rig = await RelayRig.KeyedAsync();
        var hash = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32));
        rig.Owner.DatabaseHash = hash;

        var told = await rig.Browser.RequestAsync("get-databasehash", new JsonObject { ["connectedKeys"] = new JsonArray(Key()) }, Token);
        var paired = await rig.Browser.RequestAsync("associate", new JsonObject { ["key"] = rig.Browser.PublicKey, ["idKey"] = Key() }, Token);
        var check = await CheckAsync(rig, Key());

        Assert.Equal(hash, (string?)told.Message!["hash"]);
        Assert.False(told.Message.ContainsKey("oldHash"));
        Assert.Equal(hash, (string?)paired.Message!["hash"]);
        Assert.Equal(_pairing, (string?)paired.Message["id"]);
        Assert.Equal(hash, (string?)check.Message!["hash"]);
        Assert.Equal(_pairing, (string?)check.Message["id"]);
    }

    [Fact]
    public async Task An_associate_reaches_the_owner_only_under_the_exchanged_session_key_and_names_only_the_identification_key()
    {
        await using var rig = await RelayRig.KeyedAsync();
        var identificationKey = Key();

        var strangers = await rig.Browser.RequestAsync("associate", new JsonObject { ["key"] = Key(), ["idKey"] = identificationKey }, Token);
        var paired = await rig.Browser.RequestAsync("associate", new JsonObject { ["key"] = rig.Browser.PublicKey, ["idKey"] = identificationKey }, Token);

        Assert.Equal("8", strangers.ErrorCode);
        Assert.Equal(_pairing, (string?)paired.Message!["id"]);
        Assert.Equal(new BrowserPairRequest(identificationKey) { Vault = rig.VaultPath, Session = "session-one" }, Assert.Single(rig.Owner.Asked));
    }

    [Fact]
    public async Task An_associate_the_owner_refuses_is_answered_with_error_6()
    {
        await using var rig = await RelayRig.KeyedAsync();
        rig.Owner.PairReply = new BrowserReply(BrowserOutcome.Refused, "this keypaste process does not pair browsers or fill logins in them");

        var answer = await rig.Browser.RequestAsync("associate", new JsonObject { ["key"] = rig.Browser.PublicKey, ["idKey"] = Key() }, Token);

        Assert.Equal("6", answer.ErrorCode);
    }

    /// <summary>
    /// The extension sends every pairing it holds with each request for logins, KeePassXC's among them; only the one the last
    /// check proved reaches the owner, whatever the request names. The list it gets back carries names and an empty password.
    /// </summary>
    [Fact]
    public async Task After_a_check_a_list_sends_the_owner_that_pairing_alone_and_seals_names_with_no_password()
    {
        await using var rig = await RelayRig.KeyedAsync();
        rig.Owner.ListReply = new BrowserListReply(BrowserOutcome.Done, string.Empty)
        {
            Site = "github.com",
            Names = [new BrowserLoginName("0123456789abcdef0123456789abcdef", "GitHub", "ada") { Vault = "Personal" }],
            LockedVaults = ["Acme"],
        };
        var key = Key();
        var check = await CheckAsync(rig, key);

        var list = await rig.Browser.RequestAsync(
            "get-logins",
            new JsonObject
            {
                ["id"] = "another pairing",
                ["url"] = "https://github.com/login",
                ["submitUrl"] = "https://github.com/session",
                ["keys"] = new JsonArray(
                    new JsonObject { ["id"] = "KeePassXC's own pairing", ["key"] = Key() },
                    new JsonObject { ["id"] = _pairing, ["key"] = key }),
            },
            Token);

        Assert.Equal(_pairing, (string?)check.Message!["id"]);
        Assert.Equal(
            new BrowserListRequest(_pairing, key, "https://github.com/login") { SubmitUrl = "https://github.com/session", Vault = rig.VaultPath, Session = "session-one" },
            Assert.IsType<BrowserListRequest>(rig.Owner.Asked[^1]));

        var message = list.Message;
        Assert.NotNull(message);
        Assert.Equal(1, (int)message["count"]!);
        Assert.Equal("github.com", (string?)message["site"]);
        Assert.Equal(["Acme"], message["lockedVaults"]!.AsArray().Select(vault => (string?)vault));
        var entry = Assert.Single(message["entries"]!.AsArray())!.AsObject();
        Assert.Equal(new[] { "login", "name", "password", "uuid", "vault" }, entry.Select(member => member.Key).Order(StringComparer.Ordinal));
        Assert.Equal(("ada", "GitHub", string.Empty, "Personal"), ((string?)entry["login"], (string?)entry["name"], (string?)entry["password"], (string?)entry["vault"]));
    }

    [Fact]
    public async Task An_empty_list_is_an_answer_that_still_names_the_locked_vaults()
    {
        await using var rig = await RelayRig.KeyedAsync();
        rig.Owner.ListReply = new BrowserListReply(BrowserOutcome.Done, string.Empty) { Site = "github.com", LockedVaults = ["Acme"] };
        var key = Key();
        await CheckAsync(rig, key);

        var list = await rig.Browser.RequestAsync("get-logins", new JsonObject { ["url"] = "https://github.com/login" }, Token);

        Assert.Null(list.ErrorCode);
        Assert.Empty(list.Message!["entries"]!.AsArray());
        Assert.Equal("Acme", (string?)list.Message["lockedVaults"]![0]);
    }

    [Fact]
    public async Task A_pick_sends_the_owner_the_item_under_the_proven_pairing_and_seals_its_one_login()
    {
        await using var rig = await RelayRig.KeyedAsync();
        rig.Owner.FillReply = new BrowserFillReply(BrowserOutcome.Done, string.Empty)
        {
            Logins = [new BrowserLogin("ada", "correct horse battery staple", "GitHub", "0123456789abcdef0123456789abcdef")],
        };
        var key = Key();
        await CheckAsync(rig, key);

        var pick = await rig.Browser.RequestAsync("get-login", new JsonObject { ["url"] = "https://github.com/login", ["uuid"] = "0123456789abcdef0123456789abcdef" }, Token);

        Assert.Equal(
            new BrowserReleaseRequest(_pairing, key, "https://github.com/login", "0123456789abcdef0123456789abcdef") { Vault = rig.VaultPath, Session = "session-one" },
            Assert.IsType<BrowserReleaseRequest>(rig.Owner.Asked[^1]));
        var entry = Assert.Single(pick.Message!["entries"]!.AsArray())!.AsObject();
        Assert.Equal(new[] { "login", "name", "password", "uuid" }, entry.Select(member => member.Key).Order(StringComparer.Ordinal));
        Assert.Equal("correct horse battery staple", (string?)entry["password"]);
        Assert.DoesNotContain("correct horse", pick.Reply.ToJsonString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Generate_password_opens_the_owner_s_window_with_the_page_and_its_field_s_rules_and_passes_on_what_was_applied()
    {
        await using var rig = await RelayRig.KeyedAsync();
        rig.Owner.Features = [BrowserFeatures.GeneratorWindow];
        rig.Owner.GenerateReply = new BrowserGenerateReply(BrowserOutcome.Done, string.Empty) { Generated = "w1" };
        var key = Key();
        await CheckAsync(rig, key);

        var opened = await rig.Browser.RequestAsync(
            "generate-password",
            new JsonObject { ["url"] = "https://shop.example/signup", ["settings"] = "window", ["passwordrules"] = "required: digit;", ["minlength"] = "10", ["maxlength"] = "40", ["pattern"] = "[a-z0-9]+" },
            Token);

        Assert.Equal(
            new BrowserGenerateRequest(_pairing, key, "https://shop.example/signup") { PasswordRules = "required: digit;", MinLength = 10, MaxLength = 40, Pattern = "[a-z0-9]+", Opens = true, Vault = rig.VaultPath, Session = "session-one" },
            Assert.IsType<BrowserGenerateRequest>(rig.Owner.Asked[^1]));
        Assert.Equal(("w1", false), ((string?)opened.Message!["window"], opened.Message.AsObject().ContainsKey("password")));
        Assert.Single(rig.Steps, step => step == "passed");

        rig.Owner.GenerateReply = new BrowserGenerateReply(BrowserOutcome.Done, string.Empty) { Password = "Tr0ub4dor&3-generated", Generated = "g1" };
        var given = await rig.Browser.RequestAsync("generate-password", new JsonObject { ["url"] = "https://shop.example/signup", ["window"] = "w1", ["left"] = "true" }, Token);

        var asked = Assert.IsType<BrowserGenerateRequest>(rig.Owner.Asked[^1]);
        Assert.Equal(("w1", true, false), (asked.Window, asked.Left, asked.Opens));
        Assert.Equal(("Tr0ub4dor&3-generated", "g1"), ((string?)given.Message!["password"], (string?)given.Message["generated"]));
        Assert.DoesNotContain("Tr0ub4dor", given.Reply.ToJsonString(), StringComparison.Ordinal);
        Assert.Single(rig.Steps, step => step == "passed");
    }

    /// <summary>An app still running from before the window reads none of what asks for it, and would make a password unseen.</summary>
    [Theory]
    [InlineData("settings", "window")]
    [InlineData("window", "w1")]
    [InlineData("settings", "password length=20 lower")]
    [InlineData("passwordrules", "required: digit;")]
    public async Task Generate_password_never_reaches_an_app_that_opens_no_window(string name, string value)
    {
        await using var rig = await RelayRig.KeyedAsync();
        rig.Owner.GenerateReply = new BrowserGenerateReply(BrowserOutcome.Done, string.Empty) { Password = "made-unseen", Generated = "g" };
        await CheckAsync(rig, Key());

        var answer = await rig.Browser.RequestAsync("generate-password", new JsonObject { ["url"] = "https://shop.example/", [name] = value }, Token);

        Assert.Equal("6", answer.ErrorCode);
        Assert.DoesNotContain(rig.Owner.Asked, asked => asked is BrowserGenerateRequest);
    }

    [Theory]
    [InlineData("settings", "password length=20 lower")]
    [InlineData("used", "g")]
    [InlineData("passwordrules", "required: digit;")]
    public async Task Generate_password_from_an_extension_that_made_them_in_the_page_never_opens_the_window(string name, string value)
    {
        await using var rig = await RelayRig.KeyedAsync();
        rig.Owner.Features = [BrowserFeatures.GeneratorWindow];
        rig.Owner.GenerateReply = new BrowserGenerateReply(BrowserOutcome.Refused, "too old");
        await CheckAsync(rig, Key());

        var answer = await rig.Browser.RequestAsync("generate-password", new JsonObject { ["url"] = "https://shop.example/", [name] = value }, Token);

        Assert.Equal("6", answer.ErrorCode);
        var asked = Assert.IsType<BrowserGenerateRequest>(rig.Owner.Asked[^1]);
        Assert.Equal((false, null), (asked.Opens, asked.Window));
    }

    [Fact]
    public async Task Generate_password_with_a_length_that_is_not_a_number_or_before_a_check_reaches_no_owner()
    {
        await using var rig = await RelayRig.KeyedAsync();

        var unchecked_ = await rig.Browser.RequestAsync("generate-password", new JsonObject { ["url"] = "https://shop.example/" }, Token);
        await CheckAsync(rig, Key());
        var asked = rig.Owner.Asked.Count;
        var notANumber = await rig.Browser.RequestAsync("generate-password", new JsonObject { ["url"] = "https://shop.example/", ["maxlength"] = "lots" }, Token);

        Assert.Equal("8", unchecked_.ErrorCode);
        Assert.Equal("6", notANumber.ErrorCode);
        Assert.Equal(asked, rig.Owner.Asked.Count);
    }

    [Theory]
    [InlineData(null, "", BrowserWrite.Save)]
    [InlineData(null, "0123456789abcdef0123456789abcdef", BrowserWrite.Update)]
    [InlineData("choose", "", BrowserWrite.Choose)]
    [InlineData("save", "0123456789abcdef0123456789abcdef", BrowserWrite.Save)]
    public async Task Set_login_sends_the_owner_the_tab_s_page_the_form_s_login_and_what_the_person_answered(string? answered, string uuid, BrowserWrite write)
    {
        await using var rig = await RelayRig.KeyedAsync();
        rig.Owner.SaveReply = new BrowserSaveReply(BrowserOutcome.Done, string.Empty) { Written = BrowserWritten.Saved, Uuid = "fedcba9876543210fedcba9876543210" };
        var key = Key();
        await CheckAsync(rig, key);
        var message = new JsonObject
        {
            ["url"] = "https://github.com/settings",
            ["submitUrl"] = "https://github.com/session",
            ["login"] = "ada",
            ["password"] = "n3w-s3cret",
            ["group"] = "Work",
            ["uuid"] = uuid,
        };

        if (answered is not null)
        {
            message["answer"] = answered;
        }

        var answer = await rig.Browser.RequestAsync("set-login", message, Token);

        Assert.Equal(
            new BrowserSaveRequest(_pairing, key, "https://github.com/settings", write) { SubmitUrl = "https://github.com/session", Username = "ada", Password = "n3w-s3cret", Uuid = uuid, Folder = "Work", Vault = rig.VaultPath, Session = "session-one" },
            Assert.IsType<BrowserSaveRequest>(rig.Owner.Asked[^1]));
        Assert.Null(answer.ErrorCode);
        Assert.Equal("fedcba9876543210fedcba9876543210", (string?)answer.Message!["uuid"]);
        Assert.Equal("saved", (string?)answer.Message["written"]);
        Assert.Equal(string.Empty, (string?)answer.Message["error"]);
    }

    [Theory]
    [InlineData("keep-draft", BrowserWrite.Draft)]
    [InlineData("discard-draft", BrowserWrite.Discard)]
    [InlineData("undo-login", BrowserWrite.Undo)]
    public async Task Keypaste_s_own_draft_and_undo_actions_reach_the_owner_as_writes(string action, BrowserWrite write)
    {
        await using var rig = await RelayRig.KeyedAsync();
        rig.Owner.SaveReply = new BrowserSaveReply(BrowserOutcome.Done, string.Empty) { Written = BrowserWritten.Drafted, Uuid = "fedcba9876543210fedcba9876543210" };
        var key = Key();
        await CheckAsync(rig, key);

        var answer = await rig.Browser.RequestAsync(action, new JsonObject { ["url"] = "https://shop.example/", ["login"] = "ada", ["generated"] = "g1", ["uuid"] = "u1" }, Token);

        var sent = Assert.IsType<BrowserSaveRequest>(rig.Owner.Asked[^1]);
        Assert.Equal((write, string.Empty), (sent.Write, sent.Password));
        Assert.Null(answer.ErrorCode);
    }

    [Theory]
    [InlineData("save", true, true)]
    [InlineData("automatic", true, true)]
    [InlineData("choose", true, true)]
    [InlineData("update", true, false)]
    [InlineData("save", false, false)]
    public async Task An_email_reaches_only_an_owner_that_keeps_it_with_an_answer_that_may_save_a_new_login(string answered, bool knows, bool sent)
    {
        await using var rig = await RelayRig.KeyedAsync();
        rig.Owner.Features = knows ? BrowserFeatures.All : [BrowserFeatures.Saves];
        rig.Owner.SaveReply = new BrowserSaveReply(BrowserOutcome.Done, string.Empty) { Written = BrowserWritten.Saved, Uuid = _uuid };
        await CheckAsync(rig, Key());
        var asked = rig.Owner.Asked.Count;
        var save = new JsonObject { ["url"] = "https://shop.example/", ["login"] = "dana", ["password"] = "pw", ["answer"] = answered, ["uuid"] = answered == "update" ? _uuid : string.Empty, ["email"] = "dana@mail.example" };

        var answer = await rig.Browser.RequestAsync("set-login", save, Token);
        save["email"] = new string('e', BrowserSaveRequest.LongestEmail + 1);
        var tooLong = await rig.Browser.RequestAsync("set-login", save, Token);

        Assert.Equal(sent ? null : "6", answer.ErrorCode);
        Assert.Equal("6", tooLong.ErrorCode);
        Assert.Equal(sent ? ["dana@mail.example"] : [], rig.Owner.Asked.Skip(asked).Cast<BrowserSaveRequest>().Select(request => request.Email));
    }

    [Theory]
    [InlineData("set-login", BrowserSaveReply.NotPlainText, true)]
    [InlineData("set-login", BrowserSaveReply.NotStorable, true)]
    [InlineData("keep-draft", BrowserSaveReply.NotPlainText, false)]
    [InlineData("set-login", "the vault has no folder named Work", false)]
    public async Task Only_the_refusal_of_a_text_keypaste_doesn_t_take_is_answered_in_keypaste_s_words(string action, string reason, bool told)
    {
        await using var rig = await RelayRig.KeyedAsync();
        rig.Owner.SaveReply = new BrowserSaveReply(BrowserOutcome.Refused, reason);
        await CheckAsync(rig, Key());

        var answer = await rig.Browser.RequestAsync(action, new JsonObject { ["url"] = "https://github.com/", ["login"] = "ada", ["password"] = "pw", ["generated"] = "g1" }, Token);

        Assert.Equal("6", answer.ErrorCode);
        Assert.Equal(told, (string?)answer.Reply["error"] == reason);
        Assert.DoesNotContain("Work", (string?)answer.Reply["error"], StringComparison.Ordinal);
    }

    /// <summary>JSON can write half of an emoji's two UTF-16 units, which is no text, and a page can put one in a field.</summary>
    [Theory]
    [InlineData("""{"action":"set-login","url":"https://github.com/","login":"a\ud83dda","password":"pw"}""", "6", BrowserSaveReply.NotStorable)]
    [InlineData("""{"action":"set-login","url":"https://github.com/","login":"ada","password":"p\ude00w"}""", "6", BrowserSaveReply.NotStorable)]
    [InlineData("""{"action":"set-login","url":"https://github.com/\ud83d","login":"ada","password":"p\ude00w"}""", "4", "Cannot decrypt message")]
    [InlineData("""{"action":"set-login","url":"https://github.com/","login":"ada","password":"pw","\ud83d":"x"}""", "4", "Cannot decrypt message")]
    [InlineData("""{"action":"get-logins","url":"https://github.com/\ud83d"}""", "4", "Cannot decrypt message")]
    [InlineData("""{"action":"get-logins","url":"https://github.com/","password":"p\ude00w"}""", "4", "Cannot decrypt message")]
    public async Task Half_an_emoji_in_a_sealed_message_is_refused_and_the_relay_goes_on(string message, string code, string words)
    {
        await using var rig = await RelayRig.KeyedAsync();
        await CheckAsync(rig, Key());
        var asked = rig.Owner.Asked.Count;
        var nonce = ExtensionClient.NewNonce();

        await rig.Browser.SendAsync(Request(message.Contains("set-login", StringComparison.Ordinal) ? "set-login" : "get-logins", rig.Browser.Seal(Encoding.UTF8.GetBytes(message), nonce), nonce), Token);
        var reply = await rig.Browser.ReceiveAsync(Token).WaitAsync(_wait, Token);

        Assert.Equal((code, words), ((string?)reply?["errorCode"], (string?)reply?["error"]));
        Assert.Equal(asked, rig.Owner.Asked.Count);
        await CheckAsync(rig, Key());
    }

    [Theory]
    [InlineData("""{"action":"get-databasehash","nonce":"\ud83d","message":"x"}""")]
    [InlineData("""{"action":"\ude00"}""")]
    [InlineData("""{"action":"get-databasehash","\ud83d":"x"}""")]
    public async Task Half_an_emoji_outside_the_seal_is_refused_as_any_bad_message_and_the_relay_goes_on(string message)
    {
        await using var rig = await RelayRig.KeyedAsync();

        await NativeMessages.WriteAsync(rig.ToRelay, Encoding.UTF8.GetBytes(message), Token);
        var reply = await rig.Browser.ReceiveAsync(Token).WaitAsync(_wait, Token);

        Assert.Equal(("13", string.Empty), ((string?)reply?["errorCode"], (string?)reply?["action"]));
        await CheckAsync(rig, Key());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_list_says_which_logins_have_a_code_only_when_the_owner_marks_them(bool marks)
    {
        await using var rig = await RelayRig.KeyedAsync();
        rig.Owner.Features = marks ? BrowserFeatures.All : [BrowserFeatures.Fill];
        rig.Owner.ListReply = new BrowserListReply(BrowserOutcome.Done, string.Empty) { Site = "github.com", Names = [new BrowserLoginName(_uuid, "GitHub", "ada") { HasCode = true }, new BrowserLoginName(_uuid, "GitHub work", "ada")] };
        await CheckAsync(rig, Key());

        var list = await rig.Browser.RequestAsync("get-logins", new JsonObject { ["url"] = "https://github.com/login" }, Token);

        var entries = list.Message!["entries"]!.AsArray().Select(entry => entry!.AsObject()).ToList();
        Assert.Equal(marks ? ["true", "false"] : new string?[] { null, null }, entries.Select(entry => (string?)entry["hasCode"]));
        Assert.All(entries, entry => Assert.Equal(marks, entry.ContainsKey("hasCode")));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_check_names_the_never_save_list_and_the_list_is_read_and_added_to_only_when_the_owner_decides_it(bool decides)
    {
        await using var rig = await RelayRig.KeyedAsync();
        rig.Owner.Features = decides ? BrowserFeatures.All : [BrowserFeatures.Fill];
        rig.Owner.CheckReply = new BrowserReply(BrowserOutcome.Done, string.Empty) { NeverSites = "0123456789abcdef" };
        rig.Owner.NeverSitesReply = new BrowserNeverSitesReply(BrowserOutcome.Done, string.Empty) { Fingerprint = "fedcba9876543210", Sites = ["example.com", "example.org"] };
        var key = Key();
        var check = await CheckAsync(rig, key);

        var read = await rig.Browser.RequestAsync("never-sites", [], Token);
        var added = await rig.Browser.RequestAsync("never-sites", new JsonObject { ["url"] = "https://app.example.com", ["added"] = "1796302800123" }, Token);

        Assert.Equal(decides ? "0123456789abcdef" : null, (string?)check.Message!["neverSites"]);

        if (!decides)
        {
            Assert.Equal(("12", "12"), (read.ErrorCode, added.ErrorCode));
            Assert.Empty(rig.Owner.Asked.OfType<BrowserNeverSitesRequest>());
            return;
        }

        Assert.Equal("fedcba9876543210", (string?)added.Message!["neverSites"]);
        Assert.Equal(["example.com", "example.org"], read.Message!["sites"]!.AsArray().Select(site => (string)site!));
        var asked = rig.Owner.Asked.OfType<BrowserNeverSitesRequest>().ToList();
        Assert.Equal([null, new NeverSiteChoice("https://app.example.com", DateTimeOffset.FromUnixTimeMilliseconds(1796302800123))], asked.Select(request => request.Add));
        Assert.All(asked, request => Assert.Equal((_pairing, key), (request.Pairing, request.IdentificationKey)));
    }

    [Theory]
    [InlineData("https://example.com/account?token=1", "1796302800123")]
    [InlineData("example.com", "1796302800123")]
    [InlineData("", "1796302800123")]
    [InlineData(null, "1796302800123")]
    [InlineData("https://example.com", null)]
    [InlineData("https://example.com", "")]
    [InlineData("https://example.com", "-1")]
    [InlineData("https://example.com", "yesterday")]
    [InlineData("https://example.com", "253402300800000")]
    public async Task A_never_save_choice_that_is_not_a_page_s_scheme_and_host_with_a_time_never_reaches_the_owner(string? url, string? added)
    {
        await using var rig = await RelayRig.KeyedAsync();
        rig.Owner.Features = BrowserFeatures.All;
        await CheckAsync(rig, Key());
        var request = new JsonObject();

        if (url is not null)
        {
            request["url"] = url;
        }

        if (added is not null)
        {
            request["added"] = added;
        }

        var answer = await rig.Browser.RequestAsync("never-sites", request, Token);

        Assert.Equal("6", answer.ErrorCode);
        Assert.Empty(rig.Owner.Asked.OfType<BrowserNeverSitesRequest>());
    }

    [Fact]
    public async Task The_never_save_list_needs_a_pairing_proven_in_this_unlock_and_never_asks_for_an_unlock()
    {
        await using var rig = await RelayRig.KeyedAsync();
        rig.Owner.Features = BrowserFeatures.All;

        var unproven = await rig.Browser.RequestAsync("never-sites", [], Token);
        await CheckAsync(rig, Key());
        rig.Owner.Session = "session-two";
        await rig.Owner.StopAsync();
        rig.Owner.Listen();
        var later = await rig.Browser.RequestAsync("never-sites", [], Token);

        Assert.Equal(("8", "8"), (unproven.ErrorCode, later.ErrorCode));
        Assert.Empty(rig.Owner.Asked.OfType<BrowserNeverSitesRequest>());
    }

    [Fact]
    public async Task A_never_save_choice_the_owner_refuses_is_error_6()
    {
        await using var rig = await RelayRig.KeyedAsync();
        rig.Owner.Features = BrowserFeatures.All;
        rig.Owner.NeverSitesReply = new BrowserNeverSitesReply(BrowserOutcome.Refused, "the list is full");
        await CheckAsync(rig, Key());

        var answer = await rig.Browser.RequestAsync("never-sites", new JsonObject { ["url"] = "https://example.com", ["added"] = "1796302800123" }, Token);

        Assert.Equal("6", answer.ErrorCode);
    }

    [Fact]
    public async Task A_write_the_owner_refuses_is_error_6()
    {
        await using var rig = await RelayRig.KeyedAsync();
        rig.Owner.SaveReply = new BrowserSaveReply(BrowserOutcome.Refused, "this browser proposed too many logins");
        await CheckAsync(rig, Key());

        var answer = await rig.Browser.RequestAsync("set-login", new JsonObject { ["url"] = "https://github.com/", ["login"] = "ada", ["password"] = "pw" }, Token);

        Assert.Equal("6", answer.ErrorCode);
    }

    [Fact]
    public async Task Get_totp_sends_the_owner_the_picked_item_and_seals_only_its_code()
    {
        await using var rig = await RelayRig.KeyedAsync();
        rig.Owner.CodeReply = new BrowserCodeReply(BrowserOutcome.Done, string.Empty) { Code = "492039" };
        var key = Key();
        await CheckAsync(rig, key);

        var answer = await rig.Browser.RequestAsync("get-totp", new JsonObject { ["url"] = "https://github.com/sessions/two-factor", ["uuid"] = "0123456789abcdef0123456789abcdef" }, Token);
        var asked = rig.Owner.Asked.Count;
        var noItem = await rig.Browser.RequestAsync("get-totp", new JsonObject { ["url"] = "https://github.com/" }, Token);

        Assert.Equal(
            new BrowserCodeRequest(_pairing, key, "https://github.com/sessions/two-factor", "0123456789abcdef0123456789abcdef") { Vault = rig.VaultPath, Session = "session-one" },
            Assert.IsType<BrowserCodeRequest>(rig.Owner.Asked[asked - 1]));
        Assert.Equal("492039", (string?)answer.Message!["totp"]);
        Assert.Equal(new[] { "continueSeconds", "continueSite", "id", "nonce", "success", "totp", "version" }, answer.Message.Select(member => member.Key).Order(StringComparer.Ordinal));
        Assert.Equal("15", noItem.ErrorCode);
        Assert.Equal(asked, rig.Owner.Asked.Count);
    }

    [Theory]
    [InlineData(true, "true")]
    [InlineData(false, "false")]
    [InlineData(null, null)]
    public async Task Has_code_seals_yes_or_no_leaves_it_out_when_keypaste_cannot_say_and_says_nothing_else(bool? has, string? told)
    {
        await using var rig = await RelayRig.KeyedAsync();
        rig.Owner.Features = BrowserFeatures.All;
        rig.Owner.HasCodeReply = new BrowserHasCodeReply(BrowserOutcome.Done, string.Empty) { HasCode = has };
        var key = Key();
        await CheckAsync(rig, key);

        var answer = await rig.Browser.RequestAsync("has-code", new JsonObject { ["url"] = "https://github.com/sessions/two-factor" }, Token);

        Assert.Equal(
            new BrowserHasCodeRequest(_pairing, key, "https://github.com/sessions/two-factor") { Vault = rig.VaultPath, Session = "session-one" },
            Assert.IsType<BrowserHasCodeRequest>(rig.Owner.Asked[^1]));
        Assert.Equal(told, (string?)answer.Message!["hasCode"]);
        string[] members = told is null ? ["nonce", "success", "version"] : ["hasCode", "nonce", "success", "version"];
        Assert.Equal(members, answer.Message.Select(member => member.Key).Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task Has_code_is_refused_for_a_frame_no_address_no_pairing_or_an_owner_that_does_not_know_it_and_none_reaches_the_owner()
    {
        await using var rig = await RelayRig.KeyedAsync();
        rig.Owner.Features = BrowserFeatures.All;
        var page = new JsonObject { ["url"] = "https://github.com/" };

        var unpaired = await rig.Browser.RequestAsync("has-code", page.DeepClone().AsObject(), Token);
        await CheckAsync(rig, Key());
        var frame = await rig.Browser.RequestAsync("has-code", new JsonObject { ["url"] = "https://idmsa.apple.com/", ["topUrl"] = "https://www.icloud.com/" }, Token);
        var noAddress = await rig.Browser.RequestAsync("has-code", new JsonObject(), Token);
        rig.Owner.Features = [BrowserFeatures.Codes];
        var older = await rig.Browser.RequestAsync("has-code", page, Token);

        Assert.Equal(["8", "6", "14", "12"], new[] { unpaired, frame, noAddress, older }.Select(answer => answer.ErrorCode));
        Assert.DoesNotContain(rig.Owner.Asked, asked => asked is BrowserHasCodeRequest);
    }

    /// <summary>What a lock or a reload stops as it is sent is answered as a locked vault and a refusal already are, with none of it in the answer.</summary>
    [Theory]
    [InlineData("get-login", AuditMethod.VaultLocked, "1")]
    [InlineData("get-login", AuditMethod.VaultChanged, "6")]
    [InlineData("get-totp", AuditMethod.VaultLocked, "1")]
    [InlineData("get-totp", AuditMethod.VaultChanged, "6")]
    [InlineData("generate-password", AuditMethod.VaultLocked, "1")]
    [InlineData("generate-password", AuditMethod.VaultChanged, "6")]
    public async Task What_is_stopped_as_it_is_sent_reaches_the_extension_as_the_refusal_it_already_shows(string action, AuditMethod method, string error)
    {
        await using var rig = await RelayRig.KeyedAsync();
        var release = new StoppedRelease(method);
        rig.Owner.FillReply = new BrowserFillReply(BrowserOutcome.Done, string.Empty) { Logins = [new BrowserLogin("dana", "s3cret", "GitHub", "0123456789abcdef0123456789abcdef")], Release = release };
        rig.Owner.CodeReply = new BrowserCodeReply(BrowserOutcome.Done, string.Empty) { Code = "492039", Release = release };
        rig.Owner.Features = [BrowserFeatures.GeneratorWindow];
        rig.Owner.GenerateReply = new BrowserGenerateReply(BrowserOutcome.Done, string.Empty) { Password = "s3cret", Generated = "g", Release = release };
        await CheckAsync(rig, Key());

        var answer = await rig.Browser.RequestAsync(action, new JsonObject { ["url"] = "https://github.com/", ["uuid"] = "0123456789abcdef0123456789abcdef" }, Token);

        Assert.Equal(error, answer.ErrorCode);
        Assert.Null(answer.Message);
    }

    private sealed class StoppedRelease(AuditMethod method) : IRelease
    {
        public ReleaseStop? Start() => new(method, "the vault was locked before this was sent", Recorded: true);
    }

    [Theory]
    [InlineData(BrowserOutcome.Locked, "1")]
    [InlineData(BrowserOutcome.Refused, "6")]
    [InlineData(BrowserOutcome.NotPaired, "8")]
    public async Task Has_code_the_owner_does_not_answer_is_an_error_and_never_a_no(BrowserOutcome outcome, string error)
    {
        await using var rig = await RelayRig.KeyedAsync();
        rig.Owner.Features = BrowserFeatures.All;
        rig.Owner.HasCodeReply = new BrowserHasCodeReply(outcome, "why");
        await CheckAsync(rig, Key());

        var answer = await rig.Browser.RequestAsync("has-code", new JsonObject { ["url"] = "https://github.com/" }, Token);

        Assert.Equal(error, answer.ErrorCode);
        Assert.Null(answer.Message);
    }

    [Fact]
    public async Task Has_code_with_every_vault_locked_is_not_open_and_never_knocks_even_when_it_asks_to_unlock()
    {
        await using var rig = await RelayRig.KeyedAsync();
        rig.Owner.Features = BrowserFeatures.All;
        var key = Key();
        await CheckAsync(rig, key);
        rig.Owner.Session = null;
        var waiting = new WaitingToUnlock(TimeProvider.System);
        using var app = LockedAppEndpoint.Listen(rig.LockedAppName, rig.Identity, waiting, _ => { }, _ => { });

        var answer = await rig.Browser.RequestAsync("has-code", new JsonObject { ["url"] = "https://github.com/", ["id"] = _pairing, ["key"] = key }, ExtensionClient.NewNonce(), triggerUnlock: true, Token);

        Assert.Equal("1", answer.ErrorCode);
        Assert.Equal(0, await RowsBeforeOursAsync(rig.LockedAppName, waiting));
    }

    [Fact]
    public async Task Has_code_with_keypaste_closed_starts_nothing_even_when_it_asks_to_unlock()
    {
        using var app = new FakeAppStarter(() => throw new InvalidOperationException("the app was started"));
        await using var rig = await RelayRig.KeyedAsync(app, owner: false);

        var answer = await rig.Browser.RequestAsync("has-code", new JsonObject { ["url"] = "https://github.com/", ["id"] = _pairing, ["key"] = Key() }, ExtensionClient.NewNonce(), triggerUnlock: true, Token);

        Assert.NotNull(answer.ErrorCode);
        Assert.Equal(0, app.Starts);
    }

    [Fact]
    public async Task A_pick_the_person_refused_is_error_6_and_one_with_no_item_reaches_no_owner()
    {
        await using var rig = await RelayRig.KeyedAsync();
        rig.Owner.FillReply = new BrowserFillReply(BrowserOutcome.Refused, "a person refused to fill this login here");
        await CheckAsync(rig, Key());

        var refused = await rig.Browser.RequestAsync("get-login", new JsonObject { ["url"] = "https://github.com/login", ["uuid"] = "0123456789abcdef0123456789abcdef" }, Token);
        var asked = rig.Owner.Asked.Count;
        var noItem = await rig.Browser.RequestAsync("get-login", new JsonObject { ["url"] = "https://github.com/login" }, Token);

        Assert.Equal("6", refused.ErrorCode);
        Assert.Equal("15", noItem.ErrorCode);
        Assert.Equal(asked, rig.Owner.Asked.Count);
    }

    [Theory]
    [InlineData("open", BrowserShow.Open, "", "")]
    [InlineData("new-login", BrowserShow.NewLogin, "Acme", "https://github.com/login?next=/")]
    [InlineData("unlock", BrowserShow.Unlock, "Acme", "")]
    public async Task Open_keypaste_asks_the_owner_to_show_what_the_person_pressed(string what, BrowserShow shown, string vault, string url)
    {
        await using var rig = await RelayRig.KeyedAsync();
        await CheckAsync(rig, Key());

        var answer = await rig.Browser.RequestAsync("open-keypaste", new JsonObject { ["what"] = what, ["vault"] = vault, ["url"] = url }, Token);

        Assert.NotNull(answer.Message);
        Assert.Equal(new BrowserShowRequest(shown) { VaultName = vault, Url = url, Vault = rig.VaultPath, Session = "session-one" }, Assert.IsType<BrowserShowRequest>(rig.Owner.Asked[^1]));
    }

    /// <summary>A browser not paired yet starts the app once, at the first vault, and is told only that it did: nothing it sent reaches the start.</summary>
    [Fact]
    public async Task With_keypaste_closed_a_browser_not_paired_yet_starts_the_app_once_and_learns_nothing_else_T81()
    {
        using var app = new FakeAppStarter(() => null);
        await using var rig = await RelayRig.KeyedAsync(app, owner: false);
        var start = new JsonObject { ["what"] = "start", ["vault"] = "/tmp/other.kdbx", ["url"] = "https://example.com/", ["path"] = "/tmp/other", ["id"] = _pairing, ["key"] = Key() };

        var answer = await rig.Browser.RequestAsync("open-keypaste", start, Token);
        var again = await rig.Browser.RequestAsync("open-keypaste", new JsonObject { ["what"] = "start" }, Token);

        Assert.Equal([rig.VaultPath], app.Vaults);
        Assert.All([answer, again], each => Assert.Equal(["nonce", "success", "version"], each.Message!.AsObject().Select(member => member.Key).Order()));
        Assert.Empty(rig.Owner.Heard);
    }

    [Fact]
    public async Task With_no_vault_yet_a_start_names_none_and_is_limited_as_well_T81()
    {
        using var app = new FakeAppStarter(() => null);
        await using var rig = await RelayRig.KeyedAsync(app, owner: false);
        rig.HasVaults = false;

        var answer = await StartAsync(rig);
        var again = await StartAsync(rig);

        Assert.NotNull(answer.Message);
        Assert.NotNull(again.Message);
        Assert.Equal([null], app.Vaults);
    }

    /// <summary>A start for a browser not paired yet and one for a page's logins count as one, so pairing or not gives a program no second start.</summary>
    [Fact]
    public async Task A_paired_browsers_start_holds_back_one_for_a_browser_not_paired_T81()
    {
        using var app = new FakeAppStarter(() => null, fails: "no such file");
        await using var rig = await RelayRig.KeyedAsync(app, owner: false);

        await rig.Browser.RequestAsync("get-logins", new JsonObject { ["url"] = "https://github.com/login", ["id"] = _pairing, ["key"] = Key() }, ExtensionClient.NewNonce(), triggerUnlock: true, Token);
        Assert.Equal(1, app.Starts);
        var answer = await StartAsync(rig);

        Assert.Equal("6", answer.ErrorCode);
        Assert.Equal(1, app.Starts);
    }

    /// <summary>Pressed again while the failed start still holds back the next, the person is told at once, in the same bytes, that keypaste isn't running.</summary>
    [Fact]
    public async Task A_second_press_soon_after_a_failed_start_is_refused_as_the_first_and_starts_nothing_T81()
    {
        using var app = new FakeAppStarter(() => null, fails: "no such file");
        await using var rig = await RelayRig.KeyedAsync(app, owner: false);

        var first = await StartAsync(rig);
        var second = await StartAsync(rig);

        Assert.Equal("6", first.ErrorCode);
        Assert.Equal(first.Reply.ToJsonString(), second.Reply.ToJsonString());
        Assert.Equal(1, app.Starts);
    }

    /// <summary>
    /// While a failed start holds back the next, a press that only starts the app is refused at once, and a paired browser's request, which
    /// can wait, still finds the app once the person opens it and finishes after its unlock. Neither starts it again.
    /// </summary>
    [Fact]
    public async Task After_a_failed_start_a_press_is_refused_at_once_while_a_paired_browsers_request_waits_for_the_app_and_finishes_once_unlocked_T81()
    {
        using var starter = new FakeAppStarter(() => null, fails: "no such file");
        await using var rig = await RelayRig.KeyedAsync(starter, owner: false);
        var key = Key();
        rig.Owner.ListReply = new BrowserListReply(BrowserOutcome.Done, string.Empty) { Site = "github.com", Names = [new BrowserLoginName("0123456789abcdef0123456789abcdef", "GitHub", "ada")] };

        var failed = await StartAsync(rig);
        var again = await StartAsync(rig);
        Assert.Equal(("6", "6"), (failed.ErrorCode, again.ErrorCode));
        Assert.Equal(0, rig.StartClock.Waits);

        var asking = rig.Browser.RequestAsync("get-logins", new JsonObject { ["url"] = "https://github.com/login", ["id"] = _pairing, ["key"] = key }, ExtensionClient.NewNonce(), triggerUnlock: true, Token);
        Eventually.Holds(() => rig.StartClock.Waits > 0 || asking.IsCompleted, _wait, "the relay never waited for the app");
        Assert.False(asking.IsCompleted, "the relay gave the request up without waiting for the app");

        // The person opens keypaste, then unlocks it.
        var unlocks = new BrowserUnlocks(Paired(rig, key), new WaitingToUnlock(TimeProvider.System), TimeProvider.System);
        var held = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var app = BrowserUnlockEndpoint.Listen(rig.UnlockName, rig.Identity, unlocks, _ => held.TrySetResult(), _ => { });
        await held.Task.WaitAsync(_wait, Token);
        rig.Owner.Listen();
        unlocks.Waiting.Unlocked(rig.VaultPath);
        var list = await asking.WaitAsync(_wait, Token);

        Assert.Null(list.ErrorCode);
        Assert.Equal("GitHub", (string?)list.Message!["entries"]![0]!["name"]);
        Assert.Equal(1, starter.Starts);
    }

    [Fact]
    public async Task An_app_already_running_is_not_started_again_for_a_browser_not_paired_yet_T81()
    {
        using var app = new FakeAppStarter(() => throw new InvalidOperationException("the app was started"));
        await using var rig = await RelayRig.KeyedAsync(app, owner: false);
        Assert.True(AppClaim.TryAcquire(rig.Home, out var claim));
        using var held = claim;
        using var listening = claim.Listen(() => Task.CompletedTask, _ => { });

        Assert.NotNull((await StartAsync(rig)).Message);
        Assert.Equal(0, app.Starts);
    }

    /// <summary>No app beside the relay, one that fails and one uninstalled are refused in the same bytes, which name no cause, path or vault.</summary>
    [Fact]
    public async Task A_start_that_cannot_happen_is_refused_the_same_way_whatever_the_cause_T81()
    {
        using var broken = new FakeAppStarter(() => null, fails: "could not start /Applications/keypaste.app");
        using var removed = new FakeAppStarter(() => throw new InvalidOperationException("the app was started"));
        await using var alone = await RelayRig.KeyedAsync(owner: false);
        await using var failing = await RelayRig.KeyedAsync(broken, owner: false);
        await using var uninstalled = await RelayRig.KeyedAsync(removed, owner: false);
        UninstalledMark.Leave(uninstalled.Home, DateTimeOffset.UnixEpoch);

        string[] refused = [(await StartAsync(alone)).Reply.ToJsonString(), (await StartAsync(failing)).Reply.ToJsonString(), (await StartAsync(uninstalled)).Reply.ToJsonString()];

        Assert.Equal("""{"action":"open-keypaste","errorCode":"6","error":"Action cancelled or denied"}""", Assert.Single(refused.Distinct()));
        Assert.Equal(1, broken.Starts);
        Assert.Equal(0, removed.Starts);
    }

    /// <summary>Every other thing the person presses still needs a pairing, and starts nothing.</summary>
    [Theory]
    [InlineData("open")]
    [InlineData("new-login")]
    [InlineData("unlock")]
    [InlineData("Start")]
    [InlineData("")]
    public async Task Only_start_starts_the_app_for_a_browser_not_paired_T81(string what)
    {
        using var app = new FakeAppStarter(() => throw new InvalidOperationException("the app was started"));
        await using var rig = await RelayRig.KeyedAsync(app, owner: false);

        var answer = await rig.Browser.RequestAsync("open-keypaste", new JsonObject { ["what"] = what }, Token);

        Assert.Null(answer.Message);
        Assert.Equal(0, app.Starts);
    }

    private static Task<Answer> StartAsync(RelayRig rig) => rig.Browser.RequestAsync("open-keypaste", new JsonObject { ["what"] = "start" }, Token);

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_login_saved_by_itself_or_shown_reaches_only_an_owner_that_knows_both(bool knows)
    {
        await using var rig = await RelayRig.KeyedAsync();
        rig.Owner.Features = knows ? [BrowserFeatures.Saves] : [];
        await CheckAsync(rig, Key());
        var asked = rig.Owner.Asked.Count;

        var shown = await rig.Browser.RequestAsync("open-keypaste", new JsonObject { ["what"] = "login", ["url"] = "https://shop.example/", ["uuid"] = _uuid }, Token);
        var save = new JsonObject { ["url"] = "https://shop.example/", ["login"] = "dana", ["password"] = "pw", ["answer"] = "automatic", ["id"] = _pairing, ["key"] = Key() };
        var saved = await rig.Browser.RequestAsync("set-login", save, ExtensionClient.NewNonce(), triggerUnlock: true, Token);
        var heard = rig.Owner.Asked.Skip(asked).ToList();

        Assert.Equal(knows ? null : "6", shown.ErrorCode);
        Assert.Equal(knows, heard.OfType<BrowserShowRequest>().Any(request => request is { What: BrowserShow.Login, Uuid: _uuid }));
        Assert.Equal(knows, heard.OfType<BrowserSaveRequest>().Any(request => request.Write == BrowserWrite.Automatic));
        Assert.Equal(knows, saved.ErrorCode is null);
    }

    [Fact]
    public async Task Open_keypaste_the_owner_refuses_is_answered_with_its_reason()
    {
        await using var rig = await RelayRig.KeyedAsync();
        await CheckAsync(rig, Key());
        rig.Owner.ShowReply = new BrowserReply(BrowserOutcome.Refused, "ask again later");

        var answer = await rig.Browser.RequestAsync("open-keypaste", new JsonObject { ["what"] = "unlock", ["vault"] = "Acme", ["url"] = string.Empty }, Token);

        Assert.Null(answer.Message);
        Assert.Equal("6", answer.ErrorCode);
        Assert.Equal("ask again later", (string?)answer.Reply["error"]);
    }

    [Fact]
    public async Task A_fill_before_a_check_is_answered_with_error_8_and_reaches_no_owner()
    {
        await using var rig = await RelayRig.KeyedAsync();

        var answer = await rig.Browser.RequestAsync("get-logins", new JsonObject { ["url"] = "https://github.com/login", ["id"] = _pairing }, Token);

        Assert.Equal("8", answer.ErrorCode);
        Assert.Empty(rig.Owner.Heard);
    }

    [Fact]
    public async Task A_check_the_owner_does_not_hold_leaves_no_pairing_proven()
    {
        await using var rig = await RelayRig.KeyedAsync();
        await CheckAsync(rig, Key());
        rig.Owner.CheckReply = new BrowserReply(BrowserOutcome.NotPaired, "no pairing of this browser has that id and key");

        var check = await rig.Browser.RequestAsync("test-associate", Pairing(Key()), Token);
        var fill = await rig.Browser.RequestAsync("get-logins", new JsonObject { ["url"] = "https://github.com/login" }, Token);

        Assert.Equal("8", check.ErrorCode);
        Assert.Equal("8", fill.ErrorCode);
        Assert.Equal(2, rig.Owner.Asked.Count);
    }

    [Fact]
    public async Task A_new_key_exchange_leaves_no_pairing_proven()
    {
        await using var rig = await RelayRig.KeyedAsync();
        await CheckAsync(rig, Key());
        await rig.Browser.ChangePublicKeysAsync(Token);

        var fill = await rig.Browser.RequestAsync("get-logins", new JsonObject { ["url"] = "https://github.com/login" }, Token);

        Assert.Equal("8", fill.ErrorCode);
        Assert.Single(rig.Owner.Asked);
    }

    [Fact]
    public async Task Lock_database_has_the_owner_lock_and_is_answered_sealed()
    {
        await using var rig = await RelayRig.KeyedAsync();

        var answer = await rig.Browser.RequestAsync("lock-database", null, Token);

        Assert.NotNull(answer.Message);
        Assert.Equal(new BrowserLockRequest { Vault = rig.VaultPath, Session = "session-one" }, Assert.Single(rig.Owner.Asked));
    }

    [Fact]
    public async Task The_owner_locking_is_told_as_database_locked_and_the_first_answer_after_its_unlock_brings_database_unlocked()
    {
        await using var rig = await RelayRig.KeyedAsync();
        Assert.Equal("2", (await rig.Browser.RequestAsync("get-databasehash", null, Token)).ErrorCode);

        await rig.Owner.StopAsync();

        Assert.Equal("database-locked", await rig.Browser.ReceiveSignalAsync(Token).WaitAsync(_wait, Token));
        Assert.Equal("1", (await rig.Browser.RequestAsync("get-databasehash", null, Token)).ErrorCode);

        rig.Owner.Listen();

        Assert.Equal("2", (await rig.Browser.RequestAsync("get-databasehash", null, Token)).ErrorCode);
        Assert.Equal(new[] { "database-locked", "database-unlocked" }, rig.Browser.Signals);
        Assert.Equal("2", (await rig.Browser.RequestAsync("get-databasehash", null, Token)).ErrorCode);
        Assert.Equal(2, rig.Browser.Signals.Count);
    }

    [Fact]
    public async Task Closing_standard_input_ends_the_relay()
    {
        await using var rig = await RelayRig.KeyedAsync();

        rig.CloseInput();

        Assert.Equal(0, await rig.Running.WaitAsync(_wait, Token));
    }

    /// <summary>
    /// The extension asks only for what keypaste decides, so each pairing and check names the features the owner said it decides
    /// that this relay forwards, and none from an owner before them.
    /// </summary>
    [Fact]
    public async Task The_features_the_owner_decides_come_with_each_pairing_and_check_and_an_older_owner_s_none()
    {
        await using var olderRig = await RelayRig.KeyedAsync();
        var older = await CheckAsync(olderRig, Key());
        await using var rig = await RelayRig.KeyedAsync();
        rig.Owner.Features = [BrowserFeatures.Fill, "a feature this relay does not know", BrowserFeatures.Frames];

        var check = await CheckAsync(rig, Key());
        var paired = await rig.Browser.RequestAsync("associate", new JsonObject { ["key"] = rig.Browser.PublicKey, ["idKey"] = Key() }, Token);

        Assert.Empty(older.Message!["features"]!.AsArray());
        Assert.Equal([BrowserFeatures.Fill, BrowserFeatures.Frames], check.Message!["features"]!.AsArray().Select(feature => (string?)feature));
        Assert.Equal([BrowserFeatures.Fill, BrowserFeatures.Frames], paired.Message!["features"]!.AsArray().Select(feature => (string?)feature));
    }

    /// <summary>
    /// The extension sends its version before it knows what keypaste decides, so the check is answered whatever it says: an owner
    /// that does not decide it gets nothing, and one that does gets an empty version for none or one no manifest writes, so it can
    /// tell an extension too old to report from a relay that forwards nothing.
    /// </summary>
    [Theory]
    [InlineData(true, "1.0.3", "1.0.3")]
    [InlineData(false, "1.0.3", null)]
    [InlineData(true, "1.0.3; a note", "")]
    [InlineData(true, "", "")]
    [InlineData(true, null, "")]
    [InlineData(false, null, null)]
    public async Task A_check_names_the_extension_s_version_only_to_an_owner_that_decides_it(bool decided, string? version, string? forwarded)
    {
        await using var rig = await RelayRig.KeyedAsync();
        rig.Owner.Features = decided ? BrowserFeatures.All : [BrowserFeatures.Fill];
        var key = Key();
        var fields = Pairing(key);

        if (version is not null)
        {
            fields["version"] = version;
        }

        var check = await rig.Browser.RequestAsync("test-associate", fields, Token);

        Assert.NotNull(check.Message);
        Assert.Equal(
            new BrowserCheckRequest(_pairing, key) { ExtensionVersion = forwarded, Vault = rig.VaultPath, Session = "session-one" },
            Assert.IsType<BrowserCheckRequest>(rig.Owner.Asked[^1]));
    }

    [Theory]
    [InlineData(true, true, "true")]
    [InlineData(true, false, null)]
    [InlineData(false, true, null)]
    public async Task A_check_s_answer_asks_the_extension_to_check_for_an_update_only_when_the_owner_says_it_is_behind_and_decides_it(bool decided, bool behind, string? told)
    {
        await using var rig = await RelayRig.KeyedAsync();
        rig.Owner.Features = decided ? BrowserFeatures.All : [BrowserFeatures.Fill];
        rig.Owner.CheckReply = new BrowserReply(BrowserOutcome.Done, string.Empty) { CheckForUpdate = behind };

        var check = await CheckAsync(rig, Key());

        Assert.Equal(told, (string?)check.Message!["checkUpdate"]);
    }

    [Fact]
    public async Task A_fill_of_the_parts_a_page_shows_a_continuation_and_a_frame_reach_the_owner_and_where_it_continues_comes_back()
    {
        await using var rig = await RelayRig.KeyedAsync();
        rig.Owner.Features = BrowserFeatures.All;
        rig.Owner.FillReply = new BrowserFillReply(BrowserOutcome.Done, string.Empty)
        {
            Logins = [new BrowserLogin(string.Empty, "4pple", "Apple Account", "0123456789abcdef0123456789abcdef")],
            ContinueSite = "apple.com",
            ContinueSeconds = 120,
        };
        var key = Key();
        await CheckAsync(rig, key);

        await rig.Browser.RequestAsync("get-logins", new JsonObject { ["url"] = "https://idmsa.apple.com/signin", ["topUrl"] = "https://www.icloud.com/", ["askTrust"] = "false" }, Token);
        var password = await rig.Browser.RequestAsync(
            "get-login",
            new JsonObject
            {
                ["url"] = "https://idmsa.apple.com/signin",
                ["topUrl"] = "https://www.icloud.com/",
                ["uuid"] = "0123456789abcdef0123456789abcdef",
                ["fill"] = "password",
                ["continued"] = "true",
            },
            Token);
        var username = await rig.Browser.RequestAsync("get-login", new JsonObject { ["url"] = "https://github.com/login", ["uuid"] = "0123456789abcdef0123456789abcdef", ["fill"] = "username" }, Token);
        var unknown = await rig.Browser.RequestAsync("get-login", new JsonObject { ["url"] = "https://github.com/login", ["uuid"] = "0123456789abcdef0123456789abcdef", ["fill"] = "notes" }, Token);
        var code = await rig.Browser.RequestAsync("get-login", new JsonObject { ["url"] = "https://github.com/login", ["uuid"] = "0123456789abcdef0123456789abcdef", ["fill"] = "totp" }, Token);

        var asked = rig.Owner.Asked;
        Assert.Equal(
            new BrowserListRequest(_pairing, key, "https://idmsa.apple.com/signin") { TopUrl = "https://www.icloud.com/", AsksTrust = false, Vault = rig.VaultPath, Session = "session-one" },
            Assert.IsType<BrowserListRequest>(asked[^3]));
        Assert.Equal(
            new BrowserReleaseRequest(_pairing, key, "https://idmsa.apple.com/signin", "0123456789abcdef0123456789abcdef")
            {
                TopUrl = "https://www.icloud.com/",
                Fill = BrowserFill.Password,
                Continued = true,
                Vault = rig.VaultPath,
                Session = "session-one",
            },
            Assert.IsType<BrowserReleaseRequest>(asked[^2]));
        Assert.Equal((BrowserFill.Username, false), (Assert.IsType<BrowserReleaseRequest>(asked[^1]).Fill, ((BrowserReleaseRequest)asked[^1]).Continued));

        // A one-time code leaves only through get-totp, so a fill naming one is not a fill keypaste knows.
        Assert.Equal(("12", "12"), (unknown.ErrorCode, code.ErrorCode));

        var entry = Assert.Single(password.Message!["entries"]!.AsArray())!.AsObject();
        Assert.Equal(new[] { "login", "name", "password", "uuid" }, entry.Select(member => member.Key).Order(StringComparer.Ordinal));
        Assert.Equal(("apple.com", 120), ((string?)password.Message["continueSite"], (int)password.Message["continueSeconds"]!));
        Assert.NotNull(username.Message);
    }

    [Fact]
    public async Task A_continued_code_in_a_frame_reaches_the_owner_and_where_it_continues_comes_back()
    {
        await using var rig = await RelayRig.KeyedAsync();
        rig.Owner.Features = BrowserFeatures.All;
        rig.Owner.CodeReply = new BrowserCodeReply(BrowserOutcome.Done, string.Empty) { Code = "492039", ContinueSite = "apple.com", ContinueSeconds = 120 };
        var key = Key();
        await CheckAsync(rig, key);

        var answer = await rig.Browser.RequestAsync(
            "get-totp",
            new JsonObject
            {
                ["url"] = "https://idmsa.apple.com/verify",
                ["topUrl"] = "https://www.icloud.com/",
                ["uuid"] = "0123456789abcdef0123456789abcdef",
                ["continued"] = "true",
            },
            Token);

        Assert.Equal(
            new BrowserCodeRequest(_pairing, key, "https://idmsa.apple.com/verify", "0123456789abcdef0123456789abcdef")
            {
                TopUrl = "https://www.icloud.com/",
                Continued = true,
                Vault = rig.VaultPath,
                Session = "session-one",
            },
            Assert.IsType<BrowserCodeRequest>(rig.Owner.Asked[^1]));
        Assert.Equal("492039", (string?)answer.Message!["totp"]);
        Assert.Equal(("apple.com", 120), ((string?)answer.Message["continueSite"], (int)answer.Message["continueSeconds"]!));
    }

    /// <summary>An owner that does not decide them would take a part for the whole login, a continuation for a pick and a frame for its tab, so none reaches it.</summary>
    [Theory]
    [InlineData("get-login", "fill", "username")]
    [InlineData("get-login", "fill", "both")]
    [InlineData("get-login", "continued", "true")]
    [InlineData("get-login", "topUrl", "https://www.icloud.com/")]
    [InlineData("get-logins", "topUrl", "https://www.icloud.com/")]
    [InlineData("get-totp", "continued", "true")]
    [InlineData("get-totp", "topUrl", "https://www.icloud.com/")]
    public async Task What_the_owner_does_not_decide_is_refused_with_error_6_and_reaches_no_owner(string action, string member, string value)
    {
        await using var rig = await RelayRig.KeyedAsync();
        await CheckAsync(rig, Key());
        var asked = rig.Owner.Asked.Count;

        var answer = await rig.Browser.RequestAsync(action, new JsonObject { ["url"] = "https://idmsa.apple.com/signin", ["uuid"] = "0123456789abcdef0123456789abcdef", [member] = value }, Token);

        Assert.Equal("6", answer.ErrorCode);
        Assert.Equal(asked, rig.Owner.Asked.Count);
    }

    [Theory]
    [InlineData("get-login", "true", null, null, true, null)]
    [InlineData("get-login", "true", "username", null, true, null)]
    [InlineData("get-login", "true", "password", null, true, "6")]
    [InlineData("get-login", "true", "username", "true", true, "6")]
    [InlineData("get-login", "false", null, null, true, "6")]
    [InlineData("get-login", "true", null, null, false, "6")]
    [InlineData("get-logins", "true", null, null, true, "6")]
    [InlineData("get-totp", "true", null, null, true, "6")]
    [InlineData("has-code", "true", null, null, true, "6")]
    public async Task That_a_page_asks_for_an_email_reaches_the_owner_only_with_the_pick_of_one_login(string action, string value, string? fill, string? continued, bool decides, string? error)
    {
        await using var rig = await RelayRig.KeyedAsync();
        rig.Owner.Features = decides ? BrowserFeatures.All : [.. BrowserFeatures.All.Where(feature => feature != BrowserFeatures.FillEmail)];
        rig.Owner.FillReply = new BrowserFillReply(BrowserOutcome.Done, string.Empty) { Logins = [new BrowserLogin("dana@mail.example", "s3cret", "Shop", "0123456789abcdef0123456789abcdef")] };
        await CheckAsync(rig, Key());
        var asked = rig.Owner.Asked.Count;
        var fields = new JsonObject { ["url"] = "https://shop.example/", ["uuid"] = "0123456789abcdef0123456789abcdef", ["emailOnly"] = value };

        foreach (var (member, given) in new[] { ("fill", fill), ("continued", continued) })
        {
            if (given is not null)
            {
                fields[member] = given;
            }
        }

        var answer = await rig.Browser.RequestAsync(action, fields, Token);

        Assert.Equal(error, answer.ErrorCode);
        Assert.Equal(error is null ? asked + 1 : asked, rig.Owner.Asked.Count);

        if (error is null)
        {
            Assert.True(Assert.IsType<BrowserReleaseRequest>(rig.Owner.Asked[^1]).EmailOnly);
            Assert.Equal("dana@mail.example", (string?)answer.Message!["entries"]![0]!["login"]);
        }
    }

    [Fact]
    public async Task A_write_that_names_a_frame_is_refused_even_where_the_owner_decides_frames()
    {
        await using var rig = await RelayRig.KeyedAsync();
        rig.Owner.Features = BrowserFeatures.All;
        await CheckAsync(rig, Key());
        var asked = rig.Owner.Asked.Count;

        var answer = await rig.Browser.RequestAsync("generate-password", new JsonObject { ["url"] = "https://login.sso.example/frame", ["topUrl"] = "https://www.shop.example/" }, Token);

        Assert.Equal("6", answer.ErrorCode);
        Assert.Equal(asked, rig.Owner.Asked.Count);
    }

    private static async Task<Answer> CheckAsync(RelayRig rig, string key)
    {
        var check = await rig.Browser.RequestAsync("test-associate", Pairing(key), Token);
        Assert.NotNull(check.Message);
        return check;
    }

    private static JsonObject Pairing(string key) => new() { ["id"] = _pairing, ["key"] = key };

    /// <summary>
    /// The answer to <paramref name="action"/>, and how much longer the relay took over it than over a request it answers
    /// without trying any owner's pipe, so what a loaded machine adds to every request is not counted as waiting on the pipes.
    /// </summary>
    private static async Task<(Answer Answer, TimeSpan Waited)> TimedAsync(RelayRig rig, string action, JsonObject? fields)
    {
        // A check naming no pairing is refused before any pipe is tried; the faster of two leaves out a pause in either.
        var unwaited = TimeSpan.MaxValue;

        for (var run = 0; run < 2; run++)
        {
            var started = Stopwatch.GetTimestamp();
            var refused = await rig.Browser.RequestAsync("test-associate", null, Token);
            var took = Stopwatch.GetElapsedTime(started);

            Assert.Equal("8", refused.ErrorCode);
            unwaited = took < unwaited ? took : unwaited;
        }

        var asked = Stopwatch.GetTimestamp();
        var answer = await rig.Browser.RequestAsync(action, fields, Token);

        return (answer, Stopwatch.GetElapsedTime(asked) - unwaited);
    }

    /// <summary>The quicker of two measurements: a wait the relay makes is in both, and a pause of the machine's in one.</summary>
    private static async Task<TimeSpan> QuickerOfTwoAsync(Func<Task<TimeSpan>> measure)
    {
        var (first, second) = (await measure(), await measure());
        return first < second ? first : second;
    }

    /// <summary>How many rows the app on <paramref name="endpoint"/> held before one of the test's own, which it holds after every request that reached it first.</summary>
    private static async Task<int> RowsBeforeOursAsync(string endpoint, WaitingToUnlock waiting)
    {
        var (token, refusal) = await LockedAppEndpoint.WaitAsync(endpoint, UnlockWaitKind.Agent, "the test", "a marker", Token);
        Assert.True(token is not null, $"the test's own row was not held: {refusal}");
        var rows = waiting.Waiting;
        waiting.Refuse(token);
        return rows.TakeWhile(row => row.Token != token).Count();
    }

    private static JsonObject Request(string action, string message, string nonce) =>
        new() { ["action"] = action, ["message"] = message, ["nonce"] = nonce, ["clientID"] = ExtensionClient.NewNonce() };

    /// <summary>Whether a request has ended, and with which error, for a failure's message.</summary>
    private static string EndOf(Task<Answer> asking) => asking switch
    {
        { IsCompletedSuccessfully: true } => $"the request had ended with error {asking.Result.ErrorCode ?? "none"}",
        { IsCompleted: true } => $"the request had ended with {asking.Exception?.InnerException?.GetType().Name ?? "a cancellation"}",
        _ => "the request had not ended",
    };

    private static string Key() => Convert.ToBase64String(RandomNumberGenerator.GetBytes(NaclBox.KeyLength));

    /// <summary>
    /// The rig home's pairings file, listing this test's pairing for Chrome under <paramref name="key"/> as a vault's pairing
    /// writes it; only an unlocked vault's seal proves it, which a locked keypaste has none of.
    /// </summary>
    private static BrowserPairings Paired(RelayRig rig, string key)
    {
        var pairings = BrowserPairings.In(rig.Home);
        var pairing = new JsonObject
        {
            ["name"] = _pairing,
            ["identity"] = BrowserIdentity.ChromeWebStore.Caller,
            ["created"] = "2026-12-03T10:00:00Z",
            ["key"] = BrowserPairings.KeyHash(key),
            ["seals"] = new JsonObject(),
        };
        File.WriteAllText(pairings.Path, new JsonObject { ["v"] = 1, ["home"] = new string('a', 32), ["pairings"] = new JsonArray(pairing) }.ToJsonString());
        return pairings;
    }

    /// <summary>
    /// A locked app that hangs up on chosen checks of where the request it holds stands, as one too busy to answer in time does. Each
    /// check goes as the next of its marks says, <c>-</c> unanswered and <c>+</c> answered; every later one is answered.
    /// </summary>
    private sealed class BusyApp : IDisposable
    {
        private readonly RelayRig _rig;
        private readonly string _key = Key();
        private readonly TaskCompletionSource _held = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly ConcurrentQueue<char> _checks = new();
        private readonly BrowserUnlockEndpoint _endpoint;

        internal BusyApp(RelayRig rig, string checks)
        {
            _rig = rig;
            Unlocks = new BrowserUnlocks(Paired(rig, _key), new WaitingToUnlock(TimeProvider.System), TimeProvider.System, EveryVaultLocked);
            _endpoint = BrowserUnlockEndpoint.Listen(rig.UnlockName, rig.Identity, Unlocks, _ => Held(checks), _ => { });
        }

        internal BrowserUnlocks Unlocks { get; }

        /// <summary>How many of the chosen checks have not come yet.</summary>
        internal int Left => _checks.Count;

        /// <summary>Sends a request and returns once the app holds it, with the answer still to come.</summary>
        internal async Task<Task<Answer>> HoldAsync()
        {
            var asking = _rig.Browser.RequestAsync("get-logins", new JsonObject { ["url"] = "https://github.com/login", ["id"] = _pairing, ["key"] = _key }, ExtensionClient.NewNonce(), triggerUnlock: true, Token);
            await _held.Task.WaitAsync(_wait, Token);
            return asking;
        }

        public void Dispose() => _endpoint.Dispose();

        // Before the app's reply, so no check comes first.
        private void Held(string checks)
        {
            foreach (var check in checks)
            {
                _checks.Enqueue(check);
            }

            _held.TrySetResult();
        }

        // Read while a check is answered, where an exchange that fails hangs up without a reply.
        private bool EveryVaultLocked() =>
            _checks.TryDequeue(out var check) && check == '-' ? throw new IOException("left unanswered on purpose") : true;
    }

    /// <summary>The system's clock, counting the timers made on it: the app's endpoint bounds each connection it answers with one.</summary>
    private sealed class CountingClock : TimeProvider
    {
        private int _timers;

        internal int Timers => Volatile.Read(ref _timers);

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            Interlocked.Increment(ref _timers);
            return System.CreateTimer(callback, state, dueTime, period);
        }
    }
}
