using Keypaste.Core;
using Keypaste.Core.HardwareKeys;
using Keypaste.Desktop.Clipboard;
using Keypaste.Desktop.Presentation;
using Keypaste.Desktop.Resources;
using Keypaste.Desktop.Session;

namespace Keypaste.Desktop.ViewModels.Generator;

/// <summary>
/// The generator history, from Generate ▾ › History…: every value kept, newest first, each masked with its item, to reveal,
/// copy or delete, and Clear history for all of them.
/// </summary>
/// <remarks>The values stay in the vault's own place for them (THREATS T-71); a row reads its value only when asked.</remarks>
internal sealed partial class GeneratorHistoryViewModel : ObservableObject
{
    private readonly AppVaultSession _session;
    private readonly ClipboardCountdown _clipboard;
    private readonly Action _close;

    internal GeneratorHistoryViewModel(AppVaultSession session, ClipboardCountdown clipboard, Action close)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(clipboard);
        ArgumentNullException.ThrowIfNull(close);

        _session = session;
        _clipboard = clipboard;
        _close = close;
        ClearCommand = session.Changes.Command(() => IsConfirmingClear = true, () => Rows.Count > 0);
        Refresh();
    }

    /// <summary>Keeps a value the generator made in the vault's generator history and saves it, once however often it is asked, even where the vault locks first.</summary>
    /// <returns>What stopped it, or null once kept.</returns>
    /// <param name="session">The vault in view.</param>
    /// <param name="value">The value, copied before this returns, since closing the window clears it.</param>
    /// <param name="itemUuid">The item it was generated for, or null.</param>
    /// <param name="field">The item's custom field it was generated for, or null for its password.</param>
    /// <param name="pairing">The browser pairing whose page it was generated for, or null.</param>
    internal static async Task<KeepFailure?> KeepAsync(AppVaultSession session, SecretField value, string? itemUuid, string? field = null, string? pairing = null)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(value);

        var (vault, isPassphrase) = (session.Identity, value.IsPassphrase);

        if (!value.HasValue)
        {
            return new KeepFailure(UseText.GeneratedNotKept(isPassphrase, why: null), Unsaid: null);
        }

        var ids = value.GeneratedHistoryIds;
        using var copy = value.Copied();
        var kept = await session.WriteThroughLockAsync(Keep, added => added, Lost).ConfigureAwait(true);
        return kept.Outcome switch
        {
            WriteOutcome.Saved or WriteOutcome.NothingToSave => null,
            // The session names one it took itself, once the vault is unlocked again.
            WriteOutcome.Locked => new KeepFailure(Why(kept), Unsaid: null),
            _ => new KeepFailure(Why(kept), Lost(kept)),
        };

        DroppedEdit? Lost(WriteResult<bool> failed) => vault is null ? null : DroppedEdit.Of(vault, isPassphrase ? Strings.GeneratedPassphraseName : Strings.GeneratedValueName) with { Said = Why(failed) };

        string Why(WriteResult<bool> failed) => UseText.GeneratedNotKept(isPassphrase, (failed.Outcome, failed.Refusal) switch
        {
            (WriteOutcome.Locked, HardwareKeyException) => Strings.LockedBeforeTheTouch,
            (WriteOutcome.Locked, VaultChangedOnDiskException) => Strings.ChangedWhenItLocked,
            (WriteOutcome.Locked, { } refused) => refused.Message,
            (WriteOutcome.Locked, null) => Strings.TheVaultLockedFirst,
            _ => failed.Problem("try again"),
        });

        // A form can reopen a value kept already, or still waiting to be, and one whose history was deleted since is kept anew.
        bool Keep(Vault open)
        {
            if (ids is { IsEmpty: false } && open.ReadGeneratorHistory().Any(row => ids.Contains(row.Id, StringComparer.Ordinal) && row.ItemUuid == itemUuid && row.Field == field))
            {
                return false;
            }

            var id = pairing is null ? open.KeepGenerated(copy, itemUuid, field) : open.KeepGeneratedForBrowser(copy, pairing);
            ids?.Enqueue(id);
            return true;
        }
    }

    /// <summary>One item's kept values, newest first.</summary>
    internal static IReadOnlyList<GeneratedValue> For(Vault? vault, string itemUuid) =>
        vault is null ? [] : [.. vault.ReadGeneratorHistory().Where(kept => string.Equals(kept.ItemUuid, itemUuid, StringComparison.OrdinalIgnoreCase))];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsEmpty), nameof(CanClear), nameof(ClearQuestion))]
    [NotifyCanExecuteChangedFor(nameof(ClearCommand))]
    internal partial IReadOnlyList<GeneratedPasswordRow> Rows { get; private set; } = [];

    internal bool IsEmpty => Rows.Count == 0;

    /// <summary>Whether Clear history is asking before it deletes everything.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanClear), nameof(CancelKeyCommand))]
    internal partial bool IsConfirmingClear { get; private set; }

    internal IRelayCommand CancelKeyCommand => IsConfirmingClear ? CancelClearCommand : CloseCommand;

    /// <summary>Whether Clear history is offered: there is something to clear and it isn't asking already.</summary>
    internal bool CanClear => Rows.Count > 0 && !IsConfirmingClear;

    /// <summary>What Clear history asks before it deletes every kept value.</summary>
    internal string ClearQuestion => UseText.DeleteAllGenerated(Rows.Count);

    [ObservableProperty]
    internal partial string? Problem { get; private set; }

    private void Refresh()
    {
        using var read = _session.Read();

        if (read.Vault is not { } vault)
        {
            Rows = [];
            return;
        }

        var titles = vault.ReadEntries().Where(entry => entry.Uuid is not null).GroupBy(entry => entry.Uuid!, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(group => group.Key, group => group.First().Title, StringComparer.OrdinalIgnoreCase);
        var now = _session.Clock.GetLocalNow();
        Rows = [.. vault.ReadGeneratorHistory().Select(kept => new GeneratedPasswordRow(
            _session,
            _clipboard,
            kept,
            kept.ItemUuid is { } uuid && titles.TryGetValue(uuid, out var title) ? title : Strings.GeneratedValueName,
            forget: ForgetAsync) { Now = now })];
    }

    private async Task ForgetAsync(GeneratedPasswordRow row)
    {
        var id = row.Id;
        Problem = (await _session.WriteAsync(vault => vault.ForgetGenerated(id), forgotten => forgotten).ConfigureAwait(true)).Problem("delete it again");
        Refresh();
    }

    internal RelayCommand ClearCommand { get; }

    [RelayCommand]
    private async Task ConfirmClearAsync()
    {
        IsConfirmingClear = false;
        Problem = (await _session.WriteAsync(vault => vault.ClearGeneratorHistory(), count => count > 0).ConfigureAwait(true)).Problem("clear it again");
        Refresh();
    }

    [RelayCommand]
    private void CancelClear() => IsConfirmingClear = false;

    [RelayCommand]
    private void Close() => _close();
}
