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
    private static string WordsOf(EnvFileStop stop) => stop switch
    {
        EnvFileStop.ChangedByHand => Strings.ChangedByHand,
        EnvFileStop.NotIgnored => Strings.GitDoesntIgnoreIt,
        EnvFileStop.FolderGone => Strings.FolderNotFound,
        EnvFileStop.FileDeleted => Strings.FileWasDeleted,
        _ => Strings.CantWriteIt,
    };

    private static string AnswerTo(EnvFileStop stop) => stop switch
    {
        EnvFileStop.ChangedByHand => Strings.SeeChanges,
        EnvFileStop.NotIgnored => Strings.AddToGitignore,
        EnvFileStop.FolderGone => Strings.FindIt,
        EnvFileStop.FileDeleted => Strings.PutItBack,
        _ => Strings.TryAgain,
    };

    private List<EnvironmentChoice> ChoicesFor(string path) => [.. _table.Environments.Select(environment => new EnvironmentChoice(
        Shown(environment),
        Folders.Any(folder => folder.Path == path && folder.Environment == environment),
        _table.NotIn(environment) is { Count: > 0 } lacks ? UseText.CountMissing(lacks.Count) : null,
        new AsyncRelayCommand(() => Folders.FirstOrDefault(folder => folder.Path == path) is { } folder ? HoldAsync(folder, environment) : Task.CompletedTask)))];

    private ProjectFolderRow RowFor(ProjectFolder folder)
    {
        var kept = folder.KeepsFile;
        var stopped = kept && folder.Stop != EnvFileStop.None;
        var gone = folder.Stop == EnvFileStop.FolderGone;
        var path = kept ? FileIn(folder.Path) : ShownPath.Of(folder.Path);
        var asksToUnlink = kept && !gone;

        return new ProjectFolderRow
        {
            Path = path,
            Icon = kept ? "file" : "folder",
            Environment = Shown(folder.Environment),
            Lacks = kept && !stopped && _table.NotIn(folder.Environment) is { Count: > 0 } lacks ? UseText.NotInIt(Named(lacks)) : null,
            OnDisk = kept && IsProduction(folder.Environment) ? UseText.SecretsOnThisDisk(Shown(folder.Environment)) : null,
            MachineWords = WordsWith([.. _table.Environments, .. _table.NotIn(folder.Environment)]),
            State = stopped ? WordsOf(folder.Stop) : kept ? Strings.UpToDate : Strings.EnvIsntKept,
            IsUpToDate = kept && !stopped,
            NeedsYou = stopped,
            ActionWords = stopped ? AnswerTo(folder.Stop) : kept ? null : Strings.KeepItUpToDate,
            Act = new AsyncRelayCommand(() => stopped ? SettleAsync(folder) : AskKeepAsync(folder)),
            Choices = kept && !gone ? ChoicesFor(folder.Path) : [],
            ChoicesLabel = UseText.EnvironmentIn(path, Shown(folder.Environment)),
            KeepsFile = kept,
            MoreLabel = UseText.MoreFor(path),
            Stop = new RelayCommand(() => AskStop(folder, unlinks: false)),
            Unlink = new AsyncRelayCommand(() => asksToUnlink ? Asked(() => AskStop(folder, unlinks: true)) : UnlinkAsync(folder)),
            UnlinkWords = asksToUnlink ? Strings.UnlinkFolderAsks : Strings.UnlinkFolder,
        };

        static Task Asked(Action ask)
        {
            ask();
            return Task.CompletedTask;
        }
    }

    private async Task SettleAsync(ProjectFolder folder)
    {
        switch (folder.Stop)
        {
            case EnvFileStop.ChangedByHand:
                await AskHandEditsAsync(folder, null).ConfigureAwait(true);
                break;

            case EnvFileStop.FolderGone:
                if (_picker is not null && await _picker.PickDotEnvFolderAsync(null).ConfigureAwait(true) is { } moved
                    && Said(await _files.RelinkAsync(Project, folder.Path, Path.GetFullPath(moved)).ConfigureAwait(true)))
                {
                    _actions.Say(Strings.EnvIsUpToDate, null, null);
                }

                break;

            default:
                if (Said(await _files.FixAsync(Project, folder.Path).ConfigureAwait(true)))
                {
                    _actions.Say(Strings.EnvIsUpToDate, null, null);
                }

                break;
        }
    }

    private async Task UnlinkAsync(ProjectFolder folder)
    {
        var allowed = AllowedIn(folder.Path);
        var linked = IsLinked(folder.Path);

        if (await TakenOutAsync(folder, allowed).ConfigureAwait(true))
        {
            _actions.Say(Strings.Unlinked, null, ToastAction.Undo(() => _ = PutBackAsync()));
        }

        async Task PutBackAsync()
        {
            if (!linked || Said(await _files.LinkAsync(Project, folder.Path, folder.Environment).ConfigureAwait(true)))
            {
                Said(await _seal.GiveBackAsync(allowed).ConfigureAwait(true));
            }
        }
    }

    // What the computer allows goes first, so a folder that stays linked over a problem still loads nothing.
    private async Task<bool> TakenOutAsync(ProjectFolder folder, IReadOnlyList<FolderAllowance> allowed) =>
        Said(await _seal.TakeBackAsync(allowed).ConfigureAwait(true))
        && (!IsLinked(folder.Path) || Said(await _files.UnlinkAsync(Project, folder.Path).ConfigureAwait(true)));

    /// <summary>Asks whether a folder keeps a .env, with what Git would do with it.</summary>
    internal async Task AskKeepAsync(ProjectFolder folder)
    {
        var facts = await _files.LookAsync(folder.Path).ConfigureAwait(true);

        if (_disposed)
        {
            return;
        }

        KeepFileViewModel? asked = null;
        Question = asked = new KeepFileViewModel(folder.Path, _table.Environments, folder.Environment, facts, new AsyncRelayCommand(KeepAsync), Close);

        async Task KeepAsync()
        {
            var environment = asked!.Environment;

            if (!Said(await _files.KeepAsync(Project, folder.Path, environment, asked is { OffersIgnore: true, IgnoresFirst: true }).ConfigureAwait(true)))
            {
                return;
            }

            Close();
            var lacks = _table.NotIn(environment);
            _actions.Say(UseText.EnvHolds(Shown(environment)), lacks.Count > 0 ? UseText.NotInIt(Named(lacks)) + "." : Strings.KeypasteKeepsItUpToDate, null);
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
        IReadOnlyList<FolderAllowance> allowed = unlinks ? AllowedIn(folder.Path) : [];

        if (!Said(await _files.StopAsync(Project, folder.Path, removeFile).ConfigureAwait(true))
            || (unlinks && !await TakenOutAsync(folder, allowed).ConfigureAwait(true)))
        {
            return;
        }

        Close();
        _actions.Say(
            unlinks ? Strings.Unlinked : Strings.StoppedUpdatingEnv,
            removeFile ? Strings.EnvRemoved : Strings.EnvIsStillThere,
            ToastAction.Undo(() => _ = PutBackAsync()));

        async Task PutBackAsync()
        {
            if (Said(await _files.KeepAsync(Project, folder.Path, folder.Environment, ignoreInGit: false).ConfigureAwait(true)))
            {
                Said(await _seal.GiveBackAsync(allowed).ConfigureAwait(true));
            }
        }
    }

    /// <summary>Shows what was changed by hand, and with an environment asked for, has the file hold it once that is settled.</summary>
    internal async Task AskHandEditsAsync(ProjectFolder folder, string? then)
    {
        var edits = await _files.HandEditsAsync(Project, folder.Path).ConfigureAwait(true);

        if (_disposed)
        {
            foreach (var edit in edits)
            {
                edit.Dispose();
            }

            return;
        }

        Question = new HandEditsViewModel(
            _table,
            folder,
            edits,
            then is null ? null : Shown(then),
            new AsyncRelayCommand(() => SettledAsync(take: false)),
            new AsyncRelayCommand(() => SettledAsync(take: true)),
            Close);

        async Task SettledAsync(bool take)
        {
            if (!Said(await _files.SettleAsync(Project, folder.Path, take).ConfigureAwait(true)))
            {
                return;
            }

            Close();

            if (take)
            {
                _table.Reload();
            }

            if (then is not null && Folders.FirstOrDefault(held => PathIdentity.SameFile(held.Path, folder.Path)) is { } settled)
            {
                await HoldAsync(settled, then).ConfigureAwait(true);
                return;
            }

            _actions.Say(take ? UseText.TakenInto(Shown(folder.Environment)) : Strings.KeypastesValuesAreBack, Strings.EnvIsUpToDateSentence, null);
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
