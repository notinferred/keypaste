using System.Runtime.ExceptionServices;
using System.Text.RegularExpressions;
using Keypaste.Core.Agents;
using Keypaste.Core.Audit;
using Keypaste.Core.AuditRecords;
using Keypaste.Core.Home;
using Keypaste.Core.Processes;

namespace Keypaste.Core.Projects;

/// <summary>
/// The project folders whose <c>.env</c> keypaste keeps up to date from one open vault: which they are, how each stands, and what the
/// person can do with one. The secrets are on the disk there, unencrypted, for as long as a folder is on.
/// </summary>
/// <remarks>
/// A file is written only from a vault that matches its own file, and never over a change made by hand. Every call reads the disk and may
/// run Git, so a window calls from another thread; <see cref="States"/> alone answers at once.
/// </remarks>
/// <param name="home">The keypaste home, as <see cref="KeypasteHome.Resolve"/> takes it.</param>
/// <param name="identity">The vault.</param>
/// <param name="open">The open vault, or null once it is locked.</param>
/// <param name="save">Runs an edit on the open vault and saves it.</param>
/// <param name="log">Appends a line to the log; nothing is written to a folder when it can't.</param>
/// <param name="git">What runs Git.</param>
/// <param name="clock">What expiry is judged against.</param>
/// <param name="person">The app, for the lines about what the person pressed.</param>
/// <param name="session">The unlocked session, or null.</param>
public sealed partial class KeptEnvFiles(
    string? home, VaultIdentity identity, Func<Vault?> open, Func<Func<Vault, bool>, AgentSave> save, Func<AuditRecord, bool> log,
    IProcessRunner git, TimeProvider clock, AuditClient person, string? session = null)
{
    private const string _locked = "the vault is locked, or has a change that isn't saved yet";
    private const string _notKept = "keypaste doesn't keep this file";
    private const string _noProject = "a project no longer in the vault";
    private const string _noStage = "a stage no longer in it";
    private const string _heldGone = "the environment these changes belong to is no longer in the vault";
    private const string _editedSince = "the file changed again since it was shown";

    /// <summary>The ends of names no program reads values from.</summary>
    private static readonly string[] _templates = [".example", ".sample", ".template", ".dist", ".defaults", ".bak"];

    private readonly AgentRulesFile _home = AgentRulesFile.For(home, identity);
    private readonly KeptEnvMarks _marks = KeptEnvMarks.For(home, identity);
    private readonly Lock _gate = new();
    private readonly Dictionary<string, (DateTime Written, long Length)> _seen = new(StringComparer.Ordinal);
    private volatile IReadOnlyList<KeptEnvState> _states = [];
    private bool _waits;

    /// <summary>What deletes a file that is to go, which a test has fail.</summary>
    internal Action<string> Delete { get; init; } = File.Delete;

    /// <summary>How each folder's file stood when last looked at.</summary>
    public IReadOnlyList<KeptEnvState> States => _states;

    /// <summary>How many files on this computer a vault keeps, which its marks tell while it is locked too.</summary>
    /// <param name="home">The keypaste home.</param>
    /// <param name="vault">The vault.</param>
    /// <returns>How many.</returns>
    public static int CountKept(string? home, VaultIdentity vault) => KeptEnvMarks.For(home, vault).Read().Count;

    /// <summary>Brings every file up to date that can be, and says how each stands.</summary>
    /// <returns>The states, those last known when the vault is locked. An error nobody foresaw is thrown once every state is known.</returns>
    public IReadOnlyList<KeptEnvState> Refresh()
    {
        lock (_gate)
        {
            try
            {
                if (_home.HomeId() is { } id && open() is { } vault)
                {
                    var choices = KeptEnvChoices.Read(vault, id);
                    var unknown = _marks.Read().Where(mark => !choices.Any(choice => choice.IsAt(mark.Folder, mark.Name))).ToList();
                    var hasFolders = choices.Count + unknown.Count + KeptEnvChoices.ReadLinks(vault, id).Count > 0;
                    var current = hasFolders ? Read() : null;
                    List<KeptEnvState> states = [];
                    ExceptionDispatchInfo? failure = null;
                    _waits = hasFolders && current is null;
                    Follow(current);

                    foreach (var choice in choices)
                    {
                        try
                        {
                            states.Add(current is null ? StateOf(choice) with { Status = KeptEnvStatus.Waiting } : Pass(current, choice, AuditClient.Itself));
                        }
                        catch (Exception ex) when (ex is not ObjectDisposedException)
                        {
                            // The other folders still get theirs, and none is left saying it is up to date.
                            failure ??= ExceptionDispatchInfo.Capture(ex);
                            states.Add(StateOf(choice) with { Status = KeptEnvStatus.CannotWrite, Problem = KeptEnvDiskProblem.Failed });
                        }
                    }

                    states.AddRange(unknown.Select(mark => NotKept(mark, current) with { EditedCopies = PutBackRemoved(mark.Folder, mark.Name) }));
                    _states = states;
                    failure?.Throw();
                }
            }
            catch (ObjectDisposedException)
            {
                // Locked meanwhile: the files wait for the next unlock.
            }

            return _states;
        }
    }

    /// <summary>Whether a file on the disk isn't as it was last seen, or waits for the vault's save; cheap enough to ask every few seconds.</summary>
    /// <returns>Whether <see cref="Refresh"/> has something to look at.</returns>
    public bool LooksChanged()
    {
        lock (_gate)
        {
            return _waits || _states.Any(state => state.Status == KeptEnvStatus.Waiting || (state.Status != KeptEnvStatus.NotKept && Stamp(state.Folder, state.Name) != _seen.GetValueOrDefault(Path.Combine(state.Folder, state.Name))));
        }
    }

    /// <summary>What turning a file on would do. Nothing is written.</summary>
    /// <param name="folder">The project's folder.</param>
    /// <param name="name">The file's name, <c>.env</c> or one starting with <c>.env.</c>.</param>
    /// <param name="project">The project.</param>
    /// <param name="stage">The stage it holds.</param>
    /// <returns>What the person is shown first.</returns>
    public KeptEnvPreview Preview(string folder, string name, string project, string stage) => Preview(folder, name, project, stage, imported: null);

    private KeptEnvPreview Preview(string folder, string name, string project, string stage, byte[]? imported)
    {
        ArgumentException.ThrowIfNullOrEmpty(folder);
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(project);
        ArgumentNullException.ThrowIfNull(stage);

        lock (_gate)
        {
            var preview = new KeptEnvPreview(PathIdentity.Canonical(folder), name, project, stage);

            if (!IsName(name))
            {
                return preview with { Refusal = "the file's name is .env, or starts with .env. as .env.local does" };
            }

            if (Read() is not { } current)
            {
                return preview with { Refusal = _locked };
            }

            if (!HasStage(current, project, stage))
            {
                return preview with { Refusal = $"{project} has no environment {stage}" };
            }

            var here = current.Choices.Where(choice => string.Equals(choice.Folder, preview.Folder, PathIdentity.Comparison)).ToList();

            if (here.Select(choice => choice.Place.ProjectName(current.Snapshot)).FirstOrDefault(held => held is not null && !string.Equals(held, project, StringComparison.Ordinal)) is { } other)
            {
                return preview with { HeldBy = other, Refusal = $"this folder already holds {other}" };
            }

            if (OtherLinked(current, preview.Folder, project) is { } linked)
            {
                return preview with { Refusal = linked };
            }

            // A file of a project no longer in the vault is kept for nobody, so this one's takes its place.
            if (here.Exists(choice => choice.IsAt(preview.Folder, name) && choice.Place.ProjectName(current.Snapshot) is not null))
            {
                return preview with { Refusal = "keypaste already keeps this file" };
            }

            var places = new ProjectPlaces(ProjectRecordText.Parse(current.Snapshot.Records));

            if (_marks.AnotherVaultKeeps(preview.Folder, project => places.Find(places.KeyOf(project)) is not null))
            {
                return preview with { Refusal = "another vault on this computer already keeps a file in this folder" };
            }

            var problem = KeptEnvDisk.Locate(preview.Folder, name, out var path);
            byte[]? bytes = null;

            if (problem != KeptEnvDiskProblem.None || (problem = KeptEnvDisk.Read(path, out bytes)) != KeptEnvDiskProblem.None)
            {
                return preview with { Refusal = Words(problem) };
            }

            var place = KeptEnvPlace.Find(current.Snapshot, project, stage);
            var values = ValuesOf(current, place, project, stage);
            var text = KeptEnvText.Empty;

            if (bytes is not null && !TryParse(bytes, KeptEnvReader.Any, out text, out var unreadable))
            {
                return preview with { FileExists = true, Refusal = $"the folder's {name} can't be read: {unreadable}" };
            }

            var isImported = imported is not null && bytes is not null && SHA256.HashData(bytes).AsSpan().SequenceEqual(imported) && HasEveryValue(current, place, project, stage, bytes, out _);
            IReadOnlyList<string> toImport = isImported ? [] : [.. Compare(current, place, text!, values, mark: null, project, stage).Select(row => row.Name)];
            var next = text!.With(Lines(values, KeptEnvReader.Any, mark: null), KeptEnvReader.Any, [], out var unwritten, out _);
            var leftOut = LeftOut(values, unwritten);

            return preview with
            {
                FileExists = bytes is not null,
                Imported = isImported ? bytes : null,
                NeedsImport = toImport,
                Refusal = toImport.Count == 0 ? string.Empty : $"the folder's {name} holds values {project}/{stage} doesn't have: {string.Join(", ", toImport)}",
                Git = GitOf(path),
                InGitHistory = GitIgnore.InHistory(path, git),
                SyncedBy = SyncedFolder.Of(preview.Folder),
                IsProtectedStage = EnvProfileNames.IsProtected(stage),
                Names = [.. next.Names],
                Missing = [.. values.Missing],
                LeftOut = leftOut,
                Losing = [.. leftOut.Select(each => each.Name).Where(text.Values.ContainsKey)],
                Suggestion = Suggest(preview.Folder, values, leftOut),
                UsingOthers = UsingOthers(values),
                PrivateKeys = [.. next.Names.Where(each => values.ByName.GetValueOrDefault(each)?.IsPrivateKey == true)],
                Overrides = OverridesOf(preview.Folder, name, next),
            };
        }
    }

    /// <summary>Turns a file on as the person was shown it, and writes it.</summary>
    /// <param name="shown">What <see cref="Preview(string, string, string, string)"/> said, which the person went on with.</param>
    /// <param name="reader">What reads the file, where the person said.</param>
    /// <param name="imported">The SHA-256 of the folder's file as an import just read it whole, whose lines are then keypaste's to write; or null.</param>
    /// <returns>What came of it; the file is on even when the first write has to wait.</returns>
    public KeptEnvResult TurnOn(KeptEnvPreview shown, KeptEnvReader reader = KeptEnvReader.Any, byte[]? imported = null)
    {
        ArgumentNullException.ThrowIfNull(shown);

        lock (_gate)
        {
            var now = Preview(shown.Folder, shown.Name, shown.Project, shown.Stage, imported);

            if (now.Refusal.Length > 0)
            {
                return new KeptEnvResult(false, now.Refusal, null);
            }

            if (now.Git > shown.Git)
            {
                return new KeptEnvResult(false, "what Git would do with the file changed since it was shown", null);
            }

            if (!_home.TryEnsureHomeId(out var id, out var problem))
            {
                return new KeptEnvResult(false, problem, null);
            }

            if (!Log(person, EnvFileAct.On, true, Path.Combine(now.Folder, now.Name), now.Project, now.Stage, now.Names))
            {
                return new KeptEnvResult(false, Words(KeptEnvDiskProblem.NotLogged), null);
            }

            var on = Choose(id, now.Folder, now.Name, vault => new KeptEnvChoice(now.Folder, now.Name, KeptEnvPlace.Ensure(vault, now.Project, now.Stage), reader, shown.Git), chosen: true,
                turnedOnWithout: [.. now.LeftOut.Select(each => each.Name).Where(each => shown.LeftOut.Any(told => string.Equals(told.Name, each, StringComparison.Ordinal))).Except(now.Losing, StringComparer.Ordinal)], imported: now.Imported);
            LogFailure(!on.Done, person, EnvFileAct.On, Path.Combine(now.Folder, now.Name), now.Project, now.Stage, now.Names);
            return on;
        }
    }

    /// <summary>Has a file hold another stage of its project: every value of the stage it held goes.</summary>
    /// <param name="folder">The folder.</param>
    /// <param name="name">The file's name.</param>
    /// <param name="stage">The stage.</param>
    /// <returns>What came of it; refused while a change by hand isn't settled.</returns>
    public KeptEnvResult Switch(string folder, string name, string stage)
    {
        ArgumentNullException.ThrowIfNull(stage);

        return Change(folder, name, (current, choice) =>
        {
            if (choice.Place.ProjectName(current.Snapshot) is not { } project || !HasStage(current, project, stage))
            {
                return new KeptEnvResult(false, $"the project has no environment {stage}", StateOf(choice));
            }

            var state = Pass(current, choice, AuditClient.Itself);

            return state.Status is KeptEnvStatus.UpToDate or KeptEnvStatus.StageGone or KeptEnvStatus.LeavesOut || state.Doubt == KeptEnvDoubt.OtherStage
                ? Choose(current.Home, choice.Folder, choice.Name, vault => choice with { Place = KeptEnvPlace.Ensure(vault, project, stage) }, chosen: true)
                : new KeptEnvResult(false, "the file isn't settled, so it can't be switched yet", state);
        });
    }

    /// <summary>Goes on with a file the vault says is on, which this computer couldn't tell the person chose (<see cref="KeptEnvStatus.NotConfirmed"/>).</summary>
    /// <param name="shown">The state they were shown.</param>
    /// <returns>What came of it.</returns>
    public KeptEnvResult Confirm(KeptEnvState shown)
    {
        ArgumentNullException.ThrowIfNull(shown);

        return Change(shown.Folder, shown.Name, (current, choice) =>
        {
            var look = Look(current, choice);

            if (look.Doubt == KeptEnvDoubt.None || look.Doubt != shown.Doubt || choice.Place.Names(current.Snapshot) is not var (project, stage)
                || !string.Equals(project, shown.Project, StringComparison.Ordinal) || !string.Equals(stage, shown.Stage, StringComparison.Ordinal))
            {
                return new KeptEnvResult(false, "what there is to confirm changed since it was shown", StateOf(choice));
            }

            if (!string.Equals(PathIdentity.Canonical(choice.Folder), choice.Folder, PathIdentity.Comparison))
            {
                return new KeptEnvResult(false, "a link is at the folder's path now; turn the file off here and on in the folder it leads to", StateOf(choice));
            }

            if (!Log(person, EnvFileAct.On, true, Path.Combine(choice.Folder, choice.Name), project, stage, []))
            {
                return new KeptEnvResult(false, Words(KeptEnvDiskProblem.NotLogged), StateOf(choice));
            }

            _marks.TakeOver(choice.Folder, choice.Name);

            if (look.Doubt == KeptEnvDoubt.NoRecord && StoredMark(choice.Folder, choice.Name) is { } unsure)
            {
                _marks.Set(choice.Folder, choice.Name, unsure with { Place = null, File = null, Values = [], Next = null, NextFrom = null });
            }

            Record(choice, []);
            return Settled(choice);
        });
    }

    /// <summary>Goes on without the variables the file can't be given, which the person was shown by name; their lines go from the file.</summary>
    /// <param name="shown">The state they were shown, whose <see cref="KeptEnvState.Unanswered"/> they answer.</param>
    /// <returns>What came of it.</returns>
    public KeptEnvResult GoWithout(KeptEnvState shown)
    {
        ArgumentNullException.ThrowIfNull(shown);

        return Change(shown.Folder, shown.Name, (current, choice) =>
        {
            if (Look(current, choice) is not { Status: KeptEnvStatus.UpToDate, Mark: { } mark })
            {
                return new KeptEnvResult(false, "the file isn't settled yet", StateOf(choice));
            }

            _marks.Set(choice.Folder, choice.Name, mark with { Without = [.. mark.Without.Union(shown.Unanswered, StringComparer.Ordinal)] });
            return Settled(choice);
        });
    }

    /// <summary>Remembers that the person was shown <see cref="KeptEnvState.NewPrivateKeys"/>, so they are told once.</summary>
    /// <param name="shown">The state they were shown.</param>
    public void ToldOfPrivateKeys(KeptEnvState shown)
    {
        ArgumentNullException.ThrowIfNull(shown);

        lock (_gate)
        {
            if (_marks.Read().Find(each => IsState(shown, each.Folder, each.Name)) is { Place: { } place } mark)
            {
                _marks.Set(mark.Folder, mark.Name, mark with
                {
                    PrivateKeys = [.. mark.PrivateKeys.Select(key => key.Stage == place.StageId && shown.NewPrivateKeys.Contains(key.Name, StringComparer.Ordinal) ? key with { Told = true } : key)],
                });
                _states = [.. _states.Select(state => IsState(state, mark.Folder, mark.Name) ? state with { NewPrivateKeys = [.. state.NewPrivateKeys.Except(shown.NewPrivateKeys, StringComparer.Ordinal)] } : state)];
            }
        }
    }

    /// <summary>Sets what reads a file, which decides how <c>$</c> and <c>\</c> are written.</summary>
    /// <param name="folder">The folder.</param>
    /// <param name="name">The file's name.</param>
    /// <param name="reader">What reads it.</param>
    /// <returns>What came of it.</returns>
    public KeptEnvResult SetReader(string folder, string name, KeptEnvReader reader) =>
        Change(folder, name, (current, choice) => Choose(current.Home, choice.Folder, choice.Name, _ => choice with { Reader = reader }));

    /// <summary>Goes on writing a file though Git would take it as far as the person was just told.</summary>
    /// <param name="folder">The folder.</param>
    /// <param name="name">The file's name.</param>
    /// <param name="told">What they were told, from <see cref="KeptEnvState.Git"/>.</param>
    /// <returns>What came of it.</returns>
    public KeptEnvResult AcceptGit(string folder, string name, KeptEnvGit told) =>
        Change(folder, name, (current, choice) => Choose(current.Home, choice.Folder, choice.Name, _ => choice with { GitTold = told }));

    /// <summary>Why the vault can't be changed now, for a caller to ask before it changes anything beside it; null when it can.</summary>
    public string? Unsaveable => open() is { WriteBlock: { } block } ? VaultWriteBlocks.Why(block) : null;

    /// <summary>Adds the file to the folder's .gitignore, which leaves a file Git already tracks tracked.</summary>
    /// <param name="folder">The folder.</param>
    /// <param name="name">The file's name.</param>
    /// <param name="error">Why it couldn't be, otherwise empty.</param>
    /// <returns>What came of it.</returns>
    public GitIgnoreOutcome IgnoreInGit(string folder, string name, out string error) =>
        GitIgnore.EnsureIgnored(PathIdentity.Canonical(folder), name, git, out error);

    /// <summary>What was changed by hand, or that the file is gone or can't be read.</summary>
    /// <param name="folder">The folder.</param>
    /// <param name="name">The file's name.</param>
    /// <returns>What to settle, or null when there is nothing.</returns>
    public KeptEnvDifference? Difference(string folder, string name)
    {
        lock (_gate)
        {
            if (Read() is not { } current || Find(current, folder, name) is not { } choice || Look(current, choice) is not { Problem: KeptEnvDiskProblem.None } look)
            {
                return null;
            }

            return look.Status is KeptEnvStatus.ChangedByHand or KeptEnvStatus.Unreadable or KeptEnvStatus.Removed
                ? new KeptEnvDifference(choice.Folder, choice.Name, look.Status, look.HeldStage ?? string.Empty, look.Rows, look.Bytes) { Why = look.Why, Refusal = Refused(current, look, out _) ?? string.Empty }
                : null;
        }
    }

    /// <summary>Why the changes made by hand can't be taken, each row that stands against it given its own reason; null when they can.</summary>
    private static string? Refused(Current current, Looked look, out List<KeyValuePair<string, string>> written)
    {
        written = [.. look.Rows.Where(row => row.InFile is not null).Select(row => KeyValuePair.Create(row.Name, row.InFile!))];

        if (look.Rows.Count == 0)
        {
            return null;
        }

        if (look.HeldProject is not { } project || look.HeldStage is not { } stage)
        {
            return _heldGone;
        }

        // A line already refused isn't planned, so that its reason is the one that says what to do.
        foreach (var row in look.Rows)
        {
            row.Refusal = row.Follows is { } follows ? $"{row.Name} follows {follows}, so its value is changed there"
                : EnvImport.LinkRefusal(row.Name, row.InFile ?? string.Empty) ?? string.Empty;
        }

        var plan = new EnvStore(current.Vault).PlanEach(project, stage, [.. written.Where(each => !look.Rows.Any(row => row.Name == each.Key && row.Refusal.Length > 0))], types: null, out var refused);

        foreach (var (name, why) in refused)
        {
            look.Rows.Find(row => row.Name == name)!.Refusal = why;
        }

        return look.Rows.FirstOrDefault(row => row.Refusal.Length > 0)?.Refusal ?? plan.Refusal;
    }

    /// <summary>Takes the changes made by hand into keypaste: changed and new values are saved, and a variable whose line is gone leaves the stage.</summary>
    /// <param name="shown">What the person was shown.</param>
    /// <returns>What came of it; either every change is taken or none is.</returns>
    public KeptEnvResult Take(KeptEnvDifference shown)
    {
        ArgumentNullException.ThrowIfNull(shown);

        return Change(shown.Folder, shown.Name, (current, choice) =>
        {
            var look = Look(current, choice);

            if (shown.Status != KeptEnvStatus.ChangedByHand || look.Status != KeptEnvStatus.ChangedByHand || !Same(look.Bytes, shown.Bytes))
            {
                return new KeptEnvResult(false, _editedSince, StateOf(choice));
            }

            if (look.HeldProject is not { } project || look.HeldStage is not { } stage)
            {
                return new KeptEnvResult(false, _heldGone, StateOf(choice));
            }

            if (Refused(current, look, out var written) is { } refusal)
            {
                return new KeptEnvResult(false, refusal, StateOf(choice));
            }

            if (!Log(person, EnvFileAct.Take, true, Path.Combine(choice.Folder, choice.Name), project, stage, [.. look.Rows.Select(row => row.Name)]))
            {
                return new KeptEnvResult(false, Words(KeptEnvDiskProblem.NotLogged), StateOf(choice));
            }

            var problem = string.Empty;
            var saved = save(vault =>
            {
                var before = vault.Checkpoint();
                var store = new EnvStore(vault);

                if (store.PlanEach(project, stage, written, types: null, out _) is var again && !store.TryApply(again, out problem))
                {
                    vault.Restore(before);
                    return false;
                }

                foreach (var row in look.Rows.Where(row => row.Change == KeptEnvChange.Removed))
                {
                    if (store.Remove(project, stage, row.Name) is { Outcome: not (EnvRemoveOutcome.FieldRemoved or EnvRemoveOutcome.ItemTrashed) } kept)
                    {
                        problem = kept.Refusal.Length > 0 ? kept.Refusal : $"{row.Name} is no longer in the stage";
                        vault.Restore(before);
                        return false;
                    }
                }

                return true;
            });

            if (problem.Length > 0 || !saved.Holds)
            {
                LogFailure(true, person, EnvFileAct.Take, Path.Combine(choice.Folder, choice.Name), project, stage, [.. look.Rows.Select(row => row.Name)]);
                return new KeptEnvResult(false, problem.Length > 0 ? problem : saved.Reason, StateOf(choice));
            }

            return Settled(choice);
        });
    }

    /// <summary>Puts keypaste's values back over what was changed by hand, or makes a removed file again. Comments stay; a file that can't be read is replaced whole.</summary>
    /// <param name="shown">What the person was shown.</param>
    /// <returns>What came of it.</returns>
    public KeptEnvResult PutBack(KeptEnvDifference shown)
    {
        ArgumentNullException.ThrowIfNull(shown);

        return Change(shown.Folder, shown.Name, (current, choice) =>
        {
            var look = Look(current, choice);

            if (look.Status != shown.Status || !Same(look.Bytes, shown.Bytes))
            {
                return new KeptEnvResult(false, _editedSince, StateOf(choice));
            }

            var state = Write(current, choice, look, person);
            Remember(state);
            return new KeptEnvResult(state.Status == KeptEnvStatus.UpToDate || state is { Status: KeptEnvStatus.LeavesOut, IsBehind: false }, state.Status switch
            {
                KeptEnvStatus.UpToDate => string.Empty,
                KeptEnvStatus.StageGone => "the environment is no longer in the vault",
                KeptEnvStatus.GitWouldCommit => "Git would commit the file",
                KeptEnvStatus.LeavesOut => "a value can't be written in the file",
                _ => Words(state.Problem),
            }, state);
        });
    }

    /// <summary>Stops keeping a file.</summary>
    /// <param name="folder">The folder.</param>
    /// <param name="name">The file's name.</param>
    /// <param name="removeFile">Whether the file goes too; one changed by hand is not removed until that is settled.</param>
    /// <returns>What came of it. A file that couldn't be removed is still kept.</returns>
    public KeptEnvResult TurnOff(string folder, string name, bool removeFile)
    {
        lock (_gate)
        {
            return _states.FirstOrDefault(state => state.Status == KeptEnvStatus.NotKept && IsState(state, PathIdentity.Canonical(folder), name)) is { } state
                ? Forget(state, removeFile) : StopKeeping(folder, name, removeFile);
        }
    }

    /// <summary>Stops telling the person of a file the vault doesn't have on.</summary>
    private KeptEnvResult Forget(KeptEnvState state, bool removeFile)
    {
        if (removeFile)
        {
            return new KeptEnvResult(false, "this vault doesn't keep the file, so keypaste doesn't remove it", state);
        }

        if (_home.HomeId() is { } home && open() is { } held && KeptEnvChoices.MayHoldAny(held, home))
        {
            return new KeptEnvResult(false, $"a newer keypaste may still keep {Path.Combine(state.Folder, state.Name)}, in a form this version can't read; update keypaste to turn it off", state);
        }

        if (!Log(person, EnvFileAct.Off, true, Path.Combine(state.Folder, state.Name), state.Project ?? _noProject, state.Stage ?? _noStage, []))
        {
            return new KeptEnvResult(false, Words(KeptEnvDiskProblem.NotLogged), state);
        }

        // A choice only a newer keypaste can read would turn the file on again there.
        if (_home.HomeId() is { } id && open() is { } vault && KeptEnvChoices.HoldsUnread(vault, id, state.Folder, state.Name)
            && save(changed => KeptEnvChoices.Write(changed, id, KeptEnvChoices.Read(changed, id), (state.Folder, state.Name))) is { Holds: false } refused)
        {
            LogFailure(true, person, EnvFileAct.Off, Path.Combine(state.Folder, state.Name), state.Project ?? _noProject, state.Stage ?? _noStage, []);
            return new KeptEnvResult(false, refused.Reason, state);
        }

        var copies = ClearCopies(state.Folder, state.Name, Read()?.Key);
        _marks.Set(state.Folder, state.Name, null);
        _states = [.. _states.Where(each => !ReferenceEquals(each, state))];
        return new KeptEnvResult(true, string.Empty, null) { EditedCopies = copies };
    }

    private KeptEnvResult StopKeeping(string folder, string name, bool removeFile) => Change(folder, name, (current, choice) =>
    {
        var path = Path.Combine(choice.Folder, choice.Name);
        var look = Look(current, choice, last: true);
        var project = look.HeldProject ?? _noProject;
        var stage = look.HeldStage ?? _noStage;

        if (removeFile)
        {
            if (look.Problem != KeptEnvDiskProblem.None)
            {
                return new KeptEnvResult(false, Words(look.Problem), StateOf(choice));
            }

            if (look.Status == KeptEnvStatus.NotConfirmed)
            {
                return new KeptEnvResult(false, "keypaste can't tell that it wrote this file, so it doesn't remove it", StateOf(choice));
            }

            if (look.Status is KeptEnvStatus.ChangedByHand or KeptEnvStatus.Unreadable)
            {
                return new KeptEnvResult(false, "the file was changed by hand, so it isn't removed until that is settled", StateOf(choice));
            }
        }

        if (!Log(person, EnvFileAct.Off, true, path, project, stage, []))
        {
            return new KeptEnvResult(false, Words(KeptEnvDiskProblem.NotLogged), StateOf(choice));
        }

        IReadOnlyList<KeptEnvChoice> before = [];
        var saved = save(vault =>
        {
            before = KeptEnvChoices.Read(vault, current.Home);
            return KeptEnvChoices.Write(vault, current.Home, [.. before.Where(each => !each.IsAt(choice.Folder, choice.Name))], (choice.Folder, choice.Name));
        });

        if (!saved.Holds)
        {
            LogFailure(true, person, EnvFileAct.Off, path, project, stage, []);
            return new KeptEnvResult(false, saved.Reason, StateOf(choice));
        }

        // The vault has agreed by now, so a refused save leaves the file as it is.
        if (removeFile && look.Bytes is { } bytes)
        {
            List<string> names = [.. look.Text!.Names];
            var logged = false;
            var removed = KeptEnvDisk.Remove(look.Path, bytes, () => Ready(choice, look, () => logged = Log(person, EnvFileAct.Remove, true, path, project, stage, names)), Delete, out var left);

            if (removed != KeptEnvDiskProblem.None)
            {
                LogFailure(logged, person, EnvFileAct.Remove, path, project, stage, names);
                return NotRemoved(choice, look.Path, removed, left is null ? Words(removed) : NotRemoved(left), project, stage, vault => KeptEnvChoices.Write(vault, current.Home, before));
            }
        }

        var copies = ClearCopies(choice.Folder, choice.Name, current.Key);
        _marks.Set(choice.Folder, choice.Name, null);
        _states = [.. _states.Where(state => !IsState(state, choice))];
        return new KeptEnvResult(true, string.Empty, null) { EditedCopies = copies };
    });

    /// <summary>Has the vault keep a file again that stays because it couldn't be removed, and says so where that fails too.</summary>
    /// <param name="choice">The file, which this computer still remembers.</param>
    /// <param name="path">The file <see cref="KeptEnvDisk.Locate"/> found.</param>
    /// <param name="problem">Why it stays.</param>
    /// <param name="reason">Why, in words.</param>
    /// <param name="project">The project it was logged under.</param>
    /// <param name="stage">The stage.</param>
    /// <param name="restore">Puts what the vault held back.</param>
    private KeptEnvResult NotRemoved(KeptEnvChoice choice, string path, KeptEnvDiskProblem problem, string reason, string project, string stage, Func<Vault, bool> restore)
    {
        var restored = save(restore).Holds;

        // The line that updating ended stays true where the vault couldn't take it back.
        LogFailure(restored, person, EnvFileAct.Off, Path.Combine(choice.Folder, choice.Name), project, stage, []);

        if (!restored && StoredMark(choice.Folder, choice.Name) is { } mark)
        {
            Remember(NotKept(mark, Read()));
        }

        Follow();
        return new KeptEnvResult(false, reason, StateOf(choice)) { StoppedUpdating = !restored, IsStillThere = IsStillThere(problem, path) };
    }

    private static bool IsStillThere(KeptEnvDiskProblem problem, string path) => problem is KeptEnvDiskProblem.NotRemoved or KeptEnvDiskProblem.Denied && File.Exists(path);

    /// <summary>Clears keypaste's own copies beside a file it stops keeping.</summary>
    /// <returns>The folders that stay, since their copy holds an edit.</returns>
    private IReadOnlyList<string> ClearCopies(string folder, string name, byte[]? key)
    {
        IReadOnlyList<string> edited = [];

        if (KeptEnvDisk.Locate(folder, name, out var path) == KeptEnvDiskProblem.None)
        {
            var mark = StoredMark(folder, name);
            KeptEnvDisk.ClearLeftovers(path, now: true, copy => mark is not null && IsKeypastes(key, mark, copy), out edited);
        }

        return edited;
    }

    private KeptEnvMark? StoredMark(string folder, string name) =>
        _marks.Read().Find(each => string.Equals(each.Folder, folder, PathIdentity.Comparison) && string.Equals(each.Name, name, PathIdentity.Comparison));

    /// <summary>The files a project's folders hold, which unlinking a folder or deleting the project asks about first.</summary>
    /// <param name="project">The project.</param>
    /// <returns>Their states.</returns>
    public IReadOnlyList<KeptEnvState> Of(string project) => [.. _states.Where(state => string.Equals(state.Project, project, StringComparison.Ordinal))];

    /// <summary>A disk problem in words.</summary>
    /// <param name="problem">The problem.</param>
    /// <returns>The words, or empty for none.</returns>
    public static string Words(KeptEnvDiskProblem problem) => problem switch
    {
        KeptEnvDiskProblem.None => string.Empty,
        KeptEnvDiskProblem.FolderGone => "the folder isn't there",
        KeptEnvDiskProblem.LinkLeavesFolder => "the file is a link that leads out of the folder or nowhere",
        KeptEnvDiskProblem.ReadOnly => "the file is read-only",
        KeptEnvDiskProblem.Denied => "this computer doesn't let keypaste read or write there",
        KeptEnvDiskProblem.Full => "the disk is full",
        KeptEnvDiskProblem.ChangedMeanwhile => "another program changed the file at that moment",
        KeptEnvDiskProblem.NotLogged => "keypaste couldn't write its log or its record of the file, so it wrote nothing else",
        KeptEnvDiskProblem.NotRemoved => "it could not be removed",
        _ => "the file couldn't be written; another program may have it open",
    };

    private static string NotRemoved(string left) => $"'{left}' could not be removed";

    /// <summary>What to tell the person of copies that hold an edit.</summary>
    /// <param name="editedCopies">Their folders, from a state or a result.</param>
    /// <returns>The words, or empty for none.</returns>
    public static string Words(IReadOnlyList<string> editedCopies)
    {
        ArgumentNullException.ThrowIfNull(editedCopies);

        return editedCopies.Count == 0 ? string.Empty
            : $"A program saved the file as it was before keypaste replaced it. That save is kept in {string.Join(" and ", editedCopies)}; take what you need from it, then delete it";
    }

    /// <summary>Why no form suits a value, in words.</summary>
    /// <param name="problem">The problem.</param>
    /// <returns>The words, or empty for none.</returns>
    public static string Words(KeptEnvFormProblem problem) => problem switch
    {
        KeptEnvFormProblem.None => string.Empty,
        KeptEnvFormProblem.Dollar => "holds $ in a way that some programs read differently",
        KeptEnvFormProblem.Backslash => "holds two backslashes together or ends with one, which programs read differently",
        KeptEnvFormProblem.Quotes => "holds a single quote together with a double quote, a backslash or a backtick, which programs read differently",
        KeptEnvFormProblem.CarriageReturn => "holds Windows line endings, which some programs change",
        _ => "holds something that isn't text",
    };

    /// <summary>One read of the vault, with this home's choices and the key of its marks.</summary>
    private sealed record Current(Vault Vault, string Home, EnvSnapshot Snapshot, IReadOnlyList<KeptEnvChoice> Choices, IReadOnlyList<KeptEnvLink> Links, byte[]? Key);

    /// <summary>One look at a file, judged and not touched.</summary>
    private sealed record Looked(KeptEnvStatus Status, string Path)
    {
        internal KeptEnvDoubt Doubt { get; init; }

        internal KeptEnvDiskProblem Problem { get; init; }

        internal byte[]? Bytes { get; init; }

        internal KeptEnvText? Text { get; init; }

        internal KeptEnvMark? Mark { get; init; }

        internal List<KeptEnvRow> Rows { get; init; } = [];

        internal string Why { get; init; } = string.Empty;

        /// <summary>The project and stage the file held when last written, which a change by hand was made to.</summary>
        internal string? HeldProject { get; init; }

        internal string? HeldStage { get; init; }

        /// <summary>The folders beside the file whose copy holds an edit.</summary>
        internal IReadOnlyList<string> EditedCopies { get; init; } = [];

        internal KeptEnvValues? Held { get; init; }
    }

    private Current? Read()
    {
        try
        {
            if (open() is not { } vault || vault.ReadSavedEnv(out var snapshot) != SavedRead.Current)
            {
                return null;
            }

            return _home.HomeId() is { } id
                ? new Current(vault, id, snapshot!, KeptEnvChoices.Read(vault, id), KeptEnvChoices.ReadLinks(vault, id), KeptEnvChoices.Key(vault, id))
                : new Current(vault, string.Empty, snapshot!, [], [], null);
        }
        catch (ObjectDisposedException)
        {
            return null;
        }
    }

    private KeptEnvResult Change(string folder, string name, Func<Current, KeptEnvChoice, KeptEnvResult> change)
    {
        lock (_gate)
        {
            return Read() is not { } current ? new KeptEnvResult(false, _locked, null)
                : Find(current, folder, name) is not { } choice ? new KeptEnvResult(false, _notKept, null)
                : change(current, choice);
        }
    }

    private static KeptEnvChoice? Find(Current current, string folder, string name)
    {
        var canonical = PathIdentity.Canonical(folder);
        return current.Choices.FirstOrDefault(choice => choice.IsAt(canonical, name));
    }

    /// <summary>Saves one file's choice in the vault, then brings the file up to it.</summary>
    /// <remarks>
    /// Where the person chose the folder and the stage just now, this computer remembers that. A file turned on is remembered anew, with
    /// the variables they know it goes without.
    /// </remarks>
    private KeptEnvResult Choose(string id, string folder, string name, Func<Vault, KeptEnvChoice> choose, bool chosen = false, IReadOnlyList<string>? turnedOnWithout = null, byte[]? imported = null)
    {
        KeptEnvChoice? made = null;
        var saved = save(vault =>
        {
            var before = ProjectRecords.Read(vault).Count;
            made = choose(vault);
            var choices = KeptEnvChoices.Read(vault, id);
            var changed = KeptEnvChoices.Write(vault, id, [.. choices.Where(each => !each.IsAt(folder, name)), made]);

            if (chosen && string.Equals(name, FileName, PathIdentity.Comparison))
            {
                changed |= KeptEnvChoices.WriteLinks(vault, id, With(KeptEnvChoices.ReadLinks(vault, id), new KeptEnvLink(folder, made.Place)));
            }

            return changed || ProjectRecords.Read(vault).Count != before;
        });

        if (!saved.Holds)
        {
            return new KeptEnvResult(false, saved.Reason, _states.FirstOrDefault(state => state.Folder == folder && state.Name == name));
        }

        if (chosen)
        {
            if (turnedOnWithout is not null)
            {
                _marks.TakeOver(folder, name);
                _marks.Set(folder, name, null);
            }

            Record(made!, turnedOnWithout ?? []);

            if (imported is not null && open() is { } vault && KeptEnvChoices.Key(vault, id) is { } key && StoredMark(folder, name) is { } mark)
            {
                _marks.Set(folder, name, mark with { Place = made!.Place, Reader = made.Reader, File = KeptEnvMarks.OfFile(key, folder, name, imported) });
            }

            Follow();
        }

        return Settled(made!);
    }

    /// <summary>How a file stands that this computer remembers and the vault, such as one restored from before it was turned on, doesn't.</summary>
    private static KeptEnvState NotKept(KeptEnvMark mark, Current? current)
    {
        var names = current is null ? null : mark.Chosen.Names(current.Snapshot);
        return new KeptEnvState(mark.Folder, mark.Name, names?.Project, names?.Stage, KeptEnvStatus.NotKept) { At = mark.At };
    }

    /// <summary>Remembers on this computer that the person chose this folder and stage.</summary>
    private void Record(KeptEnvChoice choice, IReadOnlyList<string> without)
    {
        var folder = FolderIdentity.Of(choice.Folder);
        var mark = _marks.Read().Find(each => choice.IsAt(each.Folder, each.Name));

        // What another folder's file held says nothing about this one's.
        if (mark is null || !IsSameFolder(choice, mark))
        {
            mark = new KeptEnvMark(choice.Folder, choice.Name, choice.Place, clock.GetUtcNow()) { FolderNumber = folder?.Number ?? 0, FolderBorn = folder?.Born };
        }

        _marks.Set(choice.Folder, choice.Name, mark with { Chosen = choice.Place, Without = [.. without] });
    }

    /// <summary>Whether this computer remembers the person choosing what the vault says, and the folder is still the one they chose.</summary>
    private static KeptEnvDoubt DoubtOf(KeptEnvChoice choice, KeptEnvMark? mark) =>
        mark is null ? KeptEnvDoubt.NoRecord
        : !IsSameFolder(choice, mark) ? KeptEnvDoubt.OtherFolder
        : mark.Chosen != choice.Place ? KeptEnvDoubt.OtherStage
        : KeptEnvDoubt.None;

    private static bool IsSameFolder(KeptEnvChoice choice, KeptEnvMark mark)
    {
        try
        {
            return string.Equals(PathIdentity.Canonical(choice.Folder), choice.Folder, PathIdentity.Comparison)
                && FolderIdentity.Of(choice.Folder) is var folder && (folder?.Number ?? 0) == mark.FolderNumber && folder?.Born == mark.FolderBorn;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>The last look before a file is touched, then the line that says so.</summary>
    private static KeptEnvDiskProblem Ready(KeptEnvChoice choice, Looked look, Func<bool> log) =>
        DoubtOf(choice, look.Mark) != KeptEnvDoubt.None ? KeptEnvDiskProblem.ChangedMeanwhile
        : log() ? KeptEnvDiskProblem.None
        : KeptEnvDiskProblem.NotLogged;

    private KeptEnvResult Settled(KeptEnvChoice choice)
    {
        var state = Read() is { } current ? Pass(current, choice, person) : StateOf(choice) with { Status = KeptEnvStatus.Waiting };
        Remember(state);
        return new KeptEnvResult(true, string.Empty, state);
    }

    private void Remember(KeptEnvState state) =>
        _states = [.. _states.Where(each => !IsState(each, state.Folder, state.Name)), state];

    private KeptEnvState StateOf(KeptEnvChoice choice) =>
        _states.FirstOrDefault(state => IsState(state, choice)) ?? new KeptEnvState(choice.Folder, choice.Name, null, null, KeptEnvStatus.Waiting) { Reader = choice.Reader };

    private static bool IsState(KeptEnvState state, KeptEnvChoice choice) => choice.IsAt(state.Folder, state.Name);

    private static bool IsState(KeptEnvState state, string folder, string name) =>
        string.Equals(state.Folder, folder, PathIdentity.Comparison) && string.Equals(state.Name, name, PathIdentity.Comparison);

    /// <summary>Brings one file up to its choice where nothing stands against it.</summary>
    private KeptEnvState Pass(Current current, KeptEnvChoice choice, AuditClient by)
    {
        var look = Look(current, choice);

        if (look.Status == KeptEnvStatus.UpToDate)
        {
            var state = Write(current, choice, look, by);

            // Somebody saved at that moment: what they saved is looked at now, not written over.
            if (state.Problem != KeptEnvDiskProblem.ChangedMeanwhile)
            {
                return state with { EditedCopies = look.EditedCopies };
            }

            look = Look(current, choice);

            if (look.Status == KeptEnvStatus.UpToDate)
            {
                return state with { EditedCopies = look.EditedCopies };
            }
        }

        if (look.Status == KeptEnvStatus.Removed && look.Mark is { File: not null } mark)
        {
            _marks.Set(choice.Folder, choice.Name, mark with { File = null, Values = [] });
        }

        Stamped(choice);
        var (project, stage) = choice.Place.Names(current.Snapshot) is { } names ? names : (choice.Place.ProjectName(current.Snapshot), (string?)null);
        return new KeptEnvState(choice.Folder, choice.Name, project, stage, look.Status)
        {
            Problem = look.Problem,
            Doubt = look.Doubt,
            FileStage = look.Mark is { Place: not null, Next: null } ? look.HeldStage : null,
            EditedCopies = look.EditedCopies,
            Reader = choice.Reader,
            Count = look.Text?.Values.Count ?? 0,
            NewPrivateKeys = Untold(look.Mark),
            At = look.Mark?.At,
        };
    }

    /// <summary>Reads one file and judges it against what keypaste last wrote; <see cref="KeptEnvStatus.UpToDate"/> here means nobody's change stands in the way.</summary>
    /// <param name="current">The vault.</param>
    /// <param name="choice">The file.</param>
    /// <param name="last">Whether nobody looks again, so that nothing waits for the next look.</param>
    private Looked Look(Current current, KeptEnvChoice choice, bool last = false)
    {
        var problem = KeptEnvDisk.Locate(choice.Folder, choice.Name, out var path);
        var mark = _marks.Read().Find(each => choice.IsAt(each.Folder, each.Name));
        var doubt = problem == KeptEnvDiskProblem.FolderGone ? KeptEnvDoubt.None : DoubtOf(choice, mark);
        byte[]? bytes = null;
        IReadOnlyList<string> editedCopies = [];

        // A file that can't be read just now tells nothing, so neither the record nor what lies beside it changes.
        if (problem == KeptEnvDiskProblem.None && doubt == KeptEnvDoubt.None && (problem = KeptEnvDisk.Read(path, out bytes)) == KeptEnvDiskProblem.None)
        {
            mark = MarkOf(current, choice, mark!, path, bytes, last, out editedCopies);
            doubt = DoubtOf(choice, mark);

            if (bytes is null)
            {
                problem = KeptEnvDisk.Read(path, out bytes);
            }
        }

        var place = mark?.Place ?? choice.Place;
        var names = place.Names(current.Snapshot);
        var look = new Looked(KeptEnvStatus.UpToDate, path) { Mark = mark, HeldProject = names?.Project, HeldStage = names?.Stage, EditedCopies = editedCopies };

        if (doubt != KeptEnvDoubt.None)
        {
            return look with { Status = KeptEnvStatus.NotConfirmed, Doubt = doubt };
        }

        var held = names is { } at ? ValuesOf(current, place, at.Project, at.Stage) : null;
        look = look with { Bytes = bytes, Problem = problem };

        if (problem != KeptEnvDiskProblem.None)
        {
            return look with { Status = KeptEnvStatus.CannotWrite };
        }

        var stageGone = choice.Place.Names(current.Snapshot) is null;

        if (bytes is null)
        {
            return look with { Text = KeptEnvText.Empty, Status = mark?.Place is not null ? KeptEnvStatus.Removed : stageGone ? KeptEnvStatus.StageGone : KeptEnvStatus.UpToDate };
        }

        if (!TryParse(bytes, mark?.Reader ?? KeptEnvReader.Any, out var text, out var why))
        {
            return look with { Status = KeptEnvStatus.Unreadable, Why = why };
        }

        List<KeptEnvRow> rows = IsLast(current, choice, mark?.File, bytes) ? [] : Compare(current, place, text!, held, mark, names?.Project, names?.Stage);

        return look with
        {
            Text = text,
            Held = held,
            Rows = rows,
            Status = rows.Count > 0 ? KeptEnvStatus.ChangedByHand : stageGone ? KeptEnvStatus.StageGone : KeptEnvStatus.UpToDate,
        };
    }

    /// <summary>The mark of what the file holds, once what earlier writes left is settled; null where nothing tells which of two stages it holds.</summary>
    private KeptEnvMark? MarkOf(Current current, KeptEnvChoice choice, KeptEnvMark mark, string path, byte[]? bytes, bool last, out IReadOnlyList<string> editedCopies)
    {
        var now = mark;
        editedCopies = [];

        if (mark.Next is { } next)
        {
            var aside = mark.NextFrom ?? string.Empty;
            var written = bytes is null || IsLast(current, choice, mark.File, bytes) ? false
                : IsLast(current, choice, next.File, bytes) ? true
                : KeptEnvDisk.WasReplaced(path, aside, staged => IsLast(current, choice, next.File, staged))
                    ?? ((mark.Place ?? choice.Place) == next.Place ? true : null);

            if (written is null)
            {
                return null;
            }

            now = written == true ? next with { Chosen = mark.Chosen, Without = mark.Without }
                : mark with { Next = null, NextFrom = null, Copies = new(mark.Copies, StringComparer.Ordinal) { [aside] = next.File! } };

            // What lies beside the file tells which it is, so that goes only once the record holds it.
            if (!_marks.Set(choice.Folder, choice.Name, now))
            {
                _waits = true;
                return now;
            }
        }

        _waits |= !KeptEnvDisk.ClearLeftovers(path, last, copy => IsKeypastes(current.Key, now, copy), out editedCopies);

        if (now.Copies.Keys.Any(aside => !KeptEnvDisk.IsBeside(path, aside)))
        {
            now = now with { Copies = now.Copies.Where(each => KeptEnvDisk.IsBeside(path, each.Key)).ToDictionary(StringComparer.Ordinal) };
            _marks.Set(choice.Folder, choice.Name, now);
        }

        return now;
    }

    /// <summary>Whether a copy beside a file is one keypaste wrote or replaced, with nobody's edit in it.</summary>
    private static bool IsKeypastes(byte[]? key, KeptEnvMark mark, byte[] copy) =>
        key is not null && KeptEnvMarks.OfFile(key, mark.Folder, mark.Name, copy) is var file
        && (file == mark.File || mark.Copies.ContainsValue(file) || (mark.Next is { } next && IsKeypastes(key, next, copy)));

    private static bool IsLast(Current current, KeptEnvChoice choice, string? file, byte[] bytes) =>
        file is not null && current.Key is { } key && string.Equals(file, KeptEnvMarks.OfFile(key, choice.Folder, choice.Name, bytes), StringComparison.Ordinal);

    /// <summary>What a person changed by hand: each value that is neither the vault's nor the one keypaste last wrote, and each line of theirs that is gone.</summary>
    private static List<KeptEnvRow> Compare(Current current, KeptEnvPlace? place, KeptEnvText text, KeptEnvValues? held, KeptEnvMark? mark, string? project, string? stage)
    {
        var members = project is null || stage is null ? [] : KeptEnvValues.Picked(OwnOf(current, place), project, stage);
        List<KeptEnvRow> rows = [];

        foreach (var (name, value) in text.Values)
        {
            var inVault = held?.ByName.GetValueOrDefault(name)?.Value;

            if (!text.Gives(name, IsKnown, wrote: mark?.Place is not null))
            {
                rows.Add(Row(name, members.Exists(member => string.Equals(member.Key, name, StringComparison.Ordinal)) ? KeptEnvChange.Changed : KeptEnvChange.Added, value, inVault));
            }

            bool IsKnown(string each) =>
                string.Equals(each, inVault, StringComparison.Ordinal) || (LastWas(name) is { } last && string.Equals(last, MarkOf(name, each), StringComparison.Ordinal));
        }

        rows.AddRange((mark?.Values.Keys ?? Enumerable.Empty<string>())
            .Where(name => !text.Values.ContainsKey(name) && held?.ByName.ContainsKey(name) == true)
            .Select(name => Row(name, KeptEnvChange.Removed, null, held!.ByName[name].Value)));

        return rows;

        string? LastWas(string name) => mark?.Values.GetValueOrDefault(name);

        string? MarkOf(string name, string value) =>
            mark?.Place is { } last && current.Key is { } key ? KeptEnvMarks.OfValue(key, mark.Folder, mark.Name, last.StageId, name, value) : null;

        KeptEnvRow Row(string name, KeptEnvChange change, string? inFile, string? inVault)
        {
            var member = members.Find(each => string.Equals(each.Key, name, StringComparison.Ordinal));
            return new KeptEnvRow(name, change, inFile, inVault)
            {
                ChangedInVaultToo = inVault is not null && LastWas(name) is { } last && !string.Equals(last, MarkOf(name, inVault), StringComparison.Ordinal),
                AlsoIn = member?.Entry.AlsoIn(project!, stage!) ?? [],
                Follows = member?.Entry.References.GetValueOrDefault(member.Field)?.Shown,
            };
        }
    }

    /// <summary>Writes one file's stage over what was looked at, unless it holds that already or Git would now commit it.</summary>
    private KeptEnvState Write(Current current, KeptEnvChoice choice, Looked look, AuditClient by)
    {
        if (choice.Place.Names(current.Snapshot) is not var (project, stage))
        {
            return StateOf(choice) with { Status = KeptEnvStatus.StageGone, Stage = null };
        }

        var last = look.Mark!;
        var values = ValuesOf(current, choice.Place, project, stage);
        var leaves = last.Place is { } held && held != choice.Place;
        var text = look.Text ?? KeptEnvText.Empty;
        var reader = choice.Reader;
        var next = text.With(
            Lines(values, reader, last),
            reader,
            leaves ? Secrets(look.Held, text) : [],
            out var unwritten,
            out var commentsRemoved);
        var bytes = next.ToBytes();
        var leftOut = LeftOut(values, unwritten);
        List<string> unanswered = [.. leftOut.Where(each => each.Form != KeptEnvFormProblem.None || text.Values.ContainsKey(each.Name)).Select(each => each.Name).Except(last.Without, StringComparer.Ordinal)];
        var state = new KeptEnvState(choice.Folder, choice.Name, project, stage, unanswered.Count > 0 ? KeptEnvStatus.LeavesOut : KeptEnvStatus.UpToDate)
        {
            FileStage = stage,
            Reader = choice.Reader,
            Count = next.Values.Count,
            Missing = [.. values.Missing],
            LeftOut = leftOut,
            UsingOthers = UsingOthers(values),
            Unanswered = unanswered,
            Suggestion = Suggest(choice.Folder, values, leftOut),
            Overrides = OverridesOf(choice.Folder, choice.Name, next),
            CommentsRemoved = commentsRemoved,
            At = last.At,
        };

        var before = state with { FileStage = last.Place is null ? null : look.HeldStage, Count = text.Values.Count, NewPrivateKeys = Untold(last) };

        if (unanswered.Exists(text.Values.ContainsKey))
        {
            Stamped(choice);
            return before with { IsBehind = true, Git = GitOf(look.Path), CommentsRemoved = 0 };
        }

        var changes = !Same(look.Bytes, bytes);
        var mark = Mark(current, choice, reader, last, next, values, bytes);
        state = state with { Git = GitOf(look.Path) };

        // Git that can't be asked just now stops a write, and says nothing new of a file already written.
        if (state.Git > choice.GitTold && (changes || state.Git != KeptEnvGit.Unknown))
        {
            Stamped(choice);
            return before with { Status = KeptEnvStatus.GitWouldCommit, Git = state.Git };
        }

        if (changes)
        {
            var file = Path.Combine(choice.Folder, choice.Name);
            List<string> names =
            [
                .. next.Names.Where(name => !text.Values.TryGetValue(name, out var was) || !string.Equals(was, next.Values[name], StringComparison.Ordinal))
                    .Concat(text.Names.Where(name => !next.Values.ContainsKey(name))),
            ];
            var logged = false;
            var problem = KeptEnvDisk.Replace(look.Path, look.Bytes, bytes, aside => Ready(choice, look, () =>
                _marks.Set(choice.Folder, choice.Name, last with { Next = mark = Replacing(aside), NextFrom = aside }) && (logged = Log(by, EnvFileAct.Write, true, file, project, stage, names))));

            if (problem != KeptEnvDiskProblem.None)
            {
                // One that failed when the file may have been replaced is settled at the next look.
                if (KeptEnvDisk.Read(look.Path, out var there) == KeptEnvDiskProblem.None && (Same(there, look.Bytes) || (problem == KeptEnvDiskProblem.ChangedMeanwhile && !Same(there, bytes))))
                {
                    _marks.Set(choice.Folder, choice.Name, last);
                }

                LogFailure(logged, by, EnvFileAct.Write, file, project, stage, names);
                Stamped(choice);
                return before with { Status = KeptEnvStatus.CannotWrite, Problem = problem };
            }

            _waits = true;
        }

        if (mark != last)
        {
            _marks.Set(choice.Folder, choice.Name, mark);
        }

        Stamped(choice);
        return state with { At = mark.At, NewPrivateKeys = Untold(mark) };

        KeptEnvMark Replacing(string aside) => look.Bytes is null || current.Key is not { } key ? mark : mark with
        {
            Copies = new(mark.Copies, StringComparer.Ordinal) { [aside] = KeptEnvMarks.OfFile(key, choice.Folder, choice.Name, look.Bytes) },
        };
    }

    /// <summary>What to remember of a file as it is written.</summary>
    private KeptEnvMark Mark(Current current, KeptEnvChoice choice, KeptEnvReader reader, KeptEnvMark last, KeptEnvText text, KeptEnvValues values, byte[] bytes)
    {
        if (current.Key is not { } key)
        {
            return last;
        }

        var whole = KeptEnvMarks.OfFile(key, choice.Folder, choice.Name, bytes);

        if (string.Equals(last.File, whole, StringComparison.Ordinal) && last.Place == choice.Place && last.Reader == reader)
        {
            return last;
        }

        var stage = choice.Place.StageId;
        return last with
        {
            At = clock.GetUtcNow(),
            Place = choice.Place,
            File = whole,
            Reader = reader,
            Values = text.Values.ToDictionary(each => each.Key, each => KeptEnvMarks.OfValue(key, choice.Folder, choice.Name, stage, each.Key, each.Value), StringComparer.Ordinal),
            Without = [.. last.Without.Where(name => !text.Values.ContainsKey(name))],
            PrivateKeys =
            [
                .. last.PrivateKeys,
                .. text.Values.Keys.Where(name => values.ByName.GetValueOrDefault(name)?.IsPrivateKey == true && !last.PrivateKeys.Exists(each => each.Stage == stage && each.Name == name))
                    .Select(name => new KeptEnvPrivateKey(stage, name, Told: false)),
            ],
        };
    }

    /// <summary>The private keys a file holds that the person wasn't told of yet.</summary>
    private static IReadOnlyList<string> Untold(KeptEnvMark? mark) =>
        mark?.Place is { } place ? [.. mark.PrivateKeys.Where(key => !key.Told && key.Stage == place.StageId && mark.Values.ContainsKey(key.Name)).Select(key => key.Name)] : [];

    /// <summary>The secrets of the stage a file leaves: the vault's, or once that stage is gone the file's own.</summary>
    private static List<string> Secrets(KeptEnvValues? held, KeptEnvText text) => held is null
        ? [.. text.Values.Where(each => FieldTypeGuesser.ShowsSecret(each.Key, each.Value)).Select(each => each.Value)]
        : [.. held.Values.Where(value => value.IsSecret).Select(value => value.Value)];

    private KeptEnvValues ValuesOf(Current current, KeptEnvPlace? place, string project, string stage) =>
        KeptEnvValues.Of(current.Snapshot, OwnOf(current, place), project, stage, clock.GetUtcNow());

    private static EnvSnapshot OwnOf(Current current, KeptEnvPlace? place) => place?.Own(current.Snapshot, current.Vault.ReadMemberships) ?? current.Snapshot;

    private static List<KeptEnvLine> Lines(KeptEnvValues values, KeptEnvReader reader, KeptEnvMark? mark)
    {
        List<KeptEnvLine> lines = [];

        foreach (var value in values.Values)
        {
            // A name without a value is never written as an empty one, and a person's own empty line stays.
            if (value.IsUnfilled)
            {
                lines.Add(new KeptEnvLine(value.Name, value.Value, null, KeptEnvFormProblem.None));
                continue;
            }

            KeptEnvForm.TryWrite(value.Value, reader, out var written, out var problem);
            string? before = null;

            if (mark?.Place is not null && mark.Reader != reader && KeptEnvForm.TryWrite(value.Value, mark.Reader, out before, out _) && string.Equals(before, written, StringComparison.Ordinal))
            {
                before = null;
            }

            lines.Add(new KeptEnvLine(value.Name, value.Value, written, problem) { Replaces = before });
        }

        return lines;
    }

    private static IReadOnlyList<string> UsingOthers(KeptEnvValues values) =>
        [.. values.Values.Where(value => UsedName().Matches(value.Value).Any(used => values.ByName.ContainsKey(used.Groups["name"].Value))).Select(value => value.Name)];

    /// <summary>What to offer as the reader: the one the folder's files suggest, where it gives a form to a variable left out.</summary>
    private static KeptEnvSuggestion? Suggest(string folder, KeptEnvValues values, IReadOnlyList<KeptEnvLeftOut> leftOut)
    {
        var formless = leftOut.Where(each => each.Form != KeptEnvFormProblem.None).ToList();
        return formless.Count > 0 && FolderReaders.Of(folder) is { } found && formless.Exists(each => KeptEnvForm.TryWrite(values.ByName[each.Name].Value, found.Reader, out _, out _))
            ? found : null;
    }

    /// <summary>The other <c>.env</c> files here that Vite, Next.js and others read after this one, where they give a variable another value.</summary>
    private static List<KeptEnvOverride> OverridesOf(string folder, string name, KeptEnvText text)
    {
        List<KeptEnvOverride> overrides = [];

        foreach (var other in Directory.EnumerateFiles(folder, ".env.*").Select(file => Path.GetFileName(file)).Order(StringComparer.Ordinal))
        {
            var isAfter = !string.Equals(other, name, PathIdentity.Comparison) && !_templates.Any(end => other.EndsWith(end, StringComparison.OrdinalIgnoreCase))
                && (string.Equals(name, ".env", PathIdentity.Comparison) || other.EndsWith(".local", StringComparison.Ordinal));

            if (isAfter && KeptEnvDisk.Read(PathIdentity.Canonical(Path.Combine(folder, other)), out var bytes) == KeptEnvDiskProblem.None && bytes is not null && KeptEnvText.TryRead(bytes, out var theirs, out _))
            {
                List<string> names = [.. theirs!.Values.Where(each => text.Values.TryGetValue(each.Key, out var value) && !theirs.Gives(each.Key, given => string.Equals(given, value, StringComparison.Ordinal), wrote: false)).Select(each => each.Key)];

                if (names.Count > 0)
                {
                    overrides.Add(new KeptEnvOverride(other, names));
                }
            }
        }

        return overrides;
    }

    private static List<KeptEnvLeftOut> LeftOut(KeptEnvValues values, IReadOnlyList<(string Name, KeptEnvFormProblem Problem)> unwritten) =>
    [
        .. values.LeftOut
            .Concat(unwritten.Where(each => !values.Missing.Contains(each.Name)).Select(each => new KeptEnvLeftOut(each.Name, Words(each.Problem)) { Form = each.Problem }))
            .OrderBy(each => each.Name, StringComparer.Ordinal),
    ];

    private static bool TryParse(byte[] bytes, KeptEnvReader reader, out KeptEnvText? text, out string problem)
    {
        if (!KeptEnvText.TryRead(bytes, out text, out problem, reader))
        {
            return false;
        }

        if (text!.Reference is { } name)
        {
            problem = $"{name} holds a {KpReferences.Scheme} reference, not a value";
            return false;
        }

        return true;
    }

    private KeptEnvGit GitOf(string path) => GitIgnore.Inspect(path, git) switch
    {
        { Repository: null } => KeptEnvGit.Ignored,
        { Tracked: true } => KeptEnvGit.Tracked,
        { Tracked: false, Ignored: true } => KeptEnvGit.Ignored,
        { Tracked: false, Ignored: false } => KeptEnvGit.NotIgnored,
        _ => KeptEnvGit.Unknown,
    };

    private bool Log(AuditClient by, EnvFileAct act, bool done, string file, string project, string stage, IReadOnlyList<string> names) =>
        log(RequestRecords.EnvFile(by, act, done, file, project, stage, names, session, identity.Key));

    /// <summary>Says that what the line before it told didn't happen, where there is such a line.</summary>
    private void LogFailure(bool logged, AuditClient by, EnvFileAct act, string file, string project, string stage, IReadOnlyList<string> names)
    {
        if (logged)
        {
            Log(by, act, false, file, project, stage, names);
        }
    }

    private void Stamped(KeptEnvChoice choice) => _seen[Path.Combine(choice.Folder, choice.Name)] = Stamp(choice.Folder, choice.Name);

    private static (DateTime Written, long Length) Stamp(string folder, string name)
    {
        try
        {
            var file = new FileInfo(Path.Combine(folder, name));
            var target = file.LinkTarget is null ? file : file.ResolveLinkTarget(returnFinalTarget: true) as FileInfo ?? file;
            return target.Exists ? (target.LastWriteTimeUtc, target.Length) : default;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return default;
        }
    }

    private static bool IsName(string name) =>
        (string.Equals(name, ".env", StringComparison.Ordinal) || (name.StartsWith(".env.", StringComparison.Ordinal) && name.Length > 5))
        && name.IndexOfAny(['/', '\\', ':']) < 0 && !name.Any(char.IsControl);

    /// <summary>A variable's name after a <c>$</c>.</summary>
    [GeneratedRegex(@"\$\{?(?<name>[A-Za-z_][A-Za-z0-9_]*)", RegexOptions.CultureInvariant)]
    private static partial Regex UsedName();

    private static bool Same(byte[]? left, byte[]? right) =>
        left is null ? right is null : right is not null && left.AsSpan().SequenceEqual(right);
}
