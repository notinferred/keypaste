using Keypaste.Core.Browser;
using Keypaste.Core.Ownership;
using Keypaste.Desktop.Globalization;
using Keypaste.Desktop.Resources;
using Keypaste.Desktop.Session;
using Keypaste.Desktop.ViewModels.Shell;

namespace Keypaste.Desktop.ViewModels.Settings;

/// <summary>
/// Settings › Browser: how a browser pairs, from keypaste's extension, and the pairings this computer holds for the vaults
/// open here, each with its last use and Remove, the sign-in frames of other sites the person trusted, each with Remove, and
/// the sites where keypaste never offers to save, each with the day it was chosen and Remove.
/// </summary>
/// <remarks>
/// Nothing here starts a pairing: pressing Connect in the extension brings keypaste's confirmation. A pairing made or removed
/// anywhere, or a site a browser adds, reads the lists again.
/// </remarks>
internal sealed partial class BrowserFillViewModel : ObservableObject, IDisposable
{
    private readonly AppAuthority _authority;
    private readonly Action<Action> _post;
    private readonly TimeProvider _clock;

    /// <param name="authority">The app's authority, which pairs browsers for each unlock.</param>
    /// <param name="post">Runs an action on the UI thread, or null to run it where a pairing lands.</param>
    /// <param name="clock">What a last use is measured from, or null for the system's.</param>
    internal BrowserFillViewModel(AppAuthority authority, Action<Action>? post = null, TimeProvider? clock = null)
    {
        ArgumentNullException.ThrowIfNull(authority);

        _authority = authority;
        _post = post ?? (run => run());
        _clock = clock ?? TimeProvider.System;

        AskRemoveCommand = new RelayCommand<PairingItem>(row => SetConfirming(row, true), row => row is not null);
        CancelRemoveCommand = new RelayCommand<PairingItem>(row => SetConfirming(row, false), row => row is not null);
        RemoveCommand = new RelayCommand<PairingItem>(Remove, row => row is not null);
        AskRemoveFrameCommand = new RelayCommand<FrameTrustItem>(row => SetConfirming(row, true), row => row is not null);
        CancelRemoveFrameCommand = new RelayCommand<FrameTrustItem>(row => SetConfirming(row, false), row => row is not null);
        RemoveFrameCommand = new RelayCommand<FrameTrustItem>(RemoveFrame, row => row is not null);
        UpdateCommand = new RelayCommand<PairingItem>(row => Message = row is null ? Message : ByHand(row), row => row?.CanUpdate == true);

        RemoveNeverSaveCommand = new RelayCommand<NeverSaveItem>(RemoveNeverSave, row => row is not null);

        Rows = Read();
        Frames = ReadFrames();
        NeverSave = ReadNeverSave();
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

    /// <summary>Takes a site off the never-save list, unasked: it deletes no login and only lets keypaste offer again.</summary>
    internal RelayCommand<NeverSaveItem> RemoveNeverSaveCommand { get; }

    /// <summary>The sites where keypaste never offers to save, the last added first; null when the list can't be read.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasNeverSave), nameof(IsNeverSaveUnreadable), nameof(ShowsNeverSave))]
    internal partial IReadOnlyList<NeverSaveItem>? NeverSave { get; private set; } = [];

    internal bool HasNeverSave => NeverSave is { Count: > 0 };

    internal bool IsNeverSaveUnreadable => NeverSave is null;

    /// <summary>Whether the section shows: an empty list has none.</summary>
    internal bool ShowsNeverSave => NeverSave is not { Count: 0 };

    internal bool HasFrames => Frames.Count > 0;

    internal bool HasRows => Rows.Count > 0;

    internal bool HasNoRows => Rows.Count == 0;

    /// <summary>How to update a paired browser's extension by hand, once Update is pressed, or empty.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasMessage))]
    internal partial string Message { get; private set; } = string.Empty;

    internal bool HasMessage => Message.Length > 0;

    /// <summary>Where what a removal came to is said: the window's floating notice.</summary>
    internal Action<string, ToastTone>? Toast { get; init; }

    public void Dispose() => _authority.PairingsChanged -= OnPairingsChanged;

    private void OnPairingsChanged(object? sender, EventArgs e) => _post(() =>
    {
        Rows = Read();
        Frames = ReadFrames();
        NeverSave = ReadNeverSave();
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
        Toast?.Invoke(
            removed.Removed
                ? $"keypaste no longer allows sign-in from {row.Name}. It asks again before listing logins there."
                : $"Sign-in from {row.Name} is still allowed: {removed.Reason?.TrimEnd('.')}. Try again.",
            removed.Removed ? ToastTone.Success : ToastTone.Warning);
        Frames = ReadFrames();
    }

    private void RemoveNeverSave(NeverSaveItem? row)
    {
        if (row is null)
        {
            return;
        }

        var removed = _authority.AllowSaving(row.Site);
        Toast?.Invoke(removed.Removed ? UseText.OffersToSaveOn(row.Site) : UseText.CouldNotOfferToSaveOn(row.Site), removed.Removed ? ToastTone.Success : ToastTone.Warning);
        NeverSave = ReadNeverSave();
    }

    private IReadOnlyList<NeverSaveItem>? ReadNeverSave() =>
        _authority.NeverSaveSites() is { } list ? [.. list.Sites.Select(listed => new NeverSaveItem(listed, _clock.GetUtcNow()))] : null;

    private IReadOnlyList<FrameTrustItem> ReadFrames() => [.. _authority.FrameTrusts().Select(trust => new FrameTrustItem(trust))];

    private void Remove(PairingItem? row)
    {
        if (row is null)
        {
            return;
        }

        var removed = _authority.RemovePairing(row.Name);
        Toast?.Invoke(
            removed.Removed
                ? $"Removed the pairing {row.Name}. That browser has to pair again before it can ask for anything."
                : $"The pairing {row.Name} was not removed: {removed.Reason?.TrimEnd('.')}. Try again.",
            removed.Removed ? ToastTone.Success : ToastTone.Warning);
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

    private PairingItem Item(PairingRow row, bool behind)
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

        return new PairingItem(row.Pairing.Id, row.Pairing.Identity, Used(row), extension, note, behind) { Seen = Seen(row) };
    }

    private string Used(PairingRow row) => row.LastUsed is { } at
        ? UseText.UsedAgo(at, _clock.GetUtcNow())
        : "paired " + PersonTime.Date(row.Pairing.Created.ToLocalTime());

    // The row rounds a last use to a day, so its tooltip keeps the moment.
    private static string Seen(PairingRow row) => row.LastUsed is { } at ? "last used " + PersonTime.Moment(at.ToLocalTime()) : string.Empty;
}
