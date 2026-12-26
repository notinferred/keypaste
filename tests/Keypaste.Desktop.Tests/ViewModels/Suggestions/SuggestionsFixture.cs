using System.Security.Cryptography;
using Keypaste.Core;
using Keypaste.Core.Agents;
using Keypaste.Core.Browser;
using Keypaste.Core.Home;
using Keypaste.Core.Ownership;
using Keypaste.Core.Tests;
using Keypaste.Desktop.Preferences;
using Keypaste.Desktop.Session;
using Keypaste.Desktop.Tests.Clipboard;
using Keypaste.Desktop.Tests.Rendering;
using Keypaste.Desktop.Tests.Session;
using Keypaste.Desktop.Tests.ViewModels.Agents;
using Keypaste.Desktop.ViewModels.Shell;
using Keypaste.Desktop.ViewModels.Suggestions;
using Xunit;

namespace Keypaste.Desktop.Tests.ViewModels.Suggestions;

/// <summary>An unlocked vault on a computer where all five things Suggestions offers can still be set up: a fingerprint, a browser, an AI tool, an almost empty vault and keys in its notes.</summary>
internal sealed class SuggestionsFixture : IDisposable
{
    internal static readonly string Key = "ghp_" + string.Concat(Enumerable.Repeat("kp2c", 9));

    private readonly TempVault _vault = new();
    private readonly TempBrowserHosts _browsers = new();
    private readonly OwnerPairings _pairings;
    private readonly Action<Action>? _post;

    /// <param name="notes">How many items hold a key in their notes.</param>
    /// <param name="others">How many more items the vault holds than those and the one every test vault has.</param>
    /// <param name="keys">What unlocks quickly, Touch ID unless a test says otherwise.</param>
    /// <param name="browser">Whether a browser keypaste's extension runs in is installed.</param>
    /// <param name="post">Runs what a look found, on the UI thread where a test has one.</param>
    internal SuggestionsFixture(int notes = 3, int others = 0, FakeQuickUnlockKeys? keys = null, bool browser = true, Action<Action>? post = null)
    {
        _post = post;

        if (browser)
        {
            _browsers.Profile(HostBrowser.Chrome, withExtension: false);
        }

        using (var vault = ClaimedVault.Open(_vault.Path_, TempVault.Password))
        {
            for (var index = 0; index < notes; index++)
            {
                vault.AddEntry(new VaultEntry { Title = $"noted {index}", Password = $"noted-{index}-7Kq2Vx9mZ4", Notes = Key });
            }

            for (var index = 0; index < others; index++)
            {
                vault.AddEntry(new VaultEntry { Title = $"other {index}", Password = $"other-{index}-7Kq2Vx9mZ4" });
            }

            vault.Save();
        }

        Keys = keys ?? new FakeQuickUnlockKeys("Touch ID");
        Computer = new FakeTools(Path.Combine(_vault.Home, "computer")).ClaudeCode(connected: false);
        _pairings = new OwnerPairings(BrowserPairings.In(_vault.Home), () => Authority?.Session.Unlocked is { } open ? [Pairing(open)] : []);
#pragma warning disable CA2000 // The authority owns the session and disposes it.
        Authority = new AppAuthority(new AppVaultSession(CheapKeyDerivation.Policy, new ManualClock(AppClock.Start), home: _vault.Home, quickUnlock: Keys), null, () => new NobodyToAsk(), pairings: _pairings);
#pragma warning restore CA2000
        Unlock();
        Shell = Compose();
    }

    internal string Home => _vault.Home;

    internal FakeQuickUnlockKeys Keys { get; }

    internal FakeTools Computer { get; }

    internal AppAuthority Authority { get; }

    internal AppVaultSession Session => Authority.Session;

    internal ShellViewModel Shell { get; private set; }

    /// <summary>What <c>app.toml</c> says of hidden lines.</summary>
    internal IReadOnlyList<string> Hidden => new DesktopPreferences(Home).Current.HiddenSuggestions;

    internal string Settings => KeypasteHome.SettingsPath(Home);

    internal IReadOnlyList<SetUpKind> Kinds => [.. Shell.Suggestions.Rows.Select(row => row.Suggestion.Kind)];

    internal SuggestionRow Row(SetUpKind kind) => Shell.Suggestions.Rows.Single(row => row.Suggestion.Kind == kind);

    /// <summary>A shell as the app composes it, with its first look finished.</summary>
    /// <param name="hidden">What the person hid in this run, or null for keypaste opened again.</param>
    /// <param name="vaults">The open vaults, where a test has more than this one.</param>
    internal ShellViewModel Compose(HiddenSuggestions? hidden = null, OpenVaults? vaults = null)
    {
        Shell?.Dispose();
        var preferences = new DesktopPreferences(Home);
        Shell = new ShellViewModel(Session, Home, Authority, clipboard: new FakeClipboard(), clock: new ManualClock(AppClock.Start), post: _post, preferences: preferences, picker: new FakeVaultFilePicker())
        {
            BrowserHosts = _browsers.Setup,
            Vaults = vaults,
            Tools = () => Computer.Connector(),
            HiddenSuggestions = hidden ?? new HiddenSuggestions(preferences),
        };
        return Shell;
    }

    /// <summary>Looks, and waits for the check of the notes too.</summary>
    internal async Task LookAsync()
    {
        await Shell.Recommendations.Checking;
        Shell.LookForSuggestions();
        await Shell.LookingForSuggestions;

        if (_post is not null)
        {
            WindowInput.Drain();
        }
    }

    internal void Unlock()
    {
        using var master = TempVault.Secret(TempVault.Password);
        Assert.Equal(UnlockOutcome.Opened, Session.TryUnlock(_vault.Path_, master.Value));
    }

    /// <summary>Connects a tool in the vault alone, or ends that, and leaves the tool's own settings as they are.</summary>
    internal void ConnectInVault(string tool, bool connected = true) =>
        Assert.True(Authority.ChangeRules(tool, rules => connected ? rules.Connecting(tool) : rules.Disconnecting(tool)).Changed);

    internal void Pair()
    {
        Assert.True(_pairings.File.TryAdd([Pairing(Session.Unlocked!)], "work laptop", BrowserIdentity.ChromeWebStore, Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)), AppClock.Start, out var problem), problem);
        _pairings.Change();
    }

    private static PairingVault Pairing(Vault vault) => new(vault, edit =>
    {
        edit(vault);
        return AgentSave.Saved;
    });

    public void Dispose()
    {
        Shell.Dispose();
        Authority.Dispose();
        _browsers.Dispose();
        _vault.Dispose();
    }
}
