using System.Globalization;
using System.Security.Cryptography;
using Keypaste.Core.Audit;
using Keypaste.Core.Home;
using Keypaste.Desktop.Clipboard;
using Keypaste.Desktop.Resources;

namespace Keypaste.Desktop.ViewModels;

/// <summary>Which records the activity log holds: whose, under Everyone's menu, or the refusals alone, under All events'.</summary>
internal enum LogFilter
{
    All,

    /// <summary>What agents and tokens asked for, and what came of it, approvals included; never the person's browser.</summary>
    Agents,

    /// <summary>What the person's paired browser asked for through keypaste's extension: pairings, fills and lookups.</summary>
    Browser,

    /// <summary>What the person did themselves: in their browser, shares, revoked links, bundles.</summary>
    You,

    /// <summary>Every refusal, whoever or whatever refused.</summary>
    Denied,
}

/// <summary>
/// One choice in one of the log's three menus: a whose or the refusals, by <see cref="Filter"/>, or an item, by <see cref="Item"/>; the menu's
/// words for it, the words the status states it in, so a filtered log never reads as the whole log, and whether it is the one chosen.
/// </summary>
internal sealed partial class LogChoice(LogFilter filter, string? item, string label, string words, Action<LogChoice> choose) : ObservableObject
{
    internal LogFilter Filter => filter;

    internal string? Item => item;

    internal string Label => label;

    internal string Words => words;

    [ObservableProperty]
    internal partial bool IsChosen { get; set; }

    [RelayCommand]
    private void Choose() => choose(this);

    public override string ToString() => label;
}

/// <summary>
/// The activity log (DESIGN 211): the audit log as one sentence a row, newest first, narrowed by three menus, with the chain's verdict on request.
/// </summary>
/// <remarks>
/// <para>
/// <b>It needs no unlocked vault.</b> The audit log is machine state, plaintext by design, and <c>keypaste log</c>
/// reads it without a master password. The unlocked vault's audit key, when it is given one, also checks the lines and
/// checkpoints it signed, and the line it saw at its last save, as <c>keypaste log verify --checkpoints</c> does.
/// </para>
/// <para>
/// <b>The records are the core's.</b> <see cref="AuditHistory"/> reads them through <see cref="AuditReader"/> and
/// checks the chain with <see cref="AuditChainVerifier"/>, as <c>keypaste log</c> does. <see cref="AuditText"/> words
/// the file for a terminal; this screen states the same counts, marks and verdict in a window's layout, and never shows
/// a filtered table without saying how many records it hid.
/// </para>
/// <para>
/// <b>The log has no sort.</b> It runs newest first by each record's full time, a line later in the file first where
/// two times tie; who acted, which item and which events narrow it.
/// </para>
/// <para>
/// <b>The browser's lookups are listed under Your browser alone.</b> A page's list of its logins by name releases no password
/// and comes on every page with a login form, so it would bury what agents asked for. Every other filter hides them, the
/// status counts them while they are hidden, and a lookup the chain cannot vouch for is never hidden.
/// </para>
/// <para>
/// <b>The chain is checked on every load.</b> A row the chain cannot vouch for is marked, or a record somebody
/// inserted would read exactly like one keypaste wrote. The verdict waits to be asked for, and its limits behind Learn more.
/// </para>
/// </remarks>
internal sealed partial class LogViewModel : ObservableObject
{
    /// <summary>What an empty machine is told.</summary>
    internal static string NothingYet => Strings.NothingHasAskedKeypasteForAValueYet;

    private readonly string _path;
    private readonly TimeProvider _clock;
    private readonly ClipboardCountdown? _clipboard;
    private readonly Func<AuditCheckpointKey?>? _checkpointKey;
    private readonly Func<string, Task<string?>>? _cleanupWaitsOn;
    private readonly Func<AuditAnchor?>? _anchor;
    private readonly Action? _acknowledge;
    private readonly Action<Action>? _post;
    private readonly Func<AuditEntry, bool>? _letAskAgain;
    private int _reads;
    private bool _acknowledged;

    private AuditHistory _history = new(AuditReadKind.Missing, string.Empty);
    private IReadOnlyList<LogRow> _all = [];
    private List<LogRow> _rows = [];

    private ChainVerdict? _verdict;
    private string _status = string.Empty;
    private string _message = string.Empty;
    private bool _verdictShown;
    private bool _limitsShown;
    private LogChoice _who;
    private LogChoice _event;
    private LogChoice _item;
    private bool _hidesLookups;

