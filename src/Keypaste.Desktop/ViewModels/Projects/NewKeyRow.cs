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
        First = shown is [var first, ..] ? first : environments is [var any, ..] ? any : null;
        Name = name;
    }

    /// <summary>Takes a value for each environment the table has, keeping what is typed for one under its new name.</summary>
    internal void Follow(IReadOnlyList<string> environments, (string From, string To)? renamed)
    {
        if (renamed is { } name && _values.TryGetValue(name.From, out var typed))
        {
            // Under both names, as the row drawn until now still asks for the old one.
            _values[name.To] = typed;
            _formerNames.Add(name.From);
        }

        foreach (var environment in environments)
        {
            _formerNames.Remove(environment);

            if (!_values.ContainsKey(environment))
            {
                _values[environment] = new SecretField(_clipboard) { TakesLines = true };
            }
        }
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

    internal bool OffersSame => _values.Count - _formerNames.Count > 1;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasProblem))]
    internal partial string? Problem { get; set; }

    internal bool HasProblem => Problem is not null;

    /// <summary>The first environment in view, whose value the others take when they are the same.</summary>
    internal string? First { get; }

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
