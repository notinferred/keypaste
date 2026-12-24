using System.Collections.ObjectModel;

namespace Keypaste.Desktop.ViewModels.Suggestions;

/// <summary>Suggestions: what isn't set up and can be on this computer, less what the person hid.</summary>
/// <remarks>The shell finds what there is to list and holds this for as long as it lives, since the sidebar counts the lines wherever the person is.</remarks>
internal sealed class SuggestionsViewModel : ObservableObject
{
    private readonly Func<HiddenSuggestions> _hidden;
    private IReadOnlyList<Suggestion> _found = [];

    internal SuggestionsViewModel(Func<HiddenSuggestions> hidden)
    {
        ArgumentNullException.ThrowIfNull(hidden);

        _hidden = hidden;
    }

    /// <summary>The lines, in the order of their kinds.</summary>
    internal ObservableCollection<SuggestionRow> Rows { get; } = [];

    /// <summary>Raised before <see cref="Rows"/> changes, since a line that goes takes the keyboard with it.</summary>
    internal event Action? Redrawing;

    /// <summary>Raised once <see cref="Rows"/> holds what is listed now.</summary>
    internal event EventHandler? Listed;

    /// <summary>Lists what was found, keeping the row of each line that stays, so the keyboard stays on it.</summary>
    internal void List(IReadOnlyList<Suggestion> found)
    {
        ArgumentNullException.ThrowIfNull(found);

        Redrawing?.Invoke();
        _found = found;
        var shown = found.Where(suggestion => !_hidden().Hides(suggestion.Kind)).OrderBy(suggestion => suggestion.Kind).ToList();

        foreach (var gone in Rows.Where(row => !shown.Exists(suggestion => suggestion.Kind == row.Suggestion.Kind)).ToList())
        {
            Rows.Remove(gone);
        }

        for (var at = 0; at < shown.Count; at++)
        {
            if (at < Rows.Count && Rows[at].Suggestion.Kind == shown[at].Kind)
            {
                Rows[at].Suggestion = shown[at];
            }
            else
            {
                Rows.Insert(at, new SuggestionRow(shown[at], Hide));
            }
        }

        Listed?.Invoke(this, EventArgs.Empty);
    }

    private void Hide(SetUpKind kind)
    {
        _hidden().Hide(kind);
        List(_found);
    }
}
