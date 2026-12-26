using Keypaste.Core.Browser;
using Keypaste.Core.Clients;
using Keypaste.Desktop.Navigation;
using Keypaste.Desktop.Resources;
using Keypaste.Desktop.Session;
using Keypaste.Desktop.ViewModels.Agents;
using Keypaste.Desktop.ViewModels.Security;
using Keypaste.Desktop.ViewModels.Settings;
using Keypaste.Desktop.ViewModels.Sheets;
using Keypaste.Desktop.ViewModels.Suggestions;

namespace Keypaste.Desktop.ViewModels.Shell;

/// <summary>What Suggestions lists, what each line's button does, and its row at the sidebar's foot.</summary>
internal sealed partial class ShellViewModel
{
    /// <summary>A vault of fewer items than this, project variables counted and Trash not, has had nothing brought in to speak of, so Import is offered.</summary>
    internal const int FewItems = 5;

    private readonly CancellationTokenSource _looking = new();
    private bool _looked;
    private int _looks;
    private int _looksWhenToolsTaken = -1;
    private int _toolLooks;
    private bool _quickUnlockCanBeOffered;
    private bool _browserFound;
    private IReadOnlyList<McpToolFinding> _toolsFound = [];
    private (AppVaultSession Session, bool IsInView)? _suggestedFor;

    /// <summary>The vault the suggestions act on, and whether it is the one in view, which a locked one leaves to another.</summary>
    private (AppVaultSession Session, bool IsInView) SuggestsFor => (VaultForScreens.Session, !_itemsVault.IsLocked);

    /// <summary>What the person hid, which the app holds for its whole run; one of the shell's own where the app passes none.</summary>
    internal HiddenSuggestions HiddenSuggestions { get; init; }

    internal SuggestionsViewModel Suggestions { get; }

    /// <summary>The look <see cref="LookForSuggestions"/> started, finished once what it found is posted.</summary>
    internal Task LookingForSuggestions { get; private set; } = Task.CompletedTask;

    /// <summary>Looks, off the UI thread, at what only the computer can answer: whether quick unlock can be asked, whether a browser the extension runs in is here, and which AI tools are, starting none (THREATS T-40).</summary>
    /// <remarks>
    /// Until the first look ends nothing is listed, so the sidebar's row appears once, with its whole count. Disposing the shell ends its wait
    /// at once, so a computer slow to answer keeps nothing of a locked vault.
    /// </remarks>
    internal void LookForSuggestions()
    {
        if (!_disposed)
        {
            LookingForSuggestions = LookForSuggestionsAsync(++_looks, _looking.Token);
        }
    }

    private async Task LookForSuggestionsAsync(int look, CancellationToken cancellationToken)
    {
        var tools = Tools();
        var (canBeOffered, browserFound) = await AskAsync(_session.QuickUnlock, BrowserHosts?.Hosts).WaitAsync(cancellationToken).ConfigureAwait(false);
        var found = tools is null ? [] : await McpToolSurvey.LookAsync(tools.Machine, cancellationToken).ConfigureAwait(false);

        Post(() =>
        {
            if (look != _looks)
            {
                return;
            }

            _looked = true;
            _quickUnlockCanBeOffered = canBeOffered;
            _browserFound = browserFound;

            if (_looksWhenToolsTaken != look)
            {
                _toolsFound = found;
            }

            ListSuggestions();
        });
    }

    // Static, so an answer still awaited after the shell is gone keeps none of it.
    private static Task<(bool CanBeOffered, bool BrowserFound)> AskAsync(QuickUnlockCopies? copies, BrowserHosts? browsers) =>
        Task.Run(() => (copies?.CanBeOffered() == true, browsers?.Read().Any(browser => browser.Extension != ExtensionState.BrowserNotFound) == true));

    /// <summary>The look for AI tools that Agents started as it opened or once a tool's settings changed, finished once what it found is posted.</summary>
    internal Task LookingForTools { get; private set; } = Task.CompletedTask;

    private void LookForTools(VaultAgents access, ClientConnector connector) => LookingForTools = LookForToolsAsync(access, connector, ++_toolLooks, _looking.Token);

    private async Task LookForToolsAsync(VaultAgents access, ClientConnector connector, int look, CancellationToken cancellationToken)
    {
        var found = await McpToolSurvey.LookAsync(connector.Machine, cancellationToken).ConfigureAwait(false);

        Post(() =>
        {
            if (look != _toolLooks)
            {
                return;
            }

            // A look for suggestions still running began before this one, so it leaves these as they are.
            _looksWhenToolsTaken = _looks;
            _toolsFound = found;
            access.Tools = found;
            ListSuggestions();
        });
    }

    // Raised on any thread.
    private void OnSetUpChanged(object? sender, EventArgs e) => Post(ListSuggestions);

    private void ListSuggestions()
    {
        if (!_disposed && _looked)
        {
            _suggestedFor = SuggestsFor;
            Suggestions.List([.. new[] { QuickUnlockSuggestion(), BrowserSuggestion(), AIToolSuggestion(), ImportSuggestion(), NoteKeysSuggestion() }.OfType<Suggestion>()]);
        }
    }

    // Posted, since a list left empty takes the person to All items, which a move still under way would undo.
    private void SuggestForVaultInView()
    {
        if (_looked && _suggestedFor != SuggestsFor)
        {
            Post(ListSuggestions);
        }
    }

