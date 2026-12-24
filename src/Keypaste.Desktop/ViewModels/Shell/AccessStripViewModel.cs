using Keypaste.Core;
using Keypaste.Core.Approval;
using Keypaste.Core.Clients;
using Keypaste.Desktop.Resources;

namespace Keypaste.Desktop.ViewModels.Shell;

/// <summary>
/// The access strip at the window's foot (DESIGN DX-028): which agents hold an Always allow that lasts until the vault locks, with
/// Review, and End for one agent's.
/// </summary>
/// <remarks>
/// It reads only the answers kept in memory until the lock. End ends those for its agent at once; a saved rule outlasts the lock and
/// is removed only on the agent's page, so the strip counts it beside Review instead.
/// </remarks>
internal sealed partial class AccessStripViewModel : ObservableObject
{
    private readonly Func<IReadOnlyList<UntilLockedAnswer>> _held;
    private readonly Func<string, int> _savedRules;
    private readonly Func<string, int> _end;
    private readonly Action<string?> _review;
    private string? _agent;

    /// <param name="held">Every agent's answers held until the vault locks; none while it is locked.</param>
    /// <param name="savedRules">How many Always allows one agent has saved as rules.</param>
    /// <param name="end">Ends one agent's answers held until the vault locks.</param>
    /// <param name="review">Opens Agents on one agent, or on the list when given null.</param>
    internal AccessStripViewModel(Func<IReadOnlyList<UntilLockedAnswer>> held, Func<string, int> savedRules, Func<string, int> end, Action<string?> review)
    {
        _held = held;
        _savedRules = savedRules;
        _end = end;
        _review = review;
        Refresh();
    }

    /// <summary>Whether any agent holds access, the only time the strip shows.</summary>
    [ObservableProperty]
    internal partial bool IsShown { get; private set; }

    /// <summary>"Claude Code has access until lock", or how many agents do.</summary>
    [ObservableProperty]
    internal partial string Sentence { get; private set; } = string.Empty;

    /// <summary>"+ 2 saved rules ·" before Review, or empty when the one agent has none or several agents hold access.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSavedRules))]
    internal partial string SavedRules { get; private set; } = string.Empty;

    internal bool HasSavedRules => SavedRules.Length > 0;

    /// <summary>Whether End is offered: one agent holds access, so End names whose it ends.</summary>
    [ObservableProperty]
    internal partial bool OffersEnd { get; private set; }

    /// <summary>The UUIDs of the items an agent holds access to, as hex.</summary>
    [ObservableProperty]
    internal partial IReadOnlySet<string> Items { get; private set; } = new HashSet<string>();

    /// <summary>Reads who holds access again.</summary>
    internal void Refresh()
    {
        var held = _held();
        var agents = held.Select(answer => answer.Agent).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();
        _agent = agents.Count == 1 ? agents[0] : null;
        var saved = _agent is null ? 0 : _savedRules(_agent);

        Items = held.Select(answer => answer.Item).ToHashSet(StringComparer.OrdinalIgnoreCase);
        IsShown = agents.Count > 0;
        OffersEnd = _agent is not null;
        Sentence = agents.Count switch
        {
            0 => string.Empty,
            1 => UseText.HasAccessUntilLock(Shown(agents[0])),
            var count => UseText.AgentsHaveAccessUntilLock(count),
        };
        SavedRules = saved > 0 ? UseText.SavedRules(saved) : string.Empty;
    }

    /// <summary>Opens Agents on the agent, or on the list when several hold access.</summary>
    [RelayCommand]
    private void Review() => _review(_agent);

    /// <summary>Ends the agent's answers held until the vault locks, leaving its saved rules.</summary>
    [RelayCommand]
    private void End()
    {
        if (_agent is { } agent)
        {
            _end(agent);
        }

        Refresh();
    }

    /// <summary>An agent's name as a person reads it: the tool's, or the label it gave, which is display only (THREATS.md T-3).</summary>
    internal static string Shown(string agent) => McpClientCatalog.Find(agent)?.DisplayName ?? DisplayTextSanitizer.Sanitize(agent).Text;
}
