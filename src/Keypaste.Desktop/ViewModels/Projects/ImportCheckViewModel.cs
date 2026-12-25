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
    private readonly List<ImportKey> _read = [];
    private readonly string? _copiedLine;

    /// <param name="table">The project's table.</param>
    /// <param name="document">What was read.</param>
    /// <param name="file">The file it was read from, or null for text that was pasted.</param>
    /// <param name="fileRead">The hash of what the file held when it was read, or null for text that was pasted.</param>
    /// <param name="environment">The environment that gets the values at first.</param>
    /// <param name="facts">What Git does with the file.</param>
    /// <param name="clipboard">What the values' fields copy through.</param>
    /// <param name="import">Saves it.</param>
    /// <param name="cancel">Closes it.</param>
    internal ImportCheckViewModel(ProjectTableViewModel table, DotEnvDocument document, string? file, byte[]? fileRead, string environment, EnvFileFacts facts, ClipboardCountdown clipboard, Func<Task> import, Action cancel)
    {
        _table = table;
        File = file;
        FileRead = fileRead;
        IsInGitHistory = facts.IsInHistory;
        Git = facts.Git;
        _copiedLine = facts.SyncedBy is { } service ? UseText.FolderIsCopiedBy(service) : null;
        OffersIgnore = facts.WouldBeSaved;
        IgnoresFirst = facts.WouldBeSaved;
        var refused = EnvImport.Refused(document);
        LinesLeftOut = [.. document.Problems.Concat(refused.Values).Select(problem => (problem.Line, problem.LastLine))];
        UnreadLabel = document.Problems is [] ? null : UseText.LinesLeftOut([.. document.Problems.Select(problem => (problem.Line, problem.LastLine))]);
        Refusals = [.. refused.Values.OrderBy(refusal => refusal.Line).Select(refusal => UseText.LineRefused(UseText.Line(refusal.Line), refusal.Message))];
        _read.AddRange(document.Variables.Where(variable => !refused.ContainsKey(variable.Key)).Select(variable => new ImportKey(variable.Key, Held(variable.Key, variable.Value), variable.Whole is { } whole ? Held(variable.Key, whole) : null)));

        Targets = [.. table.Environments.Select(each => new ImportTarget(each, each == environment ? ImportChoice.Values : ImportChoice.Names, Judge))];
        ImportCommand = new AsyncRelayCommand(import, () => CanImport);
        CancelCommand = SheetCancel.Of(cancel, ImportCommand);
        Judge();

        ImportValue Held(string key, string value)
        {
            var text = new SecretField(clipboard) { TakesLines = true };
            text.Load(value);
            return new ImportValue(text, table.MarkOf(text), table.Find(key)?.IsHidden == true || ProjectTable.IsSecret(key, value));
        }
    }

    /// <summary>The file it was read from, or null.</summary>
    internal string? File { get; }

    internal string Title => UseText.ImportKeys(_read.Count);

    internal string Source => File is { } file ? UseText.From(ShownPath.Of(file)) : Strings.Pasted;

    internal bool IsInGitHistory { get; }

    /// <summary>What the person is shown Git does with the file.</summary>
    internal KeptEnvGit Git { get; }

    /// <summary>Every line that isn't taken, first and last of each run. While there is one, the file it came from is left as it is.</summary>
    internal IReadOnlyList<(int First, int Last)> LinesLeftOut { get; }

    internal bool HasLinesLeftOut => LinesLeftOut.Count > 0;

    /// <summary>The lines that couldn't be read, or null.</summary>
    internal string? UnreadLabel { get; }

    internal bool HasUnread => UnreadLabel is not null;

    /// <summary>Each line that was read and whose value isn't taken, with why.</summary>
    internal IReadOnlyList<string> Refusals { get; }

    /// <summary>What agents may do with the items the import takes out of a protected environment, or null.</summary>
    internal string? Loosening { get; private set; }

    internal bool HasLoosening => Loosening is not null;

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

    internal bool OffersFileChoice => AsksAboutFile && Holds is not null && !HasLinesLeftOut;

    internal bool LeavesFile => AsksAboutFile && !OffersFileChoice;

    /// <summary>The hash of what the file held when it was read, by which it is known to be the same when it is written or removed.</summary>
    internal byte[]? FileRead { get; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(RemovesFile), nameof(AfterFile), nameof(ShowsIgnore))]
    internal partial bool KeepsFile { get; set; } = true;

    internal bool RemovesFile
    {
        get => !KeepsFile;
        set => KeepsFile = !value;
    }

    internal string AfterFile => RemovesFile ? Strings.NoSecretsStayInFolder : Holds is { } held ? string.Join(' ', ((string?[])[UseText.SecretsStayInFile(ProjectFilesViewModel.Shown(held)), _copiedLine, Git == KeptEnvGit.Unknown ? Strings.GitCouldntSay : null]).OfType<string>()) : string.Empty;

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

        foreach (var read in _read)
        {
            var (key, taken) = (read.Name, read.Taken);
            var saved = _table.Find(key) is { IsNew: false } row ? row : null;

            foreach (var environment in Environments.Where(environment => _table.SavedCell(key, environment)?.Saved.Mark != taken.Mark || saved is null))
            {
                changes.Add(HeldChange.Writing(new ProjectTableChange(ProjectTableChangeKind.SetValue, key, environment), taken.Text, clipboard));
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

        foreach (var read in _read)
        {
            var key = read.Name;
            var (value, mark, hidden) = read.Taken;
            var row = _table.Find(key);
            var values = Environments;
            var replaced = row is null ? [] : values.Select(environment => row[environment]).Where(cell => cell.HasValue && cell.Mark != mark).ToList();

            if (replaced.Count > 0)
            {
                replacing.Add(Line(TableValue.Of(replaced[0].IsHidden || hidden ? string.Empty : replaced[0].Read(), replaced[0].IsHidden || hidden, reveals: false),
                    UseText.Replaces([.. replaced.Select(cell => cell.ShownEnvironment)])));
            }
            else if (!read.IsCut && row is not null && values.Count > 0 && values.All(environment => row[environment].Mark == mark))
            {
                same++;
            }
            else
            {
                adding.Add(Line(null, null));
            }

            ImportLine Line(TableValue? before, string? replaces) =>
                new(ProjectFilesViewModel.Shown(key), TableKeyIcon.For(key), TableValue.Of(value.Compose(), hidden, reveals: false), before, replaces, CutOf(read));
        }

        Lines = [.. replacing, .. adding];
        Same = same > 0 ? UseText.AlreadyTheSame(same) : null;
        Loosening = _table.LooseningOf([.. Environments.SelectMany(environment => _read
            .Where(read => _table.SavedCell(read.Name, environment) is { Saved.HasValue: true } cell && cell.Saved.Mark != read.Taken.Mark)
            .Select(read => new ProjectTableChange(ProjectTableChangeKind.SetValue, read.Name, environment)))]);
        OnPropertyChanged(string.Empty);
        ImportCommand.NotifyCanExecuteChanged();
    }

    private ImportCut? CutOf(ImportKey read) => !read.IsCut ? null : new ImportCut(
        ProjectFilesViewModel.Shown(read.Name),
        read.TakesWhole ? Strings.TextAfterHashIsTaken : Strings.CutAtHash,
        read.TakesWhole ? Strings.CutItAtHash : Strings.TakeTheWholeValue,
        new RelayCommand(() =>
        {
            read.TakesWhole = !read.TakesWhole;
            read.Focus = new FocusRequest();
            Judge();
        }),
        read.Focus);

    public void Dispose()
    {
        Lines = [];
        _read.ForEach(read => read.Dispose());
        _read.Clear();
    }
}
