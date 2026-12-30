using Keypaste.Core;
using Keypaste.Desktop.Resources;

namespace Keypaste.Desktop.ViewModels.Projects;

/// <summary>Copy values from…: the environment to copy from, and its keys by name, those missing where they go ticked.</summary>
internal sealed partial class CopyValuesViewModel : ObservableObject
{
    private readonly ProjectTableViewModel _table;
    private readonly string _to;
    private readonly Action _close;

    /// <param name="table">The table.</param>
    /// <param name="to">The environment that gets the values.</param>
    /// <param name="close">Closes the sheet.</param>
    internal CopyValuesViewModel(ProjectTableViewModel table, string to, Action close)
    {
        _table = table;
        _to = to;
        _close = close;
        CancelCommand = SheetCancel.Of(close, ConfirmCommand);
        List<string> from = [.. SourcesFor(table, to)];
        Choose(from.Find(environment => !EnvProfileNames.IsProtected(environment)) ?? from[0]);
    }

    /// <summary>The environments that have a value another can take.</summary>
    internal static IEnumerable<string> SourcesFor(ProjectTableViewModel table, string to) =>
        table.Environments.Where(environment => environment != to && table.Keys.Any(key => !key.IsRemoved && key[environment].Copy is not null));

    private string Shown => EntryNameSanitizer.Sanitize(_to).Text;

    internal string Title => UseText.CopyValuesTo(Shown);

    /// <summary>The environment copied from.</summary>
    internal string From { get; private set; } = string.Empty;

    internal IReadOnlyList<EnvironmentChoice> Choices { get; private set; } = [];

    internal IReadOnlyList<CopyValueRow> Rows { get; private set; } = [];

    /// <summary>How many keys have the same value already, in words, or null.</summary>
    internal string? Same { get; private set; }

    internal bool HasSame => Same is not null;

    /// <summary>What copying to or from a protected environment means, or null.</summary>
    internal string? Warning => _table.CopyWarning(From, _to);

    internal bool HasWarning => Warning is not null;

    /// <summary>When it is saved, and which later changes of what is ticked reach both.</summary>
    internal string After
    {
        get
        {
            var source = EntryNameSanitizer.Sanitize(From).Text;
            List<string> logins = [.. Rows.Where(row => row.IsTicked).Select(row => row.Login).OfType<string>().Distinct(StringComparer.Ordinal)];
            return logins.Count > 0 ? UseText.LinkedReachBoth(UseText.And(logins), source, Shown) : UseText.LaterChangesStay(source, Shown);
        }
    }

    /// <summary>That what it showed changed, so nothing was copied and it shows what there is now, or null.</summary>
    internal string? Problem { get; private set; }

    internal bool HasProblem => Problem is not null;

    private int Ticked => Rows.Count(row => row.IsTicked);

    internal string Action => UseText.CopyCounted(Ticked);

    private void Choose(string from, string? problem = null)
    {
        From = from;
        Problem = problem;
        Choices = [.. SourcesFor(_table, _to).Select(environment => new EnvironmentChoice(EntryNameSanitizer.Sanitize(environment).Text, environment == from, null, new RelayCommand(() => Choose(environment))))];
        List<(TableCell From, TableCell To)> pairs = _table.Environments.Contains(from, StringComparer.Ordinal) && _table.Environments.Contains(_to, StringComparer.Ordinal)
            ? [.. _table.Keys.Where(key => !key.IsRemoved && key[from].Copy is not null && key[_to].TakesValues).Select(key => (key[from], key[_to]))]
            : [];
        var same = pairs.Count(pair => ProjectTableViewModel.IsSame(pair.To, pair.From));
        Rows =
        [
            .. pairs.Where(pair => !ProjectTableViewModel.IsSame(pair.To, pair.From)).OrderBy(pair => pair.To.HasValue).Select(pair => new CopyValueRow(TableCopy.Of(pair.To, pair.From), pair.To.Row.ShownName, pair.From.LoginName, NoteOf(pair.To, pair.From), Told)
            {
                IsTicked = !pair.To.HasValue,
            }),
        ];
        Same = same > 0 ? UseText.AlreadyTheSame(same) : null;
        OnPropertyChanged(string.Empty);
        ConfirmCommand.NotifyCanExecuteChanged();

        string NoteOf(TableCell to, TableCell from) =>
            to is { HasValue: true, LoginName: { } link } ? UseText.ReplacesLink(Shown, link)
            : to.HasValue ? UseText.ReplacesValue(Shown)
            : from.LoginName is { } login ? UseText.LinkedInBoth(login)
            : UseText.MissingIn(Shown);
    }

    private void Told()
    {
        OnPropertyChanged(nameof(Action));
        OnPropertyChanged(nameof(After));
        ConfirmCommand.NotifyCanExecuteChanged();
    }

    private bool CanConfirm => Ticked > 0;

    [RelayCommand(CanExecute = nameof(CanConfirm))]
    private async Task ConfirmAsync()
    {
        if (await _table.CopyAsync([.. Rows.Where(row => row.IsTicked).Select(row => row.Copy)]).ConfigureAwait(true))
        {
            _close();
        }
        else
        {
            Choose(From, Strings.ValuesChangedSince);
        }
    }

    internal IRelayCommand CancelCommand { get; }
}
