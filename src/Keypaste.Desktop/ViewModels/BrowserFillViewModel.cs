using Keypaste.Core.Browser;
using Keypaste.Core.Ownership;
using Keypaste.Desktop.Globalization;
using Keypaste.Desktop.Resources;
using Keypaste.Desktop.Session;

namespace Keypaste.Desktop.ViewModels;

/// <summary>A browser's pairing as Settings lists it.</summary>
/// <param name="name">The pairing's name, as the extension lists it.</param>
/// <param name="browser">The build that paired.</param>
/// <param name="used">When it was last proven here.</param>
/// <param name="extension">What its last check here said of the extension's version, or empty when it has not been checked since keypaste started.</param>
/// <param name="note">What the row's tooltip adds of the extension's version, or empty.</param>
/// <param name="canUpdate">Whether its extension is older than keypaste expects.</param>
internal sealed partial class PairingItem(string name, BrowserIdentity browser, string used, string extension, string note, bool canUpdate) : ObservableObject
{
    internal string Name { get; } = name;

    internal BrowserIdentity Browser { get; } = browser;

    /// <summary>The build that paired, with its extension ID.</summary>
    internal string Identity { get; } = browser.Described;

    /// <summary>The build, and what the summary leaves out of its version so the last use stays whole: shown on pointing at the row.</summary>
    internal string Tip { get; } = note.Length == 0 ? browser.Described : $"{browser.Described}\n{note}";

    /// <summary>The browser, its extension's version and its last use: Chrome · extension 1.0.3 · last used 2026-11-17 14:02.</summary>
    internal string Summary { get; } = extension.Length == 0 ? $"{browser.Browser} · {used}" : $"{browser.Browser} · {extension} · {used}";

    /// <summary>Whether Update… shows: its extension is older than keypaste expects.</summary>
    internal bool CanUpdate { get; } = canUpdate;

    [ObservableProperty]
    internal partial bool IsConfirmingRemove { get; set; }
}

/// <summary>A sign-in frame of another site the person trusted, as Settings lists it.</summary>
/// <param name="trust">What this computer records.</param>
internal sealed partial class FrameTrustItem(FrameTrust trust) : ObservableObject
{
    internal FrameTrust Trust { get; } = trust;

    /// <summary>The frame and the page it is trusted on: idmsa.apple.com on www.icloud.com.</summary>
    internal string Name { get; } = $"{trust.Frame} on {trust.Top}";

    /// <summary>The pairing and when it was trusted: Chrome on Mac · trusted 2026-11-25.</summary>
    internal string Summary { get; } = $"{trust.Pairing} · trusted {PersonTime.Date(trust.Created.ToLocalTime())}";

    [ObservableProperty]
    internal partial bool IsConfirmingRemove { get; set; }
}

/// <summary>
/// Settings › Browser fill: how a browser pairs, from keypaste's extension, and the pairings this computer holds for the vaults
/// open here, each with its last use and Remove, and the sign-in frames of other sites the person trusted, each with Remove.
/// </summary>
/// <remarks>
/// Nothing here starts a pairing: pressing Connect in the extension brings keypaste's confirmation. A pairing made or removed
/// anywhere reads the list again.
/// </remarks>
internal sealed partial class BrowserFillViewModel : ObservableObject, IDisposable
{
    private readonly AppAuthority _authority;
    private readonly Action<Action> _post;

    /// <param name="authority">The app's authority, which pairs browsers for each unlock.</param>
    /// <param name="post">Runs an action on the UI thread, or null to run it where a pairing lands.</param>
    internal BrowserFillViewModel(AppAuthority authority, Action<Action>? post = null)
    {
        ArgumentNullException.ThrowIfNull(authority);

        _authority = authority;
        _post = post ?? (run => run());

        AskRemoveCommand = new RelayCommand<PairingItem>(row => SetConfirming(row, true), row => row is not null);
        CancelRemoveCommand = new RelayCommand<PairingItem>(row => SetConfirming(row, false), row => row is not null);
        RemoveCommand = new RelayCommand<PairingItem>(Remove, row => row is not null);
        AskRemoveFrameCommand = new RelayCommand<FrameTrustItem>(row => SetConfirming(row, true), row => row is not null);
        CancelRemoveFrameCommand = new RelayCommand<FrameTrustItem>(row => SetConfirming(row, false), row => row is not null);
        RemoveFrameCommand = new RelayCommand<FrameTrustItem>(RemoveFrame, row => row is not null);
        UpdateCommand = new RelayCommand<PairingItem>(row => Message = row is null ? Message : ByHand(row), row => row?.CanUpdate == true);

        Rows = Read();
        Frames = ReadFrames();
        _authority.PairingsChanged += OnPairingsChanged;
    }

    /// <summary>Asks in the row before removing its pairing.</summary>
    internal RelayCommand<PairingItem> AskRemoveCommand { get; }

    internal RelayCommand<PairingItem> CancelRemoveCommand { get; }