    /// <param name="home">keypaste's home, whose <c>audit.jsonl</c> is read.</param>
    /// <param name="clock">The clock times are shown against.</param>
    /// <param name="clipboard">Where the chain's hash is copied.</param>
    /// <param name="connect">Opens Agents' Connect, the next step from an empty log.</param>
    /// <param name="checkpointKey">Reads the unlocked vault's audit key for each check, or null when there is none.</param>
    /// <param name="anchor">The line the unlocked vault saw at its last save, as it said when it was unlocked, or null.</param>
    /// <param name="acknowledge">Lets the vault's next save keep this log as its anchor after a failed check, or null when nothing answers for the vault.</param>
    /// <param name="post">Runs an action on the screen's thread, so the log is read and checked off it; null reads it on the caller's thread.</param>
    /// <param name="cleanupWaitsOn">
    /// Given the vault that sealed the log, answers with its name when this app's cleanup refuses for want of it unlocked, empty when its
    /// name is not known here, or null when it is unlocked here; the screen shows the answer when it comes.
    /// </param>
    /// <param name="letAskAgain">Ends the denial a refused-unasked line names, answering whether one was held, or null when nothing answers for the vault.</param>
    internal LogViewModel(
        string? home,
        TimeProvider? clock = null,
        ClipboardCountdown? clipboard = null,
        Action? connect = null,
        Func<AuditCheckpointKey?>? checkpointKey = null,
        Func<AuditAnchor?>? anchor = null,
        Action? acknowledge = null,
        Action<Action>? post = null,
        Func<string, Task<string?>>? cleanupWaitsOn = null,
        Func<AuditEntry, bool>? letAskAgain = null)
    {
        ConnectCommand = new RelayCommand(() => connect?.Invoke(), () => connect is not null);
        _path = KeypasteHome.AuditPath(home);
        _clock = clock ?? TimeProvider.System;
        _clipboard = clipboard;
        _checkpointKey = checkpointKey;
        _cleanupWaitsOn = cleanupWaitsOn;
        _anchor = anchor;
        _acknowledge = acknowledge;
        _letAskAgain = letAskAgain;
        _post = post;
        _allItems = new(LogFilter.All, null, Strings.AllItems, string.Empty, choice => Item = choice);
        WhoChoices =
        [
            new(LogFilter.All, null, Strings.Everyone, string.Empty, choice => Who = choice),
            new(LogFilter.Agents, null, Strings.Agents, "agent requests only", choice => Who = choice),
            new(LogFilter.Browser, null, Strings.YourBrowser, "your browser only", choice => Who = choice),
            new(LogFilter.You, null, Strings.You, "your own actions only", choice => Who = choice),
        ];
        EventChoices =
        [
            new(LogFilter.All, null, Strings.AllEvents, string.Empty, choice => Event = choice),
            new(LogFilter.Denied, null, Strings.Denied, "refused calls only", choice => Event = choice),
        ];
        ItemChoices = [_allItems];
        _who = WhoChoices[0];
        _event = EventChoices[0];
        _item = _allItems;
        Mark();

        VerifyCommand = new RelayCommand(() => ShowVerdict(true), () => _verdict is not null);
        HideVerdictCommand = new RelayCommand(() => ShowVerdict(false));
        CopyHashCommand = new RelayCommand(() => _ = CopyHashAsync(), () => _clipboard is not null && _verdict is { HasHash: true });

        Refresh();
    }

    public static string Subtitle => "Every agent request, run and share. Kept on this machine, each line tied to the one before it, so an edit shows.";

    private readonly LogChoice _allItems;

    /// <summary>Everyone's menu: whose records the log shows.</summary>
    internal IReadOnlyList<LogChoice> WhoChoices { get; }

    /// <summary>All events' menu: every record, or the refusals alone.</summary>
    internal IReadOnlyList<LogChoice> EventChoices { get; }

    /// <summary>All items' menu: every item, then each item the log names, by name.</summary>
    [ObservableProperty]
    internal partial IReadOnlyList<LogChoice> ItemChoices { get; private set; } = [];

    /// <summary>Whose records show.</summary>
    internal LogChoice Who
    {
        get => _who;
        set
        {
            if (value is not null && SetProperty(ref _who, value))
            {
                Mark();
                Apply();
            }
        }
    }

