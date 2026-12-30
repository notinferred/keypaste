using System.Globalization;
using Keypaste.Core;
using Keypaste.Core.Projects;
using Keypaste.Desktop.Presentation;
using Keypaste.Desktop.Resources;
using Keypaste.Desktop.Session;
using Keypaste.Desktop.ViewModels.Shell;

namespace Keypaste.Desktop.ViewModels.Projects;

// Each folder's line, and the questions asked before a file is kept, left or written over.
internal sealed partial class ProjectFilesViewModel
{
    private static bool IsForYou(EnvFileStop stop) => stop is not (EnvFileStop.None or EnvFileStop.Waiting);

    private static string WordsOf(EnvFileStop stop) => stop switch
    {
        EnvFileStop.ChangedByHand => Strings.ChangedByHand,
        EnvFileStop.NotIgnored => Strings.GitDoesntIgnoreIt,
        EnvFileStop.FolderGone => Strings.FolderNotFound,
        EnvFileStop.FileDeleted => Strings.FileWasDeleted,
        EnvFileStop.Unreadable => Strings.CantReadIt,
        EnvFileStop.EnvironmentGone => Strings.EnvironmentIsGone,
        EnvFileStop.GitSavesIt => Strings.GitSavesIt,
        EnvFileStop.GitCantSay => Strings.GitDidntAnswer,
        EnvFileStop.Waiting => Strings.WaitsForASave,
        EnvFileStop.NotConfirmed => Strings.NotConfirmed,
        EnvFileStop.LeavesOut => Strings.SomeKeysLeftOut,
        EnvFileStop.NotKept => Strings.NotKeptHere,
        _ => Strings.CantWriteIt,
    };

    /// <summary>What the button beside a problem does, or null where the file follows by itself or its environment's button settles it.</summary>
    private static string? AnswerTo(EnvFileStop stop) => stop switch
    {
        EnvFileStop.ChangedByHand => Strings.SeeChanges,
        EnvFileStop.NotIgnored => Strings.AddToGitignore,
        EnvFileStop.FolderGone => Strings.FindIt,
        EnvFileStop.FileDeleted => Strings.PutItBack,
        EnvFileStop.Unreadable or EnvFileStop.GitSavesIt or EnvFileStop.GitCantSay or EnvFileStop.LeavesOut => Strings.SeeWhy,
        EnvFileStop.NotConfirmed => Strings.Choose,
        EnvFileStop.NotKept => Strings.KeepItUpToDate,
        EnvFileStop.Waiting or EnvFileStop.EnvironmentGone => null,
        _ => Strings.TryAgain,
    };

    // A file another question stands before can't be switched until that is answered.
    private static bool TakesAnother(EnvFileStop stop) =>
        stop is EnvFileStop.None or EnvFileStop.ChangedByHand or EnvFileStop.Unreadable or EnvFileStop.LeavesOut or EnvFileStop.EnvironmentGone;

    /// <summary>What else there is to know of a kept file, a line each.</summary>
    private static IEnumerable<string> NotesOf(ProjectFolder folder)
    {
        if (folder.IsBack)
        {
            yield return Strings.EnvIsStillThere;
        }

        if (folder.File is not { } file)
        {
            if (folder.Copies.Count > 0)
            {
                yield return CopiesOf(folder.Copies);
            }

            yield break;
        }

        switch (folder.Stop)
        {
            case EnvFileStop.CannotWrite when KeptEnvFiles.Words(file.Problem) is { Length: > 0 } why:
                yield return char.ToUpper(why[0], CultureInfo.CurrentCulture) + why[1..] + ".";
                break;

            case EnvFileStop.LeavesOut when file.IsBehind:
                yield return Strings.EnvHasOldValues;
                break;

            case EnvFileStop.EnvironmentGone:
                yield return Strings.EnvironmentIsGoneWhy;
                break;

            case EnvFileStop.NotKept:
                yield return Strings.NotKeptWhy;
                break;
        }

        if (folder.Stop == EnvFileStop.None)
        {
            foreach (var left in file.LeftOut)
            {
                yield return LeftOut(left);
            }
        }

        foreach (var other in file.Overrides)
        {
            yield return UseText.OverridesEnv(Shown(other.File), Named(other.Names));
        }

        if (file.UsingOthers.Count > 0)
        {
            yield return UseText.UsesOtherKeys(Named(file.UsingOthers));
        }

        if (file.NewPrivateKeys.Count > 0)
        {
            yield return UseText.PrivateKeyInIt(Named(file.NewPrivateKeys));
        }

        if (file.EditedCopies.Count > 0)
        {
            yield return CopiesOf(file.EditedCopies);
        }
    }

