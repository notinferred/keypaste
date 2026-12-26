using Keypaste.Core.AuditRecords;

namespace Keypaste.Core.Projects;

/// <summary>A folder on this computer that a project is linked to, and how the <c>.env</c> kept there stands.</summary>
/// <param name="Path">The folder, by its canonical path.</param>
/// <param name="Project">The project's name.</param>
/// <param name="Stage">The stage its file holds or last held, or null when it is gone.</param>
/// <param name="IsThere">Whether the folder is there.</param>
/// <param name="File">Its file, or null when none is kept.</param>
public sealed record KeptEnvFolder(string Path, string Project, string? Stage, bool IsThere, KeptEnvState? File)
{
    /// <summary>Whether a <c>.env</c> that was to go, and was only set aside as keypaste closed, is back in its place.</summary>
    public bool IsBack { get; init; }

    /// <summary>The folders beside a file that isn't kept with one that came out of its place, as <see cref="KeptEnvState.EditedCopies"/>.</summary>
    public IReadOnlyList<string> Copies { get; init; } = [];
}

// The folders a project is linked to, with or without a file: linking, unlinking, one that moved, and the file an import read.
public sealed partial class KeptEnvFiles
{
    /// <summary>The name of the file the folders' screens keep.</summary>
    public const string FileName = ".env";

    private volatile IReadOnlyList<KeptEnvFolder> _links = [];

    // The files a look put back since keypaste started, by path.
    private volatile IReadOnlyList<string> _putBack = [];

    /// <summary>Every linked folder whose project is in the vault, in the order they were linked, as last looked at.</summary>
    public IReadOnlyList<KeptEnvFolder> Folders
    {
        get
        {
            var states = _states;
            var files = states.Where(state => string.Equals(state.Name, FileName, PathIdentity.Comparison)).ToList();
            return
            [
                .. _links.Select(link => link with { File = files.Find(state => IsState(state, link.Path, FileName)) }).Select(link => link with { IsBack = link.File is null or { Status: KeptEnvStatus.NotKept } && IsBack(link.Path) }),

                // A vault from before the folder was linked doesn't have the link either.
                .. files.Where(state => state is { Status: KeptEnvStatus.NotKept, Project: not null } && !_links.Any(link => IsState(state, link.Path, FileName)))
                    .Select(state => new KeptEnvFolder(state.Folder, state.Project!, state.Stage, IsThere: true, state) { IsBack = IsBack(state.Folder) }),
            ];

            bool IsBack(string folder) => _putBack.Contains(Path.Combine(folder, FileName), StringComparer.Ordinal);
        }
    }

    /// <summary>Puts a file back that was to go when keypaste closed, for one keypaste doesn't keep.</summary>
    /// <returns>The folders beside it that still hold a copy.</returns>
    private IReadOnlyList<string> PutBackRemoved(string folder, string name)
    {
        var path = Path.Combine(folder, name);

        if (KeptEnvDisk.PutBackRemoved(folder, name, out var copies))
        {
            _putBack = [.. _putBack.Where(each => each != path), path];
        }
        else if (!File.Exists(path))
        {
            _putBack = [.. _putBack.Where(each => each != path)];
        }

        return copies;
    }

    /// <summary>Links a folder to a project, writing nothing in it.</summary>
    /// <param name="folder">The folder.</param>
    /// <param name="project">The project.</param>
    /// <param name="stage">The stage a file there would hold.</param>
    /// <returns>What came of it.</returns>
    public KeptEnvResult Link(string folder, string project, string stage)
    {
        ArgumentException.ThrowIfNullOrEmpty(folder);

        lock (_gate)
        {
            var path = PathIdentity.Canonical(folder);
            var refusal = Read() is not { } current ? _locked
                : !Directory.Exists(path) ? Words(KeptEnvDiskProblem.FolderGone)
                : !HasStage(current, project, stage) ? $"{project} has no environment {stage}"
                : OtherLinked(current, path, project);

            return refusal is not null ? new KeptEnvResult(false, refusal, null)
                : !_home.TryEnsureHomeId(out var id, out var problem) ? new KeptEnvResult(false, problem, null)
                : Links(id, (vault, links) => With(links, new KeptEnvLink(path, KeptEnvPlace.Ensure(vault, project, stage))));
        }
    }

    /// <summary>Unlinks a folder. A file kept there stays with the values it has.</summary>
    /// <param name="folder">The folder.</param>
    /// <returns>What came of it.</returns>
    public KeptEnvResult Unlink(string folder)
    {
        lock (_gate)
        {
            var path = PathIdentity.Canonical(folder);

            if (Read() is not { } current)
            {
                return new KeptEnvResult(false, _locked, null);
            }

            var off = _states.Any(state => IsState(state, path, FileName)) ? TurnOff(path, FileName, removeFile: false) : new KeptEnvResult(true, string.Empty, null);
            return !off.Done ? off : Links(current.Home, (_, links) => [.. links.Where(link => !link.IsAt(path))]) with { EditedCopies = off.EditedCopies };
        }
    }

