using Keypaste.Desktop.Clipboard;
using Keypaste.Desktop.Presentation;

namespace Keypaste.Desktop.ViewModels.Projects;

/// <summary>The table's row for a key being added: its name and a value for each environment, or one for them all.</summary>
internal sealed partial class NewKeyRow : ObservableObject, IDisposable
{
    private readonly Dictionary<string, SecretField> _values = new(StringComparer.Ordinal);
    private readonly HashSet<string> _formerNames = new(StringComparer.Ordinal);
    private ClipboardCountdown _clipboard;

    internal NewKeyRow(ClipboardCountdown clipboard, IReadOnlyList<string> environments, IReadOnlyList<string> shown, string name)
    {
        _clipboard = clipboard;
        Follow(environments, null);
        Show(shown is [] ? environments : shown);
        Name = name;
    }

    /// <summary>Takes a value for each environment the table has, keeping what is typed for one under its new name.</summary>
    internal void Follow(IReadOnlyList<string> environments, (string From, string To)? renamed)
    {
        if (renamed is { } name && _values.TryGetValue(name.From, out var typed))
        {
            // Under both names, as the row drawn until now still asks for the old one.
            _values[name.To] = typed;
            _formerNames.Remove(name.To);
            _formerNames.Add(name.From);
            First = First == name.From ? name.To : First;
        }

        foreach (var environment in environments)
        {
            // One that is made under a name another had before gets a value of its own.
            if (_formerNames.Remove(environment) || !_values.ContainsKey(environment))
            {
                _values[environment] = new SecretField(_clipboard) { TakesLines = true };
            }
        }

        OffersSame = environments.Count > 1;
    }

    /// <summary>Takes the first environment in view for the one whose value the others take, once that one isn't in view, with the value they take.</summary>
    internal void Show(IReadOnlyList<string> shown)
    {
        if (shown is not [var next, ..] || (First is { } current && shown.Contains(current, StringComparer.Ordinal)))
        {
            return;
        }

        if (IsSame && First is { } first && _values[first].HasValue)
        {
            _values[next].TakeFrom(_values[first]);
        }

        First = next;
    }

    /// <summary>The environments a value is typed for, by the names they have now; none by name while one value goes into them all.</summary>
    internal IEnumerable<string> TypedIn => IsSame ? [] : _values.Where(value => value.Value.HasValue && !_formerNames.Contains(value.Key)).Select(value => value.Key);

    /// <summary>Pastes from the clipboard of the screen it is shown on next.</summary>
    internal void MoveTo(ClipboardCountdown next)
    {
        _clipboard = next;

        foreach (var value in _values.Values)
        {
            value.MoveTo(next);
        }
    }

    [ObservableProperty]
    internal partial string Name { get; set; }

    partial void OnNameChanged(string value) => Problem = null;

    /// <summary>Whether the first value goes into every environment. Off until ticked, so a dev value reaches prod only when asked to.</summary>
    [ObservableProperty]
    internal partial bool IsSame { get; set; }

    internal bool OffersSame { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasProblem))]
    internal partial string? Problem { get; set; }

    internal bool HasProblem => Problem is not null;

    /// <summary>The environment in view whose value the others take when they are the same.</summary>
    internal string? First { get; private set; }

    internal IReadOnlyDictionary<string, SecretField> Values => _values;

    /// <summary>The value an environment would get.</summary>
    internal SecretField ValueFor(string environment) => IsSame && First is { } first ? Values[first] : Values[environment];

    internal bool IsBlank => string.IsNullOrWhiteSpace(Name) && Values.Values.All(value => !value.HasValue);

    public void Dispose()
    {
        foreach (var value in Values.Values)
        {
            value.Dispose();
        }
    }
}
