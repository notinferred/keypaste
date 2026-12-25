using Keypaste.Core;
using Keypaste.Core.Projects;
using Keypaste.Desktop.Clipboard;
using Keypaste.Desktop.Presentation;
using Keypaste.Desktop.Resources;
using Keypaste.Desktop.Session;

namespace Keypaste.Desktop.ViewModels.Projects;

/// <summary>What a .env brings, before any of it is saved: which environments get its values, which only its names, and what it replaces. It holds the file's values until it is closed.</summary>
internal sealed partial class ImportCheckViewModel : ObservableObject, IDisposable
{
    /// <summary>The file's own name, the same in every language.</summary>
    internal string EnvFile { get; } = ".env";

    private readonly ProjectTableViewModel _table;
    private readonly List<(string Key, SecretField Value, string Mark, bool IsHidden)> _read = [];

    /// <param name="table">The project's table.</param>
    /// <param name="document">What was read.</param>
    /// <param name="file">The file it was read from, or null for text that was pasted.</param>
    /// <param name="environment">The environment that gets the values at first.</param>
    /// <param name="facts">What Git does with the file.</param>
    /// <param name="clipboard">What the values' fields copy through.</param>
    /// <param name="import">Saves it.</param>
    /// <param name="cancel">Closes it.</param>
    internal ImportCheckViewModel(ProjectTableViewModel table, DotEnvDocument document, string? file, string environment, EnvFileFacts facts, ClipboardCountdown clipboard, Func<Task> import, Action cancel)
    {
        _table = table;
        File = file;
        IsInGitHistory = facts.IsInHistory;
        OffersIgnore = facts.WouldBeSaved;
        IgnoresFirst = facts.WouldBeSaved;
        Unread = document.Problems.Count;

        // Of a name written twice, a program reads the last.
        foreach (var variable in document.Variables.GroupBy(variable => variable.Key, StringComparer.Ordinal).Select(same => same.Last()))
        {
            if (!EnvConvention.IsValidKey(variable.Key, out _))
            {
                Unread++;
                continue;
            }

            var value = new SecretField(clipboard) { TakesLines = true };
            value.Load(variable.Value);
            _read.Add((variable.Key, value, table.MarkOf(value), table.Find(variable.Key)?.IsHidden == true || ProjectTable.IsSecret(variable.Key, variable.Value)));
        }

        Targets = [.. table.Environments.Select(each => new ImportTarget(each, each == environment ? ImportChoice.Values : ImportChoice.Names, Judge))];
        ImportCommand = new AsyncRelayCommand(import, () => CanImport);
        CancelCommand = SheetCancel.Of(cancel, ImportCommand);
        Judge();
    }

    /// <summary>The file it was read from, or null.</summary>
    internal string? File { get; }

    internal string Title => UseText.ImportKeys(_read.Count);

    internal string Source => File is { } file ? UseText.From(ShownPath.Of(file)) : Strings.Pasted;

    internal bool IsInGitHistory { get; }

    /// <summary>How many lines couldn't be read, which are left out.</summary>
    internal int Unread { get; }

    internal bool HasUnread => Unread > 0;

    internal string UnreadLabel => UseText.LinesLeftOut(Unread);

    internal IReadOnlyList<ImportTarget> Targets { get; }

    [ObservableProperty]
    internal partial IReadOnlyList<ImportLine> Lines { get; private set; } = [];

    /// <summary>"3 keys already the same", or null.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSame))]
    internal partial string? Same { get; private set; }

    internal bool HasSame => Same is not null;

    /// <summary>The environment the folder's .env holds from now on: the first that gets the values, or null.</summary>
    internal string? Holds => Targets.FirstOrDefault(target => target.GetsValues)?.Environment;

    /// <summary>Whether it came from a folder's .env, whose file something is then done with.</summary>
    internal bool AsksAboutFile => File is { } file && string.Equals(Path.GetFileName(file), ProjectFilesViewModel.FileName, StringComparison.Ordinal);

    internal bool OffersFileChoice => AsksAboutFile && Holds is not null;

    internal bool LeavesFile => AsksAboutFile && Holds is null;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(RemovesFile), nameof(AfterFile), nameof(ShowsIgnore))]
    internal partial bool KeepsFile { get; set; } = true;

    internal bool RemovesFile
    {
        get => !KeepsFile;
        set => KeepsFile = !value;
    }

    internal string AfterFile => RemovesFile ? Strings.NoSecretsStayInFolder : Holds is { } held ? UseText.SecretsStayInFile(ProjectFilesViewModel.Shown(held)) : string.Empty;

    internal bool OffersIgnore { get; }

    internal bool ShowsIgnore => OffersFileChoice && OffersIgnore && KeepsFile;

    [ObservableProperty]
    internal partial bool IgnoresFirst { get; set; }

    internal string MachineWords => ProjectFilesViewModel.WordsWith([.. _table.Environments, "git rm --cached .env"]);

    internal AsyncRelayCommand ImportCommand { get; }

    internal RelayCommand CancelCommand { get; }

    internal int Count => _read.Count;

    private bool CanImport => _read.Count > 0 && Targets.Any(target => !target.Skips);

    /// <summary>The keys whose values an environment gets.</summary>
    internal IReadOnlyList<string> Environments => [.. Targets.Where(target => target.GetsValues).Select(target => target.Environment)];

    /// <summary>What importing writes. A value an environment has already is left as it is, a login's too.</summary>
    internal List<HeldChange> Changes(ClipboardCountdown clipboard)
    {
        List<HeldChange> changes = [];

        foreach (var (key, value, mark, _) in _read)
        {
            var saved = _table.Find(key) is { IsNew: false } row ? row : null;

            foreach (var environment in Environments.Where(environment => _table.SavedCell(key, environment)?.Saved.Mark != mark || saved is null))
            {
                changes.Add(HeldChange.Writing(new ProjectTableChange(ProjectTableChangeKind.SetValue, key, environment), value, clipboard));
            }

            if (saved is null && Environments.Count == 0)
            {
                changes.Add(new HeldChange(new ProjectTableChange(ProjectTableChangeKind.KeepName, key)));
            }
        }

        return changes;
    }

    private void Judge()
    {
        List<ImportLine> replacing = [];
        List<ImportLine> adding = [];
        var same = 0;

        foreach (var (key, value, mark, hidden) in _read)
        {
            var row = _table.Find(key);
            var values = Environments;
            var replaced = row is null ? [] : values.Select(environment => row[environment]).Where(cell => cell.HasValue && cell.Mark != mark).ToList();

            if (replaced.Count > 0)
            {
                replacing.Add(Line(TableValue.Of(replaced[0].IsHidden || hidden ? string.Empty : replaced[0].Read(), replaced[0].IsHidden || hidden, reveals: false),
                    UseText.Replaces([.. replaced.Select(cell => cell.ShownEnvironment)])));
            }
            else if (row is not null && values.Count > 0 && values.All(environment => row[environment].Mark == mark))
            {
                same++;
            }
            else
            {
                adding.Add(Line(null, null));
            }

            ImportLine Line(TableValue? before, string? replaces) =>
                new(ProjectFilesViewModel.Shown(key), TableKeyIcon.For(key), TableValue.Of(value.Compose(), hidden, reveals: false), before, replaces);
        }

        Lines = [.. replacing, .. adding];
        Same = same > 0 ? UseText.AlreadyTheSame(same) : null;
        OnPropertyChanged(string.Empty);
        ImportCommand.NotifyCanExecuteChanged();
    }

    public void Dispose()
    {
        Lines = [];
        _read.ForEach(read => read.Value.Dispose());
        _read.Clear();
    }
}
