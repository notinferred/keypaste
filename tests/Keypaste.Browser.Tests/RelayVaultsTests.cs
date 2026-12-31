using System.IO.Pipes;
using System.Security.Cryptography;
using Keypaste.Core.Home;
using Keypaste.Core.Ownership;
using Keypaste.Core.Settings;
using Keypaste.FakeBrowser;
using Keypaste.Messages.Ipc;
using Xunit;

namespace Keypaste.Browser.Tests;

/// <summary>
/// Which owners a relay the browser started reaches, as it finds them in keypaste's home: a browser keeps one relay running
/// while the app opens and closes vaults, so the vaults are found again at each attach rather than once at the start.
/// </summary>
[Trait("Level", "Integration")]
public sealed class RelayVaultsTests : IAsyncDisposable
{
    private const string _chrome = "chrome-extension://kabnajpeogcbndlfgibmhiichfkgpdla/";

    private readonly string _home = Directory.CreateTempSubdirectory("keypaste-relay-vaults-tests-").FullName;
    private readonly AnonymousPipeServerStream _toRelay = new(PipeDirection.Out);
    private readonly AnonymousPipeServerStream _fromRelay = new(PipeDirection.In);
    private readonly CancellationTokenSource _stop = new();
    private readonly List<FakeOwner> _owners = [];
    private AnonymousPipeClientStream? _relayInput;
    private AnonymousPipeClientStream? _relayOutput;
    private Task<int>? _running;
    private ExtensionClient? _browser;

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    /// <summary>
    /// The case found in use: the relay started while another vault was chosen, then the app opened one no list named yet. The
    /// app records it in the account as it opens, and the relay reaches its owner without the browser restarting it.
    /// </summary>
    [Fact]
    public async Task A_vault_the_app_opens_after_the_relay_started_answers_the_browser()
    {
        Assert.Equal(ChooseOutcome.Chosen, ChosenVault.Choose(_home, Vault("previous.kdbx"), onlyIfNone: false));
        var browser = await StartAsync();
        Assert.Equal("1", (await browser.RequestAsync("get-databasehash", null, Token)).ErrorCode);

        var hash = Listen(Vault("opened.kdbx"));
        Assert.True(LocalAccount.Hold(_home, Vault("opened.kdbx")));

        var answer = await browser.RequestAsync("get-databasehash", null, Token);

        Assert.Equal(hash, (string?)answer.Message?["hash"]);
    }

    /// <summary>A vault the app holds unlocked is reached though neither the chosen vault nor the account names it.</summary>
    [Fact]
    public async Task A_vault_the_app_holds_unlocked_answers_the_browser_though_no_list_names_it()
    {
        Assert.Equal(ChooseOutcome.Chosen, ChosenVault.Choose(_home, Vault("chosen.kdbx"), onlyIfNone: false));
        var hash = Listen(Vault("unlocked.kdbx"));
        Assert.True(VaultClaim.TryAcquire(_home, Vault("unlocked.kdbx"), OwnerKind.DesktopApp, out var claim, out var refusal), refusal);

        using (claim)
        {
            var browser = await StartAsync();
            var answer = await browser.RequestAsync("get-databasehash", null, Token);

            Assert.Equal(hash, (string?)answer.Message?["hash"]);
        }
    }

    public async ValueTask DisposeAsync()
    {
        await _stop.CancelAsync();
        _toRelay.Dispose();
        _relayInput?.Dispose();
        _fromRelay.Dispose();
        _relayOutput?.Dispose();

        if (_running is not null)
        {
            try
            {
                await _running.WaitAsync(TimeSpan.FromSeconds(10));
            }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException or OperationCanceledException or TimeoutException)
            {
                // Pulling the pipes away is how a test that left the relay running ends it.
            }
        }

        _browser?.Dispose();

        foreach (var owner in _owners)
        {
            await owner.DisposeAsync();
        }

        _stop.Dispose();
        Directory.Delete(_home, recursive: true);
    }

    private string Vault(string name) => Path.Combine(_home, name);

    /// <summary>An owner answering on the vault's own pipe, unlocked, which tells an attachment the hash this returns.</summary>
    private string Listen(string vault)
    {
        var owner = new FakeOwner(ApproverEndpoint.Resolve(null, null, VaultIdentity.Of(_home, vault).Key)!)
        {
            DatabaseHash = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32)),
        };
        _owners.Add(owner);
        owner.Listen();
        return owner.DatabaseHash;
    }

    /// <summary>Starts the relay as a browser does, with this home and no other setting, and exchanges keys with it.</summary>
    private async Task<ExtensionClient> StartAsync()
    {
        _relayInput = new AnonymousPipeClientStream(PipeDirection.In, _toRelay.ClientSafePipeHandle);
        _relayOutput = new AnonymousPipeClientStream(PipeDirection.Out, _fromRelay.ClientSafePipeHandle);
        var input = _relayInput;

        _running = BrowserEntry.RunAsync(
            [_chrome],
            () => input,
            _relayOutput,
            TextWriter.Null,
            name => name == KeypasteHome.EnvironmentVariable ? _home : null,
            OperatingSystem.IsWindows(),
            _stop.Token);

        _browser = new ExtensionClient(_toRelay, _fromRelay);
        Assert.Equal("true", (string?)(await _browser.ChangePublicKeysAsync(Token))["success"]);
        return _browser;
    }
}