    /// <summary>Which events show: all, or the refusals.</summary>
    internal LogChoice Event
    {
        get => _event;
        set
        {
            if (value is not null && SetProperty(ref _event, value))
            {
                Mark();
                Apply();
            }
        }
    }

    /// <summary>Which item's records show, or every item's.</summary>
    internal LogChoice Item
    {
        get => _item;
        set
        {
            if (value is not null && SetProperty(ref _item, value))
            {
                Mark();
                Apply();
            }
        }
    }

    /// <summary>Shows one filter alone, every other menu back at its all: a whose, the refusals, or with All, the whole log.</summary>
    internal void Show(LogFilter filter)
    {
        _who = WhoChoices.SingleOrDefault(option => option.Filter == filter) ?? WhoChoices[0];
        _event = EventChoices.SingleOrDefault(option => option.Filter == filter) ?? EventChoices[0];
        _item = _allItems;
        Mark();
        OnPropertyChanged(nameof(Who));
        OnPropertyChanged(nameof(Event));
        OnPropertyChanged(nameof(Item));
        Apply();
    }

    /// <summary>The line opened to its detail, or null.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(OffersAskAgain))]
    internal partial LogRow? Chosen { get; set; }

    partial void OnChosenChanged(LogRow? value) => AskAgainSaid = string.Empty;

    /// <summary>Whether the chosen line is a request for a value refused unasked because the person denied its name, which Let it ask again ends.</summary>
    internal bool OffersAskAgain =>
        _letAskAgain is not null && AskAgainSaid.Length == 0 && Chosen is { IsRefusedName: true };

    /// <summary>What Let it ask again came to, under the chosen line; empty until it is pressed.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(OffersAskAgain))]
    internal partial string AskAgainSaid { get; private set; } = string.Empty;

    /// <summary>Let it ask again: the requester the chosen line names is asked again for its name, rather than refused until the vault locks.</summary>
    [RelayCommand]
    private void LetAskAgain()
    {
        if (_letAskAgain is not { } letAskAgain || Chosen?.Source is not { } line)
        {
            return;
        }

        AskAgainSaid = letAskAgain(line)
            ? $"keypaste asks you again the next time {line.Field} is requested."
            : "Nothing to let ask again: the vault has locked since, which ended the refusal, or it was already let ask again.";
    }

    /// <summary>The records the filter keeps, newest first.</summary>
    internal IReadOnlyList<LogRow> Rows => _rows;

    internal bool HasRows => _rows.Count > 0;

    /// <summary>Whether the table is drawn at all: the file was read and checked.</summary>
    internal bool HasTable => _history.Kind is AuditReadKind.Intact or AuditReadKind.Broken;

    internal bool FilterEmpty => HasTable && _rows.Count == 0;

    /// <summary>Whether a filter, or hiding the browser's lookups, hides every line, so widening it would show some.</summary>
    internal bool OffersShowAll => FilterEmpty && (Narrowed || _hidesLookups);

    /// <summary>The empty log's button: Show all, or with nothing narrowed, where only hidden lookups remain, Show browser lookups.</summary>
    internal string ShowWholeLogLabel => Narrowed ? Strings.ShowAll : Strings.ShowBrowserLookups;

    /// <summary>Whether a menu narrows the log.</summary>
    private bool Narrowed => _who.Filter != LogFilter.All || _event.Filter != LogFilter.All || _item.Item is not null;

    /// <summary>Widens the log: to everything, or from everything to Your browser, where the lookups it hides are listed.</summary>
    [RelayCommand]
    private void ShowWholeLog() => Show(Narrowed ? LogFilter.All : LogFilter.Browser);

    /// <summary>Whether the history holds and how many entries show of how many the file holds, under which filter; empty with no table.</summary>
    internal string Status => _status;

    /// <summary>Whether the status says the log was edited.</summary>
    internal bool StatusIsEdited => IsBroken;

    /// <summary>The log file, in full: the status line's tooltip.</summary>
    internal string LogPath => _path;

    /// <summary>How many lines of the file are not records, said when there are any.</summary>
    internal string UnreadableNote => _history.Unreadable switch
    {
        0 => string.Empty,
        1 => Strings.OneLineOfThisLogCouldNotBeRead,
        var n => string.Create(CultureInfo.InvariantCulture, $"{n} lines of this log could not be read as records. Check log integrity says why."),
    };

    internal bool HasUnreadableNote => HasTable && _history.Unreadable > 0;

    /// <summary>What the hash chain says about the whole file, or null when the file was not checked.</summary>
    internal ChainVerdict? Verdict => _verdict;