    private static IEnumerable<string> NamesOf(KeptEnvState? file) => file is null ? []
        : [.. file.LeftOut.Select(left => left.Name), .. file.Overrides.SelectMany(other => other.Names.Append(other.File)), .. file.UsingOthers, .. file.NewPrivateKeys];

    private static string LeftOut(KeptEnvLeftOut left) => UseText.LeftOut(Shown(left.Name), EntryNameSanitizer.SanitizeProse(left.Reason.TrimEnd('.'), 512).Text);

    private static string CopiesOf(IReadOnlyList<string> copies) => KeptEnvFiles.Words([.. copies.Select(ShownPath.Of)]) + ".";

    private List<EnvironmentChoice> ChoicesFor(string path) => [.. _table.Environments.Where(_table.IsSaved).Select(environment => new EnvironmentChoice(
        Shown(environment),
        Folders.Any(folder => folder.Path == path && folder.Environment == environment),
        _table.NotIn(environment) is { Count: > 0 } lacks ? UseText.CountMissing(lacks.Count) : null,
        Changes.Command(() => Folders.FirstOrDefault(folder => folder.Path == path) is { } folder ? HoldAsync(folder, environment) : Task.CompletedTask)))];

    private ProjectFolderRow RowFor(ProjectFolder folder)
    {
        var kept = folder.KeepsFile;
        var stopped = kept && folder.Stop != EnvFileStop.None;
        var gone = folder.Stop == EnvFileStop.FolderGone;
        var path = kept ? FileIn(folder.Path) : ShownPath.Of(folder.Path);
        var saves = folder.Stop is EnvFileStop.FolderGone or EnvFileStop.NotKept || !kept;
        Func<Task> act = () => stopped || gone ? SettleAsync(folder) : AskKeepAsync(folder);
        var asksToUnlink = kept && !gone && folder.Stop != EnvFileStop.NotKept;

        return new ProjectFolderRow
        {
            Path = path,
            Icon = kept ? "file" : "folder",
            Environment = folder.Environment.Length > 0 ? Shown(folder.Environment) : Strings.Choose,
            Lacks = kept && !stopped && _table.NotIn(folder.Environment) is { Count: > 0 } lacks ? UseText.NotInIt(Named(lacks)) : null,
            OnDisk = kept && HoldsValues(folder) && IsProduction(folder.Environment) ? UseText.SecretsOnThisDisk(Shown(folder.Environment)) : null,
            Notes = [.. NotesOf(folder).Select(note => new ProjectFolderNote(note, WordsWith(NamesOf(folder.File))))],
            MachineWords = WordsWith([.. _table.Environments, .. _table.NotIn(folder.Environment)]),
            State = stopped ? WordsOf(folder.Stop) : kept ? Strings.UpToDate : gone ? Strings.FolderNotFound : Strings.EnvIsntKept,
            IsUpToDate = kept && !stopped,
            NeedsYou = kept && IsForYou(folder.Stop),
            ActionWords = stopped || gone ? AnswerTo(folder.Stop) : kept ? null : Strings.KeepItUpToDate,
            Act = saves ? Changes.Command(act) : new AsyncRelayCommand(act),
            Choices = kept && TakesAnother(folder.Stop) ? ChoicesFor(folder.Path) : [],
            ReadOnlyReason = Changes.ReadOnlyNote,
            ChoicesLabel = UseText.EnvironmentIn(path, Shown(folder.Environment)),
            KeepsFile = kept && folder.Stop != EnvFileStop.NotKept,
            MoreLabel = UseText.MoreFor(path),
            Stop = Changes.Command(() => AskStop(folder, unlinks: false)),
            Unlink = Changes.Command(() => asksToUnlink ? Asked(() => AskStop(folder, unlinks: true)) : UnlinkAsync(folder)),
            UnlinkWords = asksToUnlink ? Strings.UnlinkFolderAsks : Strings.UnlinkFolder,
        };

        static Task Asked(Action ask)
        {
            ask();
            return Task.CompletedTask;
        }
    }

    // The file has its environment's values, whether or not they are the latest; before it is confirmed or kept, nobody here can say.
    internal static bool HoldsValues(ProjectFolder folder) => folder.Stop is not (EnvFileStop.FolderGone or EnvFileStop.FileDeleted or EnvFileStop.NotConfirmed or EnvFileStop.NotKept or EnvFileStop.EnvironmentGone);

