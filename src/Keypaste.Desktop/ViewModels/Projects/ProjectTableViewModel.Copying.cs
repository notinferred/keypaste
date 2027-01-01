using Keypaste.Core.Projects;
using Keypaste.Desktop.Presentation;
using Keypaste.Desktop.Resources;

namespace Keypaste.Desktop.ViewModels.Projects;

// A value copied from one environment to another, unsaved like any other change: a login's as that link, and any other as a value of its own.
internal sealed partial class ProjectTableViewModel
{
    /// <summary>The same key's values in other environments that this one can take a copy of.</summary>
    internal static IReadOnlyList<TableCell> SourcesOf(TableCell cell) => [.. cell.Row.Cells.Where(other => !ReferenceEquals(other, cell) && other.Copy is not null)];

    /// <summary>Whether two environments hold the same value of a key, from the same place and of the same kind.</summary>
    internal static bool IsSame(TableCell one, TableCell other) => one.Mark is { } mark && mark == other.Mark && one.Copy?.IsSameAs(other.Copy) == true;

    /// <summary>Makes one copy, or says why not.</summary>
    internal async Task CopyOneAsync(TableCopy copy)
    {
        if (!await CopyAsync([copy]).ConfigureAwait(true))
        {
            _actions.Report(Strings.ValuesChangedSince);
        }
    }

    /// <summary>Makes copies between two environments once nothing is being written, all of them or, where any value is no longer as it was offered, none.</summary>
    /// <param name="copies">The copies, every one from the same environment to the same other.</param>
    /// <returns>Whether they were made.</returns>
    internal async Task<bool> CopyAsync(IReadOnlyList<TableCopy> copies)
    {
        while (IsSaving || _held is not null)
        {
            await (IsSaving ? WriteEnded : RenamedAsync()).ConfigureAwait(true);
        }

        ShowWritten();
        EndEdit();
        var keys = _keys.ToDictionary(key => key.Name, StringComparer.Ordinal);
        var saved = Read(vault => ProjectTable.ReadValues(vault, Project, copies[0].From), null);
        List<(TableCell To, TableCell From, string Value)> cells = [];

        foreach (var copy in copies)
        {
            var row = keys.GetValueOrDefault(copy.Key);

            if (row?.Cells.FirstOrDefault(cell => cell.Environment == copy.To) is not { TakesEdits: true } to
                || row.Cells.FirstOrDefault(cell => cell.Environment == copy.From) is not { } from
                || TableCopy.Of(to, from) != copy
                || (from.Draft is { } draft ? draft.Value?.Compose() : saved?.GetValueOrDefault(copy.Key)) is not { } value
                || _marks.Of(value) != from.Mark)
            {
                return false;
            }

            cells.Add((to, from, value));
        }

        foreach (var (to, from, value) in cells)
        {
            using var text = new SecretField(_clipboard) { TakesLines = true };
            text.Load(value);
            Stage(to, text, from.Login, from.Draft is { ChangesLogin: true }, from.Copy!.Type);

            if (Filter != TableFilter.None)
            {
                _staying.Add(to.Row.Name);
            }
        }

        Told(cells.Select(cell => cell.To.Row));
        return true;
    }

    /// <summary>What a copy between two environments means where either is protected, or null where neither is.</summary>
    internal string? CopyWarning(string from, string to)
    {
        var (source, target) = (EntryNameSanitizer.Sanitize(from).Text, EntryNameSanitizer.Sanitize(to).Text);
        return EnvProfileNames.IsProtected(from) ? UseText.UsesRealSecrets(target, source) + (KeptIn(to) is { Count: > 0 } files ? " " + UseText.HoldsThemOnDisk(files) : string.Empty)
            : EnvProfileNames.IsProtected(to) ? UseText.SharesSecrets(target, source)
            : null;
    }

    /// <summary>What is said under the environments a value can be copied from.</summary>
    internal string CopyNote(TableCell cell)
    {
        var shown = cell.ShownEnvironment;
        return EnvProfileNames.IsProtected(cell.Environment) ? UseText.SameSecretAsPicked(shown)
            : SourcesOf(cell).FirstOrDefault(source => EnvProfileNames.IsProtected(source.Environment)) is { } real ? UseText.FromARealSecret(real.ShownEnvironment, shown) + (KeptIn(cell.Environment).Count > 0 ? " " + Strings.ItsEnvHoldsIt : string.Empty)
            : Strings.BothUseTheSame;
    }
}