    /// <summary>Whether the verdict has been asked for.</summary>
    internal bool VerdictShown => _verdictShown;

    /// <summary>Whether Learn more has opened the verdict's breaks and limits.</summary>
    internal bool LimitsShown => _limitsShown;

    [RelayCommand]
    private void LearnMore()
    {
        _limitsShown = !_limitsShown;
        OnPropertyChanged(nameof(LimitsShown));
    }

    /// <summary>One calm sentence about the file as a whole, or nothing: no log yet, unreadable, unchecked, or broken.</summary>
    internal string Message => _message;

    internal bool HasMessage => _message.Length > 0;

    /// <summary>Whether no log has been written yet, which the screen draws as its empty state rather than a notice.</summary>
    internal bool IsEmpty => !IsReading && _history.Kind == AuditReadKind.Missing && !AuditText.Fails(_history.Anchor);

    /// <summary>Whether the log's first read off the screen's thread has not come back yet, while the table shows its loading rows.</summary>
    internal bool IsReading => _reads == 0;

    /// <summary>Connect an AI tool…, from an empty log.</summary>
    internal RelayCommand ConnectCommand { get; }

    internal bool OffersConnect => IsEmpty && ConnectCommand.CanExecute(null);

    /// <summary>Whether the message is drawn as a notice above the table.</summary>
    internal bool HasNotice => HasMessage && !IsEmpty;

    /// <summary>Whether the message is the chain being broken, which the screen marks as a warning.</summary>
    internal bool IsBroken => _history.Kind == AuditReadKind.Broken || AuditText.Fails(_history.Anchor);

    /// <summary>Check log integrity: shows the chain's verdict.</summary>
    internal RelayCommand VerifyCommand { get; }

    internal RelayCommand HideVerdictCommand { get; }

    /// <summary>Copies the latest hash, which is not a secret, so it can be kept somewhere else.</summary>
    internal RelayCommand CopyHashCommand { get; }

    /// <summary>Whether the screen offers to keep this log as the vault's anchor: its check failed, and nobody has said so yet.</summary>
    internal bool OffersKeepLog => _acknowledge is not null && !_acknowledged && AuditText.Fails(_history.Anchor) && _history.Kind != AuditReadKind.Broken;

    /// <summary>Keeps this log as the vault's anchor from its next save, as after archiving it or starting a new one.</summary>
    [RelayCommand]
    private void KeepThisLog()
    {
        _acknowledge?.Invoke();
        _acknowledged = true;
        _message = "The vault's next save keeps this log's latest record as its anchor.";
        OnPropertyChanged(nameof(OffersKeepLog));
        OnPropertyChanged(nameof(Message));
    }

    /// <summary>Re-reads the log from disk and re-checks it, off the screen's thread when it was given one; the verdict folds away, because it described the last read.</summary>
    [RelayCommand]
    internal void Refresh()
    {
        var key = _checkpointKey?.Invoke();
        var kept = _anchor?.Invoke();

        if (_post is { } post)
        {
            _ = Task.Run(() =>
            {
                var history = Read(key, kept);
                post(() => Show(history));
            });

            return;
        }

        Show(Read(key, kept));
    }

    private AuditHistory Read(AuditCheckpointKey? key, AuditAnchor? kept)
    {
        try
        {
            return AuditHistory.Read(_path, key, kept);
        }
        finally
        {
            if (key is not null)
            {
                CryptographicOperations.ZeroMemory(key.Key);
            }
        }
    }