    /// <summary>Says a folder that isn't there was moved to another place; a file kept in it is known for what it holds, an edit by hand in it included.</summary>
    /// <param name="folder">Where it was.</param>
    /// <param name="moved">Where it is.</param>
    /// <returns>What came of it.</returns>
    public KeptEnvResult Move(string folder, string moved)
    {
        ArgumentException.ThrowIfNullOrEmpty(moved);

        lock (_gate)
        {
            var from = PathIdentity.Canonical(folder);
            var to = PathIdentity.Canonical(moved);

            if (Read() is not { } current)
            {
                return new KeptEnvResult(false, _locked, null);
            }

            if (Directory.Exists(from))
            {
                return new KeptEnvResult(false, "the folder is still where it was", null);
            }

            var link = current.Links.FirstOrDefault(each => each.IsAt(from));
            var choice = Find(current, from, FileName);
            var project = (link?.Place ?? choice?.Place)?.ProjectName(current.Snapshot);

            if (!Directory.Exists(to) || project is null)
            {
                return new KeptEnvResult(false, project is null ? _notKept : Words(KeptEnvDiskProblem.FolderGone), null);
            }

            if (current.Links.Any(each => each.IsAt(to)) || current.Choices.Any(each => each.IsAt(to, FileName)) || OtherLinked(current, to, project) is not null)
            {
                return new KeptEnvResult(false, "that folder is already linked", null);
            }

            byte[]? bytes = null;
            var path = string.Empty;

            if (choice is not null && (KeptEnvDisk.Locate(to, FileName, out path) is not KeptEnvDiskProblem.None and var problem || (problem = KeptEnvDisk.Read(path, out bytes)) != KeptEnvDiskProblem.None))
            {
                return new KeptEnvResult(false, Words(problem), StateOf(choice));
            }

            if (choice is not null && !Log(person, EnvFileAct.On, true, Path.Combine(to, FileName), project, choice.Place.Names(current.Snapshot)?.Stage ?? _noStage, []))
            {
                return new KeptEnvResult(false, Words(KeptEnvDiskProblem.NotLogged), StateOf(choice));
            }

            var there = choice is null ? null : choice with { Folder = to };
            var saved = save(vault =>
                KeptEnvChoices.WriteLinks(vault, current.Home, [.. KeptEnvChoices.ReadLinks(vault, current.Home).Select(each => each.IsAt(from) ? each with { Folder = to } : each)])
                | (there is not null && KeptEnvChoices.Write(vault, current.Home, [.. KeptEnvChoices.Read(vault, current.Home).Select(each => each.IsAt(from, FileName) ? there : each)])));

            if (!saved.Holds)
            {
                LogFailure(choice is not null, person, EnvFileAct.On, Path.Combine(to, FileName), project, _noStage, []);
                return new KeptEnvResult(false, saved.Reason, null);
            }

            if (there is not null)
            {
                var mark = StoredMark(from, FileName);
                _marks.Set(from, FileName, null);

                if (mark is { Next: null })
                {
                    KeptEnvDisk.ClearLeftovers(path, now: true, copy => IsKeypastes(current.Key, mark, copy), out _);
                    _marks.Set(to, FileName, Moved(current, mark, to, bytes));
                }

                _states = [.. _states.Where(state => !IsState(state, from, FileName))];
            }

            Follow();
            return there is not null ? Settled(there) : new KeptEnvResult(true, string.Empty, null);
        }
    }

