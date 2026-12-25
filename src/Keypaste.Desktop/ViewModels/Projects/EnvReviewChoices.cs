using Keypaste.Core;
using Keypaste.Desktop.ViewModels.Items;

namespace Keypaste.Desktop.ViewModels.Projects;

/// <summary>
/// What a person chose for the lines of a review of <c>.env</c> text, a paste's or a file's: which are saved, as what type, and which link to the
/// field already holding their value. Every line starts ticked, and a line another item's field holds starts linked. Holds names, never a value.
/// </summary>
/// <param name="planAgain">Plans the text anew once a choice changes.</param>
/// <param name="offersLinks">Whether a line can be linked rather than copied; a file's are always copied.</param>
internal sealed class EnvReviewChoices(Action planAgain, bool offersLinks = true)
{
    private readonly HashSet<string> _linked = new(StringComparer.Ordinal);
    private readonly HashSet<string> _unlinked = new(StringComparer.Ordinal);
    private readonly HashSet<string> _leftOut = new(StringComparer.Ordinal);
    private readonly Dictionary<string, FieldType> _types = new(StringComparer.Ordinal);

    /// <summary>The choices as they are now; a later choice changes only the next ones.</summary>
    internal EnvImportChoices Now => new()
    {
        Linked = new HashSet<string>(_linked, StringComparer.Ordinal),
        LeftOut = new HashSet<string>(_leftOut, StringComparer.Ordinal),
        Types = new Dictionary<string, FieldType>(_types, StringComparer.Ordinal),
    };

    /// <summary>Links every line that offers it and that the person did not unlink.</summary>
    /// <returns>Whether any was linked, so the text is planned with <see cref="Now"/> once more.</returns>
    internal bool LinkOffered(IReadOnlyList<EnvPasteRow> rows)
    {
        var offered = rows.Where(row => row.LinkTo is not null && !_linked.Contains(row.Key) && !_unlinked.Contains(row.Key)).Select(row => row.Key).ToList();
        _linked.UnionWith(offered);
        return offered.Count > 0;
    }

    /// <summary>The lines as the review draws them, each with its tick, its link and its type menu.</summary>
    internal IReadOnlyList<EnvPastePreviewRow> Rows(IReadOnlyList<EnvPasteRow> rows, string project, string stage) =>
    [
        .. rows.Select(row => offersLinks ? row : row with { LinkTo = null }).Select(row => EnvPastePreviewRow.Of(row, project, stage) with
        {
            Toggle = new RelayCommand(() => LeaveOut(row.Key), () => row.Change is EnvPasteChange.New or EnvPasteChange.Replaces),
            ToggleLink = row.LinkTo is null ? null : new RelayCommand(() => Link(row.Key)),
            TypeMenu = TypeMenuFor(row),
        }),
    ];

    /// <summary>Forgets every choice, as a new text does.</summary>
    internal void Forget()
    {
        _linked.Clear();
        _unlinked.Clear();
        _leftOut.Clear();
        _types.Clear();
    }

    private void LeaveOut(string key)
    {
        if (!_leftOut.Remove(key))
        {
            _leftOut.Add(key);
        }

        planAgain();
    }

    private void Link(string key)
    {
        if (_linked.Remove(key))
        {
            _unlinked.Add(key);
        }
        else
        {
            _unlinked.Remove(key);
            _types.Remove(key);
            _linked.Add(key);
        }

        planAgain();
    }

    /// <summary>
    /// The line's type menu, on the type it is given or keeps: every type a variable can be written as, and Reference only where Link to is
    /// offered, since a reference is made by linking; null for a line that writes nothing, unless the type chosen is why.
    /// </summary>
    private FieldTypeMenu? TypeMenuFor(EnvPasteRow row)
    {
        var chosen = _types.TryGetValue(row.Key, out var picked) ? picked : (FieldType?)null;
        var shown = row.Change is EnvPasteChange.New or EnvPasteChange.Replaces ? row.Type ?? row.HeldType : chosen;

        if (shown is not { } type || row.Key.Length == 0)
        {
            return null;
        }

        var linkable = row.LinkTo is not null;
        return new FieldTypeMenu(
            type,
            row.TypeGuessed,
            choice => Choose(row.Key, choice),
            offered => offered == FieldType.Reference ? linkable : EnvStore.IsSettableType(offered, out _),
            FieldTypeChip.HidesVariable);
    }

    /// <summary>A type chosen on a line: Reference links it to the field holding its value, any other copies it as that type.</summary>
    private void Choose(string key, FieldType type)
    {
        if (type == FieldType.Reference)
        {
            _types.Remove(key);
            _unlinked.Remove(key);
            _linked.Add(key);
        }
        else
        {
            _types[key] = type;
            _linked.Remove(key);
            _unlinked.Add(key);
        }

        planAgain();
    }
}
