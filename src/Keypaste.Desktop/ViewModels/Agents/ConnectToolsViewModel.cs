using System.ComponentModel;
using Keypaste.Desktop.Resources;

namespace Keypaste.Desktop.ViewModels.Agents;

/// <summary>
/// The tools the Connect sheet works on together, and its foot: one tool's part, or, with several ticked, each one's under the list,
/// all reaching the same vaults.
/// </summary>
/// <remarks>
/// Each tool keeps its own plan, copy, check and result (<see cref="ConnectClientViewModel"/>). Connect runs each plan the sheet shows,
/// one after another, and one that fails stops none of the others.
/// </remarks>
internal sealed class ConnectToolsViewModel : ObservableObject, IDisposable
{
    private readonly Action _ran;
    private bool _running;
    private bool _disposed;

    /// <param name="parts">Each tool's part, in the order the sheet lists the tools.</param>
    /// <param name="ran">Called once every plan has run, whatever came of them.</param>
    internal ConnectToolsViewModel(IReadOnlyList<ConnectClientViewModel> parts, Action ran)
    {
        ArgumentNullException.ThrowIfNull(parts);
        ArgumentOutOfRangeException.ThrowIfZero(parts.Count, nameof(parts));
        ArgumentNullException.ThrowIfNull(ran);

        Parts = parts;
        _ran = ran;
        ConfirmCommand = new AsyncRelayCommand(ConfirmAsync, () => !IsRunning && Ready is { Count: > 0 } ready && ready.All(part => part.HasPlan));
        ConnectAgainCommand = new AsyncRelayCommand(ConnectAgainAsync, () => HasFailure);

        foreach (var part in parts)
        {
            part.IsOneOfSeveral = IsSeveral;
            part.PropertyChanged += OnPartChanged;
        }

        Sort();
    }

    internal IReadOnlyList<ConnectClientViewModel> Parts { get; }

    internal bool IsSeveral => Parts.Count > 1;

    /// <summary>The one tool the sheet is about, or null with several.</summary>
    internal ConnectClientViewModel? Only => IsSeveral ? null : Parts[0];

    /// <summary>The part whose Reaches row speaks for all of them: the first tool not connected yet.</summary>
    internal ConnectClientViewModel Reaching => Parts.FirstOrDefault(part => part.ShowsReach) ?? Parts[0];

    /// <summary>Whether a tool waits on Connect, so Cancel and Connect show.</summary>
    internal bool IsReady => Ready.Count > 0;

    /// <summary>The tools waiting on Connect with a plan to show, each a row.</summary>
    internal IReadOnlyList<ConnectClientViewModel> Waiting { get; private set; } = [];

    /// <summary>The tools with something to say of what connecting them did, or why it can't.</summary>
    internal IReadOnlyList<ConnectClientViewModel> Results { get; private set; } = [];

    internal bool HasWaiting => Waiting.Count > 0;

    internal bool HasResults => Results.Count > 0;

    /// <summary>What heads the waiting rows: the files keypaste adds its lines to, or what it changes where a tool takes a command or a link too.</summary>
    internal string WaitingHeading => Waiting.Any(part => part.AddsCommand || part.Changes.Count > 1) ? Strings.WhatKeypasteChanges : Strings.KeypasteAddsItsLinesTo;

    /// <summary>Whether plans are running, with one still to finish.</summary>
    internal bool IsRunning => Parts.Any(part => part.IsRunning) || (_running && IsReady);

    /// <summary>Whether a plan or a check is running, which Done may not interrupt.</summary>
    internal bool IsBusy => _running || Parts.Any(part => part.IsBusy);

    /// <summary>Whether no tool ticked can start, so Connect shows and is off until another is ticked or one is ticked again and starts.</summary>
    internal bool CannotStart => Parts.All(part => part is { CannotStart: true, SetsUpByHand: false });

    /// <summary>Whether a tool failed and none waits on Connect, so Connect again is offered; a tool that never started has nothing to try again here.</summary>
    internal bool HasFailure => !_running && !IsReady && Parts.Any(part => part.HasFailure) && !Parts.All(part => part.CannotStart);

    /// <summary>The action's words: Connect Cursor for one tool left to connect, Connect 2 tools for more.</summary>
    internal string ActionLabel => Ready is { Count: > 1 } ready ? UseText.ConnectTools(ready.Count) : (Ready.FirstOrDefault() ?? Parts[0]).ActionLabel;

    /// <summary>Whether Open in the tool is offered beside Connect: one tool that can add keypaste itself, waiting on Connect.</summary>
    internal bool OffersInstallLink => Only is { OffersInstallLink: true, IsReady: true };

    /// <summary>Whether Done leads: every tool connected and reaching keypaste.</summary>
    internal bool DoneLeads => Parts[0].Connects && !IsReady && !HasFailure;

    /// <summary>Runs each plan shown, and only those.</summary>
    internal AsyncRelayCommand ConfirmCommand { get; }

    /// <summary>Composes the plan again for each tool that failed, for Connect to run.</summary>
    internal AsyncRelayCommand ConnectAgainCommand { get; }

    private List<ConnectClientViewModel> Ready => [.. Parts.Where(part => part.IsReady)];

    /// <summary>Stops following the parts, which their owner keeps or disposes, and runs no further plan.</summary>
    public void Dispose()
    {
        _disposed = true;

        foreach (var part in Parts)
        {
            part.PropertyChanged -= OnPartChanged;
        }
    }

    private async Task ConfirmAsync()
    {
        _running = true;
        RaiseAll();

        try
        {
            foreach (var part in Ready)
            {
                // Closed by a lock while an earlier plan ran, so no one stays to read what the rest did.
                if (_disposed)
                {
                    return;
                }

                await part.ConfirmCommand.ExecuteAsync(null).ConfigureAwait(true);
            }
        }
        finally
        {
            _running = false;
            RaiseAll();
        }

        _ran();
    }

    private Task ConnectAgainAsync() =>
        Task.WhenAll(Parts.Where(part => part.HasFailure).ToList().Select(part => part.ConnectAgainCommand.ExecuteAsync(null)));

    private void OnPartChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(ConnectClientViewModel.ReachMenu) && ReferenceEquals(sender, Reaching))
        {
            foreach (var part in Parts.Where(part => !ReferenceEquals(part, sender) && part.ShowsReach))
            {
                part.ReachAs(Reaching);
            }
        }

        RaiseAll();
    }

    // Keeps a list while its tools are the same, since a view makes its rows again for a new one and the keyboard would lose its place.
    private void Sort()
    {
        Waiting = Kept(Waiting, [.. Ready.Where(part => part.HasPlan)]);
        Results = Kept(Results, [.. Parts.Where(part => part.ShowsResult)]);

        static IReadOnlyList<ConnectClientViewModel> Kept(IReadOnlyList<ConnectClientViewModel> was, List<ConnectClientViewModel> now) => was.SequenceEqual(now) ? was : now;
    }

    // Every member here is worked out from the parts, so one of them changing may change any.
    private void RaiseAll()
    {
        Sort();
        OnPropertyChanged(string.Empty);
        ConfirmCommand.NotifyCanExecuteChanged();
        ConnectAgainCommand.NotifyCanExecuteChanged();
    }
}
