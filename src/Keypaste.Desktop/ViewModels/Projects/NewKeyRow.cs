using Keypaste.Core;
using Keypaste.Desktop.Clipboard;
using Keypaste.Desktop.Presentation;

namespace Keypaste.Desktop.ViewModels.Projects;

/// <summary>The table's row for a key being added: its name, one value, and the environments that get it.</summary>
internal sealed partial class NewKeyRow : ObservableObject, IDisposable
{
    private readonly HashSet<string> _ticked = new(StringComparer.Ordinal);

    /// <param name="clipboard">The clipboard its value is pasted from.</param>
    /// <param name="environments">The project's environments.</param>
    /// <param name="inView">The one in view, which gets the value at first, or null for the first that isn't protected.</param>
    /// <param name="name">Its name so far.</param>
    internal NewKeyRow(ClipboardCountdown clipboard, IReadOnlyList<string> environments, string? inView, string name)
    {
        Value = new SecretField(clipboard) { TakesLines = true };
        Environments = environments;
        Name = name;

        _ticked.UnionWith((inView is null ? environments.Where(environment => !EnvProfileNames.IsProtected(environment)).Concat(environments) : [inView]).Take(1));
    }

    internal IReadOnlyList<string> Environments { get; private set; }

    /// <summary>Follows the environments the table has, a renamed one with its tick.</summary>
    internal void Follow(IReadOnlyList<string> environments, (string From, string To)? renamed)
    {
        if (renamed is { } name && _ticked.Remove(name.From))
        {
            _ticked.Add(name.To);
        }

        _ticked.IntersectWith(environments);
        Environments = environments;
        Told();
    }

    /// <summary>Takes an environment's tick away, as the person took the environment out.</summary>
    internal void Leave(string environment)
    {
        _ticked.Remove(environment);
        Told();
    }

    internal bool GoesTo(string environment) => _ticked.Contains(environment);

    /// <summary>Whether any environment gets the value.</summary>
    internal bool GoesSomewhere => _ticked.Count > 0;

    /// <summary>Has an environment get the value, or not.</summary>
    internal void Tick(string environment, bool goes)
    {
        if (goes ? _ticked.Add(environment) : _ticked.Remove(environment))
        {
            Told();
        }
    }

    private void Told()
    {
        Problem = null;
        OnPropertyChanged(nameof(Environments));
        OnPropertyChanged(nameof(CanAdd));
    }

    /// <summary>The environments a value is typed for.</summary>
    internal IEnumerable<string> TypedIn => Value.HasValue ? _ticked : [];

    /// <summary>Pastes from the clipboard of the screen it is shown on next.</summary>
    internal void MoveTo(ClipboardCountdown next) => Value.MoveTo(next);

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanAdd))]
    internal partial string Name { get; set; }

    partial void OnNameChanged(string value) => Problem = null;

    /// <summary>The value every ticked environment gets.</summary>
    internal SecretField Value { get; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasProblem))]
    internal partial string? Problem { get; set; }

    internal bool HasProblem => Problem is not null;

    /// <summary>Whether there is a name and, once a value is typed, somewhere for it to go.</summary>
    internal bool CanAdd => !string.IsNullOrWhiteSpace(Name) && (GoesSomewhere || !Value.HasValue);

    internal bool IsBlank => string.IsNullOrWhiteSpace(Name) && !Value.HasValue;

    public void Dispose() => Value.Dispose();
}