    /// <summary>Shows what one read of the log found.</summary>
    private void Show(AuditHistory history)
    {
        _history = history;

        _verdict = _history.Report is { } report ? ChainVerdict.From(report, _clock.LocalTimeZone) : null;
        _verdictShown = false;
        _limitsShown = false;
        _message = _history.Kind switch
        {
            _ when AuditText.Fails(_history.Anchor) && _acknowledged => "The vault's next save keeps this log's latest record as its anchor.",
            _ when AuditText.Fails(_history.Anchor) => AuditText.Kept(_history.Anchor),
            AuditReadKind.Missing => NothingYet,
            AuditReadKind.Unreadable => $"That log couldn't be read: {_history.Error.TrimEnd('.')}. Check the file, then open this screen again.",
            AuditReadKind.Unchecked => "That log couldn't be checked, so nothing from it is shown here. Check the file, then open this screen again.",
            _ => string.Empty,
        };
        var read = ++_reads;
        OnPropertyChanged(nameof(IsReading));

        _all = NewestFirst([.. _history.Entries.Select(entry => LogRow.From(entry, !_history.Unverified.Contains(entry.Line), _clock, _history.Edited.Contains(entry.Line), _history.Unsigned.Contains(entry.Line), _history.AfterUncleanStop.Contains(entry.Line)))]);
        ItemChoices = [_allItems, .. _all.SelectMany(row => row.Items).Distinct(StringComparer.Ordinal).Order(StringComparer.CurrentCulture).Select(item => new LogChoice(LogFilter.All, item, item, $"{item} only", choice => Item = choice))];
        _item = ItemChoices.FirstOrDefault(option => option.Item == _item.Item) ?? _allItems;
        OnPropertyChanged(nameof(Item));
        Mark();

        OnPropertyChanged(nameof(HasTable));
        OnPropertyChanged(nameof(Verdict));
        OnPropertyChanged(nameof(VerdictShown));
        OnPropertyChanged(nameof(Message));
        OnPropertyChanged(nameof(LimitsShown));
        OnPropertyChanged(nameof(IsEmpty));
        OnPropertyChanged(nameof(OffersConnect));
        OnPropertyChanged(nameof(IsBroken));
        OnPropertyChanged(nameof(OffersKeepLog));
        OnPropertyChanged(nameof(StatusIsEdited));
        OnPropertyChanged(nameof(UnreadableNote));
        OnPropertyChanged(nameof(FilterEmpty));
        OnPropertyChanged(nameof(OffersShowAll));
        OnPropertyChanged(nameof(HasUnreadableNote));
        OnPropertyChanged(nameof(HasMessage));
        OnPropertyChanged(nameof(HasNotice));
        VerifyCommand.NotifyCanExecuteChanged();
        CopyHashCommand.NotifyCanExecuteChanged();

        Apply();
        AskWhatCleanupWaitsOn(read);
    }

    /// <summary>The name of the vault among <paramref name="paths"/> that <paramref name="sealedBy"/> names in <paramref name="home"/>, shown as a notice names a file, or empty when none is.</summary>
    /// <remarks>Each path is resolved on disk, which a drive that is offline can hold up, so it is called off the screen's thread.</remarks>
    internal static string SealerName(string home, IEnumerable<string> paths, string sealedBy) =>
        paths.FirstOrDefault(path => VaultIdentity.Of(home, path).Key == sealedBy) is { } sealer
            ? Core.DisplayTextSanitizer.Sanitize(Path.GetFileName(sealer)).Text
            : string.Empty;