    /// <summary>Removes one pairing, having been confirmed, so the browser holding it is refused from its next check.</summary>
    internal RelayCommand<PairingItem> RemoveCommand { get; }

    /// <summary>Says how to have the pairing's browser update its extension now; the extension already asks its store whenever keypaste says it is behind.</summary>
    internal RelayCommand<PairingItem> UpdateCommand { get; }

    /// <summary>The pairings this computer holds for the vaults open here, by name.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasRows), nameof(HasNoRows))]
    internal partial IReadOnlyList<PairingItem> Rows { get; private set; } = [];

    /// <summary>Asks in the row before removing its trust.</summary>
    internal RelayCommand<FrameTrustItem> AskRemoveFrameCommand { get; }

    internal RelayCommand<FrameTrustItem> CancelRemoveFrameCommand { get; }

    /// <summary>Removes the person's trust of one sign-in frame, having been confirmed, so keypaste asks before it lists logins there again.</summary>
    internal RelayCommand<FrameTrustItem> RemoveFrameCommand { get; }

    /// <summary>The sign-in frames of other sites the person trusted, by pairing, page and frame.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasFrames))]
    internal partial IReadOnlyList<FrameTrustItem> Frames { get; private set; } = [];

    internal bool HasFrames => Frames.Count > 0;

    internal bool HasRows => Rows.Count > 0;

    internal bool HasNoRows => Rows.Count == 0;

    /// <summary>What the last act here did, or empty.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasMessage))]
    internal partial string Message { get; private set; } = string.Empty;

    internal bool HasMessage => Message.Length > 0;

    public void Dispose() => _authority.PairingsChanged -= OnPairingsChanged;

    private void OnPairingsChanged(object? sender, EventArgs e) => _post(() =>
    {
        Rows = Read();
        Frames = ReadFrames();
    });

    private static void SetConfirming(PairingItem? row, bool confirming)
    {
        if (row is not null)
        {
            row.IsConfirmingRemove = confirming;
        }
    }

    private static void SetConfirming(FrameTrustItem? row, bool confirming)
    {
        if (row is not null)
        {
            row.IsConfirmingRemove = confirming;
        }
    }

    private void RemoveFrame(FrameTrustItem? row)
    {
        if (row is null)
        {
            return;
        }

        var removed = _authority.RemoveFrameTrust(row.Trust);
        Message = removed.Removed
            ? $"keypaste no longer trusts sign-in from {row.Name}. It asks again before listing logins there."
            : $"Sign-in from {row.Name} is still trusted: {removed.Reason?.TrimEnd('.')}. Try again.";
        Frames = ReadFrames();
    }

    private IReadOnlyList<FrameTrustItem> ReadFrames() => [.. _authority.FrameTrusts().Select(trust => new FrameTrustItem(trust))];

    private void Remove(PairingItem? row)
    {
        if (row is null)
        {
            return;
        }

        var removed = _authority.RemovePairing(row.Name);
        Message = removed.Removed
            ? $"Removed the pairing {row.Name}. That browser has to pair again before it can ask for anything."
            : $"The pairing {row.Name} was not removed: {removed.Reason?.TrimEnd('.')}. Try again.";
        Rows = Read();
        Frames = ReadFrames();
    }

    // The store's own check is the browser's: keypaste asks no store itself (docs/network.md), so it names the browser's own way to hurry it.
    // A build from the Chrome Web Store may run in Brave or another Chromium browser, so its steps name Brave's address too.
    private static string ByHand(PairingItem row) =>
        ReferenceEquals(row.Browser, BrowserIdentity.FirefoxAddOns) ? Strings.UpdateFirefoxExtension
        : ReferenceEquals(row.Browser, BrowserIdentity.EdgeAddOns) ? UseText.UpdateExtensionAt("edge://extensions")
        : UseText.UpdateExtensionAt("chrome://extensions (brave://extensions in Brave)");

    private IReadOnlyList<PairingItem> Read() =>
        [.. _authority.Pairings().Select(row => Item(row, row.ExtensionVersion is { } version && ExtensionVersions.IsBehind(version)))];

    private static PairingItem Item(PairingRow row, bool behind)
    {
        var (extension, note) = row.ExtensionVersion switch
        {
            null => (string.Empty, string.Empty),
            "" => (Strings.OldExtension, UseText.ExtensionOlderThan(ExtensionVersions.Shown(ExtensionVersions.FirstReporting))),
            var version => (UseText.Extension(version), string.Empty),
        };

        if (behind)
        {
            note = (note + " " + UseText.KeypasteExpectsExtension(ExtensionVersions.Shown(ExtensionVersions.Expected))).TrimStart();
        }

        return new PairingItem(row.Pairing.Id, row.Pairing.Identity, Used(row), extension, note, behind);
    }

    private static string Used(PairingRow row) => row.LastUsed is { } at
        ? "last used " + PersonTime.Moment(at.ToLocalTime())
        : "paired " + PersonTime.Date(row.Pairing.Created.ToLocalTime());
}