    /// <summary>Removes the file an import read and links its folder: only while the file holds what was read, and only when the stage has every value in it.</summary>
    /// <param name="folder">The folder.</param>
    /// <param name="project">The project.</param>
    /// <param name="stage">The stage that got its values.</param>
    /// <param name="read">The SHA-256 of what was read.</param>
    /// <returns>What came of it.</returns>
    public KeptEnvResult RemoveImported(string folder, string project, string stage, byte[] read)
    {
        ArgumentNullException.ThrowIfNull(read);

        lock (_gate)
        {
            var at = PathIdentity.Canonical(folder);

            if (Read() is not { } current)
            {
                return new KeptEnvResult(false, _locked, null);
            }

            byte[]? bytes = null;

            if (KeptEnvDisk.Locate(at, FileName, out var path) is not KeptEnvDiskProblem.None and var problem || (problem = KeptEnvDisk.Read(path, out bytes)) != KeptEnvDiskProblem.None)
            {
                return new KeptEnvResult(false, Words(problem), null);
            }

            if (bytes is null || !SHA256.HashData(bytes).AsSpan().SequenceEqual(read))
            {
                return new KeptEnvResult(false, ChangedSinceRead, null);
            }

            if (!HasEveryValue(current, KeptEnvPlace.Find(current.Snapshot, project, stage), project, stage, bytes, out var lacks))
            {
                return new KeptEnvResult(false, $"{lacks} in the file isn't in {project}/{stage}, so the file stays", null);
            }

            if (OtherLinked(current, at, project) is { } refusal)
            {
                return new KeptEnvResult(false, refusal, null);
            }

            if (!HasStage(current, project, stage))
            {
                return new KeptEnvResult(false, $"{project} has no environment {stage}", null);
            }

            if (!_home.TryEnsureHomeId(out var id, out var noHome))
            {
                return new KeptEnvResult(false, noHome, null);
            }

            var file = Path.Combine(at, FileName);
            var choice = Find(current, at, FileName);
            var isRemembered = choice is not null || StoredMark(at, FileName) is not null;

            if (isRemembered && !Log(person, EnvFileAct.Off, true, file, project, stage, []))
            {
                return new KeptEnvResult(false, Words(KeptEnvDiskProblem.NotLogged), null);
            }

            // Saved before the file goes, so a refused save leaves the file and its record as they are.
            IReadOnlyList<KeptEnvChoice> choices = [];
            IReadOnlyList<KeptEnvLink> links = [];
            var saved = save(vault =>
            {
                choices = KeptEnvChoices.Read(vault, id);
                links = KeptEnvChoices.ReadLinks(vault, id);
                return (choice is not null && KeptEnvChoices.Write(vault, id, [.. choices.Where(each => !each.IsAt(at, FileName))]))
                    | KeptEnvChoices.WriteLinks(vault, id, With(links, new KeptEnvLink(at, KeptEnvPlace.Ensure(vault, project, stage))));
            });

            if (!saved.Holds)
            {
                LogFailure(isRemembered, person, EnvFileAct.Off, file, project, stage, []);
                return new KeptEnvResult(false, saved.Reason, null);
            }

            var logged = false;
            var removed = KeptEnvDisk.Remove(path, bytes, () => (logged = Log(person, EnvFileAct.Remove, true, file, project, stage, [])) ? KeptEnvDiskProblem.None : KeptEnvDiskProblem.NotLogged, Delete, out var left);

            if (removed != KeptEnvDiskProblem.None)
            {
                LogFailure(logged, person, EnvFileAct.Remove, file, project, stage, []);
                var reason = removed == KeptEnvDiskProblem.ChangedMeanwhile ? ChangedSinceRead : left is null ? Words(removed) : NotRemoved(left);

                if (choice is not null)
                {
                    return NotRemoved(choice, path, removed, reason, project, stage, vault => KeptEnvChoices.Write(vault, id, choices) | KeptEnvChoices.WriteLinks(vault, id, links));
                }

                LogFailure(isRemembered, person, EnvFileAct.Off, file, project, stage, []);

                // Through its link the next look finds a file that isn't back.
                if (left is null)
                {
                    Links(id, (_, _) => links);
                }
                else
                {
                    Follow();
                }

                return new KeptEnvResult(false, reason, null) { IsStillThere = IsStillThere(removed, path) };
            }

            var copies = isRemembered ? ClearCopies(at, FileName, current.Key) : [];

            if (isRemembered)
            {
                _marks.Set(at, FileName, null);
                _states = [.. _states.Where(state => !IsState(state, at, FileName))];
            }

            Follow();
            return new KeptEnvResult(true, string.Empty, null) { EditedCopies = copies };
        }
    }

    /// <summary>Why a file an import read isn't removed or written over: it changed since.</summary>
    public const string ChangedSinceRead = ".env changed since keypaste read it, so it stays. Import it again to take what’s new.";

    /// <summary>Whether a stage has every value of a file, each read as the import reads it, a value cut at a <c>#</c> either way.</summary>
    private bool HasEveryValue(Current current, KeptEnvPlace? place, string project, string stage, byte[] bytes, out string lacks)
    {
        lacks = "a line";

        if (!DotEnv.TryDecode(bytes, out var text, out _) || !DotEnv.TryParse(text, out var document) || document.Problems.Count > 0 || EnvImport.Refused(document).Count > 0)
        {
            return false;
        }

        var values = ValuesOf(current, place, project, stage);

        if (document.Variables.FirstOrDefault(variable => values.ByName.GetValueOrDefault(variable.Key)?.Value is not { } held || (held != variable.Value && held != variable.Whole)) is not { } missing)
        {
            return true;
        }

        lacks = missing.Key;
        return false;
    }