    private async Task SettleAsync(ProjectFolder folder)
    {
        switch (folder.Stop)
        {
            case EnvFileStop.ChangedByHand or EnvFileStop.Unreadable:
                await AskHandEditsAsync(folder, null).ConfigureAwait(true);
                break;

            case EnvFileStop.LeavesOut:
                AskWhatIsLeftOut(folder);
                break;

            case EnvFileStop.NotConfirmed:
                AskToConfirm(folder);
                break;

            case EnvFileStop.GitSavesIt or EnvFileStop.GitCantSay:
                AskAboutGit(folder);
                break;

            case EnvFileStop.NotKept:
                await AskKeepAsync(folder).ConfigureAwait(true);
                break;

            case EnvFileStop.FolderGone:
                if (_picker is not null && await _picker.PickDotEnvFolderAsync(null).ConfigureAwait(true) is { } moved
                    && Said(await _files.RelinkAsync(folder.Path, Path.GetFullPath(moved)).ConfigureAwait(true)))
                {
                    if (folder.KeepsFile)
                    {
                        SayWritten(moved, Strings.EnvIsUpToDate, null, null);
                    }
                }

                break;

            default:
                if (Said(await _files.FixAsync(folder).ConfigureAwait(true)))
                {
                    SayWritten(folder.Path, Strings.EnvIsUpToDate, null, null);
                }

                break;
        }
    }

    private async Task UnlinkAsync(ProjectFolder folder)
    {
        var done = await _files.UnlinkAsync(folder.Path).ConfigureAwait(true);

        if (Said(done.Problem))
        {
            // A file kept in a folder that is gone, or that this vault doesn't have on, has nothing to be put back to.
            _actions.Say(Strings.Unlinked, done.EditedCopies.Count > 0 ? CopiesOf(done.EditedCopies) : null, folder.KeepsFile || folder.Environment.Length == 0 ? null : ToastAction.Undo(() => _ = PutBackAsync()));
        }

        async Task PutBackAsync() => Said(await _files.LinkAsync(Project, folder.Path, folder.Environment).ConfigureAwait(true));
    }

    /// <summary>Asks whether a folder keeps a .env, with what Git would do with it.</summary>
    internal async Task AskKeepAsync(ProjectFolder folder)
    {
        var facts = await _files.LookAsync(folder.Path).ConfigureAwait(true);

        if (_disposed)
        {
            return;
        }

        IReadOnlyList<string> environments = [.. _table.Environments.Where(_table.IsSaved)];
        KeepFileViewModel? asked = null;
        Question = asked = new KeepFileViewModel(folder.Path, environments, environments.Contains(folder.Environment, StringComparer.Ordinal) ? folder.Environment : environments[0], facts, new AsyncRelayCommand(KeepAsync), Close);

        async Task KeepAsync()
        {
            var environment = asked!.Environment;

            // Nothing in the folder's own file is written over before keypaste has it.
            if (await _files.NeedsImportAsync(Project, folder.Path, environment).ConfigureAwait(true))
            {
                Close();
                await CheckFile(Path.Combine(folder.Path, FileName), environment).ConfigureAwait(true);
                return;
            }

            if (!Said(await _files.KeepAsync(Project, folder.Path, environment, new EnvFileKeep(facts.Git, asked is { OffersIgnore: true, IgnoresFirst: true })).ConfigureAwait(true)))
            {
                return;
            }

            Close();
            var lacks = _table.NotIn(environment);
            SayWritten(folder.Path, UseText.EnvHolds(Shown(environment)), lacks.Count > 0 ? UseText.NotInIt(Named(lacks)) + "." : Strings.KeypasteKeepsItUpToDate, null);
        }
    }

    private void AskStop(ProjectFolder folder, bool unlinks) => Question = new StopFileViewModel(
        unlinks ? UseText.UnlinkNamed(NameOf(folder.Path)) : UseText.StopUpdatingEnvIn(NameOf(folder.Path)),
        UseText.IfYouLeaveTheEnv(Shown(folder.Environment)),
        WordsWith([folder.Environment, NameOf(folder.Path)]),
        new AsyncRelayCommand(() => StopAsync(folder, unlinks, removeFile: false)),
        new AsyncRelayCommand(() => StopAsync(folder, unlinks, removeFile: true)),
        Close);