    private Suggestion? QuickUnlockSuggestion()
    {
        var session = VaultForScreens.Session;

        if (!_quickUnlockCanBeOffered || !session.IsUnlocked || session.QuickUnlock is not { } copies || !session.HasNoQuickUnlockChoice)
        {
            return null;
        }

        var name = copies.Name;
        var touchId = name == MachineQuickUnlock.TouchIdName;

        return new Suggestion(
            SetUpKind.QuickUnlock,
            "fingerprint",
            touchId ? Strings.UnlockWithTouchId : Strings.UnlockWithWindowsHello,
            touchId ? Strings.OpenThisVaultWithYourFingerprintAfterItLocks : Strings.OpenThisVaultWithWindowsHelloAfterItLocks,
            Strings.TurnOn,
            () => TurnOnQuickUnlockAsync(session, name));
    }

    private async Task TurnOnQuickUnlockAsync(AppVaultSession session, string name)
    {
        var outcome = await Task.Run(session.TurnOnQuickUnlock).ConfigureAwait(true);

        if (outcome is not (QuickUnlockOutcome.Done or QuickUnlockOutcome.Cancelled))
        {
            ShowToast(UseText.NotTurnedOn(name), ToastTone.Warning);
        }
    }

    /// <remarks>Only while this app answers browsers, since otherwise it can't tell whether one is connected.</remarks>
    private Suggestion? BrowserSuggestion() =>
        AgentsServing && _browserFound && Authority is { } authority && authority.Pairings().Count == 0
            ? new Suggestion(
                SetUpKind.Browser,
                "globe",
                Strings.FillLoginsInYourBrowser,
                Strings.InstallOrConnectTheKeypasteExtension,
                Strings.Connect,
                () => Going(() => OpenSettings(SettingsSectionChoice.Browser)))
            : null;

    /// <remarks>Only for the vault in view, whose own agents it is about.</remarks>
    private Suggestion? AIToolSuggestion() =>
        SuggestsFor is { IsInView: true, Session: var session } && AuthorityOf(session) is { } authority && ToolToConnect(authority) is { } tool
            ? new Suggestion(
                SetUpKind.AITool,
                "shield",
                UseText.LetAsk(tool.DisplayName),
                Strings.ItAsksYouEachTimeUnlessYouAllowMore,
                Strings.Connect,
                () => Going(() =>
                {
                    // Its vault can lock before the list is made again, which leaves Agents to another vault.
                    if (SuggestsFor != (session, true))
                    {
                        ListSuggestions();
                        return;
                    }

                    // For this vault by name, as it can lock on the way there too.
                    Leave(() =>
                    {
                        MoveTo(Destinations.Of(DestinationKind.AgentActivity), session);
                        (Content as AgentsViewModel)?.OpenConnect(tool.Id);
                    });
                }))
            : null;

    // A tool's own settings can lack keypaste where the vault has it connected, as when keypaste reads them in another home folder.
    private McpClient? ToolToConnect(AppAuthority authority)
    {
        List<McpClient> tools = [.. _toolsFound.Where(found => found.Presence.State == McpToolState.NotConnected).Select(found => found.Tool)];

        return tools.Count > 0 && authority.TryRules(out var rules, out _)
            ? tools.Find(tool => !rules.Agents.Any(agent => string.Equals(agent.Name, tool.Id, StringComparison.Ordinal)))
            : tools.FirstOrDefault();
    }

    private Suggestion? ImportSuggestion() =>
        _picker is not null && VaultForScreens is { IsLocked: false, CanChange: true } vault && vault.SearchableCount < FewItems
            ? new Suggestion(
                SetUpKind.Import,
                "download",
                Strings.BringInYourPasswords,
                Strings.FromOtherAppsOrAFile,
                Strings.Import,
                () => OpenImportSheetAsync(ImportKind.Export))
            : null;

    private Suggestion? NoteKeysSuggestion()
    {
        List<RecommendationsViewModel> checks = [Recommendations, .. _scans.Values];
        var notes = checks.Sum(check => check.Rows.Count(row => !row.IsDismissed));

        return notes == 0
            ? null
            : new Suggestion(SetUpKind.NoteKeys, "file-text", UseText.KeysLeftIn(notes), Strings.MoveThemIntoHiddenFields, Strings.Review, () => Going(ReviewNoteKeys));
    }

    /// <summary>Security's list, on the first note a key was left in, whichever vault's it is.</summary>
    private void ReviewNoteKeys()
    {
        _securityVault = null;
        Current = Destinations.Of(DestinationKind.Recommendations);

        if (Content is RecommendationsViewModel security
            && security.Sections.Select(section => section.Finding).FirstOrDefault(finding => finding is { IsDismissed: false, Page: RecommendationRow }) is { } note)
        {
            security.Open(note);
        }
    }

    private static Task Going(Action go)
    {
        go();
        return Task.CompletedTask;
    }

    /// <summary>Shows or drops the place at the head of the sidebar's foot; once it lists nothing, a person on it goes to All items.</summary>
    private void PlaceSuggestions()
    {
        var place = FootPlaces.FirstOrDefault(item => item.Destination.Kind == DestinationKind.Suggestions);
        var count = Suggestions.Rows.Count;

        if (count > 0 && place is null)
        {
            FootPlaces.Insert(0, new NavItem(Destinations.Of(DestinationKind.Suggestions)));
            OnPropertyChanged(nameof(SelectedFootPlace));
        }

        SetCount(DestinationKind.Suggestions, count);

        if (count > 0)
        {
            return;
        }

        if (_current.Kind == DestinationKind.Suggestions)
        {
            ShowPlace(_itemsVault, ItemPlace.All);
        }

        if (place is not null)
        {
            SidebarRedrawing?.Invoke();
            FootPlaces.Remove(place);
        }
    }
}
