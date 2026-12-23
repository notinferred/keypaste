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
    }

    internal IReadOnlyList<ConnectClientViewModel> Parts { get; }

    internal bool IsSeveral => Parts.Count > 1;

    /// <summary>The one tool the sheet is about, or null with several.</summary>
    internal ConnectClientViewModel? Only => IsSeveral ? null : Parts[0];

    /// <summary>The part whose Reaches row speaks for all of them: the first tool not connected yet.</summary>
    internal ConnectClientViewModel Reaching => Parts.FirstOrDefault(part => part.ShowsReach) ?? Parts[0];

    /// <summary>Whether a tool waits on Connect, so Cancel and Connect show.</summary>
    internal bool IsReady => Ready.Count > 0;

    /// <summary>Whether plans are running, with one still to finish.</summary>
    internal bool IsRunning => Parts.Any(part => part.IsRunning) || (_running && IsReady);

    /// <summary>Whether a plan or a check is running, which Done may not interrupt.</summary>
    internal bool IsBusy => _running || Parts.Any(part => part.IsBusy);

    /// <summary>Whether a tool failed and none waits on Connect, so Connect again is offered.</summary>
    internal bool HasFailure => !_running && !IsReady && Parts.Any(part => part.HasFailure);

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

    // Every member here is worked out from the parts, so one of them changing may change any.
    private void RaiseAll()
    {
        OnPropertyChanged(string.Empty);
        ConfirmCommand.NotifyCanExecuteChanged();
        ConnectAgainCommand.NotifyCanExecuteChanged();
    }
}