    private async Task StopAsync(ProjectFolder folder, bool unlinks, bool removeFile)
    {
        var stopped = await _files.StopAsync(folder.Path, removeFile).ConfigureAwait(true);

        if (!Said(stopped.Problem) || (unlinks && !Said((await _files.UnlinkAsync(folder.Path).ConfigureAwait(true)).Problem)))
        {
            return;
        }

        Close();
        _actions.Say(
            unlinks ? Strings.Unlinked : Strings.StoppedUpdatingEnv,
            string.Join(' ', ((string?[])[removeFile ? Strings.EnvRemoved : Strings.EnvIsStillThere, stopped.EditedCopies.Count > 0 ? CopiesOf(stopped.EditedCopies) : null]).OfType<string>()),
            ToastAction.Undo(() => _ = PutBackAsync()));

        async Task PutBackAsync() => Said(await _files.KeepAsync(Project, folder.Path, folder.Environment, new EnvFileKeep(folder.File?.Git ?? KeptEnvGit.Ignored) { Reader = folder.File?.Reader ?? KeptEnvReader.Any }).ConfigureAwait(true));
    }

    // Each with the programs that read the file alike, whose names are the same in every language.
    private static readonly (KeptEnvReader Reader, string Programs)[] _readers =
    [
        (KeptEnvReader.Expanding, "Vite, Next.js, dotenv-expand"),
        (KeptEnvReader.Literal, "dotenv, node --env-file, Docker Compose"),
        (KeptEnvReader.Python, "python-dotenv"),
        (KeptEnvReader.LiteralAndPython, "python-dotenv, Docker Compose"),
    ];

    /// <summary>Asks what becomes of the keys the file can't be given. What reads the file is asked once a folder, with what the folder suggests chosen.</summary>
    private void AskWhatIsLeftOut(ProjectFolder folder)
    {
        var file = folder.File!;
        List<KeptEnvLeftOut> left = [.. file.LeftOut.Where(each => file.Unanswered.Contains(each.Name, StringComparer.Ordinal))];
        List<string> lines = [.. left.Select(LeftOut)];
        KeptEnvReader? chosen = file.Suggestion?.Reader;
        List<EnvironmentChoice> readers = [];
        List<FileAnswer> answers = [Answer(folder.Path, Strings.LeaveThemOut, () => _files.GoWithoutAsync(folder))];

        if (file.IsBehind)
        {
            lines.Add(Strings.EnvHasOldValues);
        }

        if (file.Suggestion is { } found)
        {
            lines.Add(UseText.FolderUses(UseText.And([.. found.Readers.Select(Shown)])));
        }

        if (file.Reader == KeptEnvReader.Any && left.Exists(each => each.Form is KeptEnvFormProblem.Dollar or KeptEnvFormProblem.Backslash or KeptEnvFormProblem.Quotes))
        {
            var write = Changes.Command(() => AnsweredAsync(folder.Path, () => _files.WriteForAsync(folder.Path, chosen!.Value)), () => chosen is not null);
            answers.Add(new FileAnswer(Strings.WriteItForThat, write, IsFirst: true));
            readers.AddRange(_readers.Select(each => new EnvironmentChoice(each.Programs, each.Reader == chosen, null, new RelayCommand(() =>
            {
                chosen = each.Reader;

                foreach (var (choice, (reader, _)) in readers.Zip(_readers))
                {
                    choice.IsChosen = reader == chosen;
                }

                write.NotifyCanExecuteChanged();
            }))));
        }

        Question = new AskAboutFileViewModel(UseText.KeysLeftOutOfEnvIn(NameOf(folder.Path)), lines, WordsWith([NameOf(folder.Path), .. left.Select(each => each.Name)]), answers, Close) { Readers = readers };
    }

    /// <summary>Asks whether to go on with a file this computer doesn't remember the person choosing.</summary>
    private void AskToConfirm(ProjectFolder folder)
    {
        var file = folder.File!;
        var name = NameOf(folder.Path);
        var environment = Shown(folder.Environment);

        if (file is { Doubt: KeptEnvDoubt.OtherStage, FileStage: { } chosen })
        {
            Ask(
                UseText.WhichEnvironmentIn(name),
                UseText.OtherEnvironmentChosen(Shown(chosen), environment),
                [name, chosen, folder.Environment],
                folder.Path,
                (UseText.Use(environment), () => _files.ConfirmAsync(folder), false),
                (UseText.Use(Shown(chosen)), () => _files.HoldAsync(folder.Path, chosen), true));
            return;
        }

        Ask(
            UseText.GoOnWithEnvIn(name),
            file.Doubt == KeptEnvDoubt.OtherFolder ? UseText.OtherFolderHere(environment) : UseText.NoRecordOfIt(environment),
            [name, folder.Environment],
            folder.Path,
            (Strings.StopUpdatingIt, async () => (await _files.StopAsync(folder.Path, removeFile: false).ConfigureAwait(true)).Problem, true),
            (Strings.KeepItUpToDate, () => _files.ConfirmAsync(folder), false));
    }