    /// <summary>Asks which vault a refused cleanup waits on, when the unlocked vault's cleanup refuses because another vault sealed the log, and shows the answer unless the log was read again meanwhile.</summary>
    /// <remarks>A cleanup accepts a seal only from a vault unlocked in the same process, whose key can check it (docs/audit-log.md).</remarks>
    private async void AskWhatCleanupWaitsOn(int read)
    {
        if (_history.Report is not { Compaction: AuditCompactionCheck.OtherVault, SealedBy: { Length: > 0 } sealedBy } || _cleanupWaitsOn is null)
        {
            return;
        }

        string? vault;

        try
        {
            vault = await _cleanupWaitsOn(sealedBy).ConfigureAwait(true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // A notice is all it adds; a path that cannot be resolved leaves the screen as it is.
            return;
        }

        if (vault is null || read != _reads || _message.Length > 0)
        {
            return;
        }

        _message = vault.Length == 0
            ? "Old lines aren't being cleaned up. The log was last cleaned up by a vault keypaste doesn't list here, and only that vault's key can vouch for what it removed. Unlock that vault in the keypaste app to clean the log up."
            : $"Old lines aren't being cleaned up. The log was last cleaned up by {vault}, and only its key can vouch for what it removed. Unlock {vault} in the keypaste app to clean the log up.";
        OnPropertyChanged(nameof(Message));
        OnPropertyChanged(nameof(HasMessage));
        OnPropertyChanged(nameof(HasNotice));
    }

    /// <summary><c>4,812 entries since 3 Nov 2026</c>, or <c>2 of 8 entries · refused calls only</c> when a filter hides some.</summary>
    internal static string Tally(int shown, int total, string words, DateTime? since = null)
    {
        var noun = total == 1 ? "entry" : "entries";

        return words.Length == 0
            ? string.Create(CultureInfo.CurrentCulture, $"{total:N0} {noun}") + (since is { } day ? $" since {day.ToString("d MMM yyyy", CultureInfo.CurrentCulture)}" : string.Empty)
            : string.Create(CultureInfo.CurrentCulture, $"{shown:N0} of {total:N0} {noun} · {words}");
    }

    /// <summary>Dated rows newest first, a later line first on a tie, then the undated ones, a later line first.</summary>
    /// <remarks>A log read in file order is already oldest first unless a clock went back, so it is reversed rather than sorted.</remarks>
    private static List<LogRow> NewestFirst(List<LogRow> rows)
    {
        var dated = rows.Where(row => row.IsDated).ToList();
        var undated = rows.Where(row => !row.IsDated).ToList();

        if (!OldestFirst(dated) || !OldestFirst(undated))
        {
            return
            [
                .. rows
                    .OrderBy(row => !row.IsDated)
                    .ThenByDescending(row => row.Order),
            ];
        }

        dated.Reverse();
        undated.Reverse();
        dated.AddRange(undated);

        return dated;
    }

    /// <summary>Whether each row is strictly after the one before it by time, then line, since reversing a tie would swap what the sort keeps.</summary>
    private static bool OldestFirst(List<LogRow> rows)
    {
        for (var i = 1; i < rows.Count; i++)
        {
            if (rows[i - 1].Order.CompareTo(rows[i].Order) >= 0)
            {
                return false;
            }
        }

        return true;
    }

    private void Apply()
    {
        Func<LogRow, bool> who = _who.Filter switch
        {
            LogFilter.Agents => row => !row.ByYou,
            LogFilter.Browser => row => row.ByBrowser,
            LogFilter.You => row => row.ByYou,
            _ => _ => true,
        };
        Func<LogRow, bool> happened = _event.Filter == LogFilter.Denied ? row => row.Denied : _ => true;
        Func<LogRow, bool> about = _item.Item is { } item ? row => row.Items.Contains(item, StringComparer.Ordinal) : _ => true;

        // A lookup the chain cannot vouch for is never hidden, or a line written into the log could pass as one unseen.
        static bool Hideable(LogRow row) => row.IsLookup && row.Verified;

        var kept = _all.Where(row => who(row) && happened(row) && about(row)).ToList();
        _rows = _who.Filter == LogFilter.Browser ? kept : [.. kept.Where(row => !Hideable(row))];
        _hidesLookups = _rows.Count < kept.Count;
        var words = string.Join(" · ", new[] { _who.Words, _event.Words, _item.Words, _hidesLookups ? "browser lookups under Your browser" : string.Empty }.Where(part => part.Length > 0));
        var since = _all.LastOrDefault(row => row.IsDated)?.Date;
        var tally = Tally(_rows.Count, _history.Total, words, since);
        _status = _history.Kind switch
        {
            AuditReadKind.Intact when AuditText.Fails(_history.Anchor) => $"History missing entries · {tally}",
            AuditReadKind.Intact => $"History intact · {tally}",
            AuditReadKind.Broken when _verdict?.EditedAt is { } at => $"History edited at {at} · {tally}",
            AuditReadKind.Broken => $"History edited · {tally}",
            _ => string.Empty,
        };

        OnPropertyChanged(nameof(Rows));
        OnPropertyChanged(nameof(Status));
        OnPropertyChanged(nameof(HasRows));
        OnPropertyChanged(nameof(FilterEmpty));
        OnPropertyChanged(nameof(OffersShowAll));
        OnPropertyChanged(nameof(ShowWholeLogLabel));
    }

    private async Task CopyHashAsync()
    {
        if (_clipboard is not null && _verdict is { HasHash: true } verdict)
        {
            await _clipboard.CopyPlainAsync(verdict.Hash, "Latest hash").ConfigureAwait(true);
        }
    }

    /// <summary>Marks the choice in force in each menu.</summary>
    private void Mark()
    {
        foreach (var choice in WhoChoices.Concat(EventChoices).Concat(ItemChoices))
        {
            choice.IsChosen = ReferenceEquals(choice, _who) || ReferenceEquals(choice, _event) || ReferenceEquals(choice, _item);
        }
    }

    private void ShowVerdict(bool shown)
    {
        _verdictShown = shown;
        _limitsShown = false;
        OnPropertyChanged(nameof(VerdictShown));
        OnPropertyChanged(nameof(LimitsShown));
    }
}