    /// <summary>The mark of a file whose folder moved: what it holds is known by the marks it had where it was.</summary>
    private static KeptEnvMark Moved(Current current, KeptEnvMark mark, string to, byte[]? bytes)
    {
        var folder = FolderIdentity.Of(to);
        var there = mark with { Folder = to, FolderNumber = folder?.Number ?? 0, FolderBorn = folder?.Born, File = null, Values = [], Copies = [] };

        if (current.Key is not { } key || bytes is null || mark.Place is not { } place)
        {
            return there with { Place = bytes is null ? null : mark.Place };
        }

        return there with
        {
            File = string.Equals(mark.File, KeptEnvMarks.OfFile(key, mark.Folder, mark.Name, bytes), StringComparison.Ordinal) ? KeptEnvMarks.OfFile(key, to, mark.Name, bytes) : null,
            Values = !TryParse(bytes, mark.Reader, out var text, out _) ? [] : text!.Values
                .Where(each => mark.Values.GetValueOrDefault(each.Key) is { } was && string.Equals(was, KeptEnvMarks.OfValue(key, mark.Folder, mark.Name, place.StageId, each.Key, each.Value), StringComparison.Ordinal))
                .ToDictionary(each => each.Key, each => KeptEnvMarks.OfValue(key, to, mark.Name, place.StageId, each.Key, each.Value), StringComparer.Ordinal),
        };
    }

    private static bool HasStage(Current current, string project, string stage) =>
        current.Snapshot.Entries.Any(entry => !entry.IsInReservedGroup && entry.IsTaggedInto(project, stage));

    /// <summary>Why another project's folder can't be linked, or null. A project no longer in the vault holds none.</summary>
    private static string? OtherLinked(Current current, string path, string project) =>
        current.Links.Where(link => link.IsAt(path)).Select(link => link.Place)
            .Concat(current.Choices.Where(choice => string.Equals(choice.Folder, path, PathIdentity.Comparison)).Select(choice => choice.Place))
            .Select(place => place.ProjectName(current.Snapshot))
            .FirstOrDefault(name => name is not null && !string.Equals(name, project, StringComparison.Ordinal)) is { } other ? $"this folder is already linked to {other}" : null;

    /// <summary>The links with one put in, where its folder was if it was linked.</summary>
    private static IReadOnlyList<KeptEnvLink> With(IReadOnlyList<KeptEnvLink> links, KeptEnvLink link) =>
        links.Any(each => each.IsAt(link.Folder)) ? [.. links.Select(each => each.IsAt(link.Folder) ? link : each)] : [.. links, link];

    /// <summary>What Git would do with a folder's file, asked before one is written there.</summary>
    /// <param name="folder">The folder.</param>
    /// <param name="isInHistory">Whether a commit holds one already, or null when Git couldn't say.</param>
    /// <returns>How far Git would take it.</returns>
    public KeptEnvGit GitIn(string folder, out bool? isInHistory)
    {
        var path = Path.Combine(PathIdentity.Canonical(folder), FileName);
        isInHistory = GitIgnore.InHistory(path, git);
        return GitOf(path);
    }

    private KeptEnvResult Links(string id, Func<Vault, IReadOnlyList<KeptEnvLink>, IReadOnlyList<KeptEnvLink>> change)
    {
        var saved = save(vault => KeptEnvChoices.WriteLinks(vault, id, change(vault, KeptEnvChoices.ReadLinks(vault, id))));
        Follow();
        return saved.Holds ? new KeptEnvResult(true, string.Empty, null) : new KeptEnvResult(false, saved.Reason, null);
    }

    /// <summary>Reads the linked folders again.</summary>
    private void Follow(Current? read = null)
    {
        if ((read ?? Read()) is { } current)
        {
            _links = [.. current.Links.Concat(current.Choices.Where(choice => string.Equals(choice.Name, FileName, PathIdentity.Comparison) && !current.Links.Any(link => link.IsAt(choice.Folder))).Select(choice => new KeptEnvLink(choice.Folder, choice.Place)))
                .Select(link => (link, Project: link.Place.ProjectName(current.Snapshot)))
                .Where(each => each.Project is not null)
                .Select(each => new KeptEnvFolder(each.link.Folder, each.Project!, each.link.Place.Names(current.Snapshot)?.Stage, Directory.Exists(each.link.Folder), null)
                {
                    Copies = current.Choices.Any(choice => choice.IsAt(each.link.Folder, FileName)) ? [] : PutBackRemoved(each.link.Folder, FileName),
                })];
        }
    }
}