    private void AskAboutGit(ProjectFolder folder)
    {
        var name = NameOf(folder.Path);
        var saves = folder.Stop == EnvFileStop.GitSavesIt;
        Ask(
            saves ? UseText.GitSavesEnvIn(name) : UseText.GitDidntSayIn(name),
            saves ? Strings.GitSavesItWhy : Strings.GitDidntSayWhy,
            [name, "git rm --cached .env"],
            folder.Path,
            (Strings.WriteItAnyway, () => _files.WriteAnywayAsync(folder), true),
            (Strings.TryAgain, () => _files.FixAsync(folder), false));
    }

    /// <summary>Asks something about a folder's file. The last answer is the one offered first; one that is saved in the vault is off while that is read-only.</summary>
    private void Ask(string question, string why, IReadOnlyList<string> machineWords, string path, params IReadOnlyList<(string Words, Func<Task<string?>> Act, bool Saves)> answers) =>
        Question = new AskAboutFileViewModel(question, [why], WordsWith(machineWords), [.. answers.Select((answer, at) => Answer(path, answer.Words, answer.Act, answer.Saves, at == answers.Count - 1))], Close);

    private FileAnswer Answer(string path, string words, Func<Task<string?>> act, bool saves = false, bool isFirst = false)
    {
        Func<Task> give = () => AnsweredAsync(path, act);
        return new(words, saves ? Changes.Command(give) : new AsyncRelayCommand(give), isFirst);
    }

    private async Task AnsweredAsync(string path, Func<Task<string?>> act)
    {
        if (Said(await act().ConfigureAwait(true)))
        {
            Close();
            SayWritten(path, Strings.EnvIsUpToDate, null, null);
        }
    }

    /// <summary>Shows what was changed by hand, and with an environment asked for, has the file hold it once that is settled.</summary>
    internal async Task AskHandEditsAsync(ProjectFolder folder, string? then)
    {
        if (await _files.HandEditsAsync(folder.Path).ConfigureAwait(true) is not { } changes || _disposed)
        {
            return;
        }

        HandEditsViewModel? asked = null;
        Question = asked = new HandEditsViewModel(
            _table,
            folder.Path,
            changes,
            then is null ? null : Shown(then),
            new AsyncRelayCommand(() => SettledAsync(take: false)),
            Changes.Command(() => SettledAsync(take: true), () => asked?.CanTake == true),
            Close);

        async Task SettledAsync(bool take)
        {
            var environment = asked!.Changes.Environment;

            if (!Said(await _files.SettleAsync(asked.Changes, take).ConfigureAwait(true)))
            {
                return;
            }

            Close();

            if (take)
            {
                _table.Reload();
            }

            Read();

            if (then is not null && Find(folder.Path) is { } settled)
            {
                await HoldAsync(settled, then).ConfigureAwait(true);
                return;
            }

            SayWritten(folder.Path, take ? UseText.TakenInto(Shown(environment)) : Strings.KeypastesValuesAreBack, Strings.EnvIsUpToDateSentence, null);
        }
    }

    /// <summary>Shows a file changed again while its changes are looked at as it is now, so the buttons do what is seen.</summary>
    private async Task SeeAgainAsync()
    {
        if (Question is not HandEditsViewModel { IsSettling: false } asked)
        {
            return;
        }

        var changes = await _files.HandEditsAsync(asked.Folder).ConfigureAwait(true);

        if (!ReferenceEquals(Question, asked) || asked.IsSettling)
        {
            return;
        }

        if (changes is null)
        {
            Close();
        }
        else
        {
            asked.Show(changes);
        }
    }

    /// <summary>Closes the question that is open, with any value it holds cleared.</summary>
    [RelayCommand]
    internal void Close()
    {
        var asked = Question as IDisposable;
        Question = null;
        asked?.Dispose();
    }
}
