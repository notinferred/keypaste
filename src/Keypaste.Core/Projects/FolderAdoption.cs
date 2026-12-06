using Keypaste.Core.Processes;

namespace Keypaste.Core.Projects;

/// <summary>One step of moving a folder's <c>.env</c> into keypaste, in the order they run.</summary>
public enum FolderAdoptionStep
{
    /// <summary>The values are written to the stage and the vault saved.</summary>
    Vault = 0,

    /// <summary><c>.env.keypaste</c> is written with a reference for each name.</summary>
    ReferenceFile = 1,

    /// <summary><c>.env</c> is added to the folder's <c>.gitignore</c>, inside a git work tree.</summary>
    GitIgnore = 2,

    /// <summary><c>.env</c> is deleted, only while it holds what was read.</summary>
    DeleteDotEnv = 3,
}

/// <summary>What the person should know before moving a folder's <c>.env</c>, from git.</summary>
[Flags]
public enum FolderAdoptionWarnings
{
    /// <summary>Nothing.</summary>
    None = 0,

    /// <summary>git tracks <c>.env</c>, so its values are in the repository's history whatever happens to the file now.</summary>
    DotEnvTracked = 1,

    /// <summary>git would ignore <c>.env.keypaste</c>, so the references would not be committed for others.</summary>
    ReferenceFileIgnored = 2,

    /// <summary>The folder is in a git work tree, but git could not be asked, so neither of the above was checked.</summary>
    GitUnchecked = 4,
}

/// <summary>Runs an edit on the open vault, and saves the vault when the edit says it changed something.</summary>
/// <param name="edit">The edit; it returns whether it changed the vault, and when false nothing may be saved.</param>
/// <returns>Null when the edit ran and whatever it changed was saved; otherwise why not, and nothing was saved.</returns>
public delegate string? VaultWriter(Func<Vault, bool> edit);

/// <summary>How far moving a folder's <c>.env</c> into keypaste got.</summary>
/// <param name="Done">The steps that completed, in order.</param>
/// <param name="Failed">The step that failed, after which nothing ran; null when every step asked for completed.</param>
/// <param name="Problem">Why it failed, naming files and never a value; empty otherwise.</param>
/// <param name="Cleanup">What became of <c>.env</c> when its deletion was asked for; null otherwise.</param>
public sealed record FolderAdoptionResult(IReadOnlyList<FolderAdoptionStep> Done, FolderAdoptionStep? Failed, string Problem, SourceCleanup? Cleanup)
{
    /// <summary>Whether every step asked for completed.</summary>
    public bool Succeeded => Failed is null;
}

/// <summary>
/// Moves a project folder's plain <c>.env</c> into keypaste: its values into the stage, a <c>.env.keypaste</c> of references
/// beside it, <c>.env</c> into <c>.gitignore</c>, and then, if asked, <c>.env</c> deleted.
/// </summary>
/// <remarks>
/// <para>
/// <see cref="Prepare"/> reads and checks everything and writes nothing, so a refusal leaves the folder and the vault as they
/// were. <see cref="Apply"/> runs the steps of <see cref="FolderAdoptionStep"/> in order and stops at the first that fails,
/// each step either done whole or not at all. The values reach the vault before anything in the folder changes, and
/// <c>.env</c> is deleted last, only when every other step succeeded and it still holds the bytes that were read
/// (<see cref="SourceSnapshot"/>), so a failure at any point loses no value.
/// </para>
/// <para>
/// Between the two calls this holds the file's text, as every <c>.env</c> read does (<see cref="DotEnv"/>'s remarks), and its
/// bytes, which a conversion keeps in its import record (<see cref="ImportRecords"/>); they are zeroed once kept, or by
/// <see cref="Forget"/>, after which nothing more is written.
/// </para>
/// </remarks>
public sealed class FolderAdoption
{
    private readonly string _text;
    private readonly byte[] _original;
    private bool _forgotten;
    private readonly SourceSnapshot? _read;
    private readonly IProcessRunner _git;
    private string _references;
    private readonly string _fileName;

    private FolderAdoption(string dotEnvPath, string project, string stage, IProcessRunner git, string text, byte[] original, SourceSnapshot? read, string references)
    {
        _original = original;
        Folder = Path.GetDirectoryName(dotEnvPath) ?? dotEnvPath;
        _fileName = Path.GetFileName(dotEnvPath);
        Project = project;
        Stage = stage;
        _git = git;
        _text = text;
        _read = read;
        _references = references;
    }

    /// <summary>The project's folder.</summary>
    public string Folder { get; }

    /// <summary>The project.</summary>
    public string Project { get; }

    /// <summary>The stage the values go to.</summary>
    public string Stage { get; }

    /// <summary>The <c>.env</c> moved, whatever its name.</summary>
    public string DotEnvPath => Path.Combine(Folder, _fileName);

    /// <summary>The reference file written beside it.</summary>
    public string ReferencePath => Path.Combine(Folder, EnvReferenceFile.FileName);

    /// <summary>Why the file cannot be moved, naming files and lines and never a value; null when it can.</summary>
    public string? Refusal { get; private init; }

    /// <summary>Why its values cannot even be imported, leaving the file as it is; null when they can, though a different <c>.env.keypaste</c> may stop the move.</summary>
    public string? ImportRefusal { get; private init; }

    /// <summary>Each name and what moving does to it in the stage: new, replaces or unchanged, and which other stages change too.</summary>
    public IReadOnlyList<EnvPasteRow> Rows { get; private init; } = [];

    /// <summary>Whether <c>.env.keypaste</c> is written; false when the same file is already there.</summary>
    public bool WritesReferenceFile { get; private init; }

    /// <summary>The git work tree the folder is in, or null.</summary>
    public string? Repository { get; private init; }

    /// <summary>What the person should know first.</summary>
    public FolderAdoptionWarnings Warnings { get; private init; }

    /// <summary>Reads a folder's <c>.env</c> and checks that it can be moved into a stage, writing nothing.</summary>
    /// <param name="vault">The open vault, only read.</param>
    /// <param name="folder">The project's folder, as a full path.</param>
    /// <param name="project">The project.</param>
    /// <param name="stage">The stage.</param>
    /// <param name="git">What asks git about the folder; null for git itself.</param>
    /// <returns>The plan, or why there is none in <see cref="Refusal"/>.</returns>
    /// <remarks>
    /// Refused when the file is missing, unreadable or holds a <c>kp://</c> reference, when any name would be refused by the
    /// stage, and when a different <c>.env.keypaste</c> is already there, since moving only part of a file would leave the
    /// rest to be deleted with it.
    /// </remarks>
    /// <exception cref="ObjectDisposedException">The vault has been disposed.</exception>
    public static FolderAdoption Prepare(Vault vault, string folder, string project, string stage, IProcessRunner? git = null)
    {
        ArgumentException.ThrowIfNullOrEmpty(folder);

        if (!Path.IsPathFullyQualified(folder) || !Directory.Exists(folder))
        {
            return Refused(Path.Combine(folder, FolderEnvScan.DotEnvName), project, stage, git ?? new SystemProcessRunner(), $"there is no folder at {folder}");
        }

        return PrepareFile(vault, Path.Combine(folder, FolderEnvScan.DotEnvName), project, stage, git);
    }

    /// <summary>Reads a <c>.env</c> anywhere, whatever its name, and checks that it can be moved or imported into a stage, writing nothing.</summary>
    /// <param name="vault">The open vault, only read.</param>
    /// <param name="dotenv">The file, as a full path; <c>.env.keypaste</c> is written beside it.</param>
    /// <param name="project">The environment.</param>
    /// <param name="stage">The stage.</param>
    /// <param name="git">What asks git about the folder; null for git itself.</param>
    /// <returns>The plan, or why there is none in <see cref="Refusal"/> and <see cref="ImportRefusal"/>.</returns>
    /// <exception cref="ObjectDisposedException">The vault has been disposed.</exception>
    public static FolderAdoption PrepareFile(Vault vault, string dotenv, string project, string stage, IProcessRunner? git = null)
    {
        ArgumentNullException.ThrowIfNull(vault);
        ArgumentException.ThrowIfNullOrEmpty(dotenv);
        ArgumentNullException.ThrowIfNull(project);
        ArgumentNullException.ThrowIfNull(stage);

        git ??= new SystemProcessRunner();
        var folder = Path.GetDirectoryName(dotenv) ?? dotenv;

        if (!Path.IsPathFullyQualified(dotenv))
        {
            return Refused(dotenv, project, stage, git, $"there is no file at {dotenv}");
        }

        if (!DotEnvFile.TryRead(dotenv, out var bytes, out var failure, out var readError))
        {
            var missing = string.Equals(Path.GetFileName(dotenv), FolderEnvScan.DotEnvName, StringComparison.Ordinal) ? $"there is no .env in {folder}" : $"there is no file at {dotenv}";
            return Refused(dotenv, project, stage, git, failure == DotEnvFileFailure.Missing ? missing : $"{dotenv}: {readError}");
        }

        var read = SourceSnapshot.Take(dotenv, bytes);
        if (!DotEnv.TryDecode(bytes, out var text, out var decodeError))
        {
            CryptographicOperations.ZeroMemory(bytes);
            return Refused(dotenv, project, stage, git, $"{dotenv}: {decodeError}");
        }

        var plan = EnvImport.PlanText(new EnvStore(vault), project, stage, text);

        if (plan.Refusal is { } refusal)
        {
            CryptographicOperations.ZeroMemory(bytes);
            return Refused(dotenv, project, stage, git, $"{dotenv}: {refusal}");
        }

        if (plan.RefusesAny)
        {
            CryptographicOperations.ZeroMemory(bytes);
            var refused = plan.Rows.Where(row => row.Change == EnvPasteChange.Refused).Select(row => row.Reason).Distinct(StringComparer.Ordinal);
            return Refused(dotenv, project, stage, git, $"{dotenv}: {string.Join("; ", refused)}");
        }

        var references = EnvReferenceFile.Format(project, stage, [.. plan.Rows.Select(row => row.Key)]);
        var referencePath = Path.Combine(folder, EnvReferenceFile.FileName);
        var writes = true;
        string? conflict = null;

        if (File.Exists(referencePath) || Directory.Exists(referencePath))
        {
            if (!DotEnvFile.TryRead(referencePath, out var existing, out _, out var existingError))
            {
                conflict = $"{referencePath} is already there and could not be read ({existingError})";
            }
            else if (!existing.AsSpan().SequenceEqual(Encoding.UTF8.GetBytes(references))
                && !existing.AsSpan().SequenceEqual(Encoding.UTF8.GetBytes(WithIds(vault, project, stage, plan.Rows))))
            {
                conflict = $"{referencePath} is already there with other contents, and keypaste never writes over it";
            }

            writes = false;
        }

        var dotenvState = GitIgnore.Inspect(dotenv, git);
        var warnings = FolderAdoptionWarnings.None;

        if (dotenvState.Repository is not null)
        {
            var referenceState = GitIgnore.Inspect(referencePath, git);

            warnings |= dotenvState.Tracked == true ? FolderAdoptionWarnings.DotEnvTracked : FolderAdoptionWarnings.None;
            warnings |= referenceState.Ignored == true ? FolderAdoptionWarnings.ReferenceFileIgnored : FolderAdoptionWarnings.None;
            warnings |= dotenvState.Tracked is null || referenceState.Ignored is null ? FolderAdoptionWarnings.GitUnchecked : FolderAdoptionWarnings.None;
        }

        return new FolderAdoption(dotenv, project, stage, git, text, bytes, read, references)
        {
            Refusal = conflict,
            Rows = plan.Rows,
            WritesReferenceFile = writes,
            Repository = dotenvState.Repository,
            Warnings = warnings,
        };
    }

    /// <summary>Imports the values into the stage and leaves the file exactly as it is: the vault step alone.</summary>
    /// <param name="writeVault">Runs the vault step's edit on the open vault and saves it.</param>
    /// <returns>Whether the values went in, and why not.</returns>
    public FolderAdoptionResult ImportOnly(VaultWriter writeVault)
    {
        ArgumentNullException.ThrowIfNull(writeVault);

        if (ImportRefusal is not null || _read is null)
        {
            return new FolderAdoptionResult([], FolderAdoptionStep.Vault, ImportRefusal ?? string.Empty, null);
        }

        return WriteVault(writeVault, record: null, references: false) is { } problem
            ? new FolderAdoptionResult([], FolderAdoptionStep.Vault, problem, null)
            : new FolderAdoptionResult([FolderAdoptionStep.Vault], null, string.Empty, null);
    }

    /// <summary>Runs every step, in order, stopping at the first that fails.</summary>
    /// <param name="writeVault">Runs the vault step's edit on the open vault and saves it.</param>
    /// <param name="deleteDotEnv">Whether <c>.env</c> is deleted at the end, while it still holds what was read.</param>
    /// <param name="home">This keypaste home's identity, which the import record is bound to; null keeps no record, so the conversion cannot be undone.</param>
    /// <param name="clock">When the conversion is said to run, for its import record; null for the system's clock.</param>
    /// <returns>How far it got, and why it stopped.</returns>
    /// <remarks>
    /// <para>
    /// The vault step fails, writing nothing, when <c>.env</c> changed since <see cref="Prepare"/> read it or the stage no
    /// longer plans what <see cref="Rows"/> shows; the person then prepares again.
    /// </para>
    /// <para>
    /// The vault step also keeps an import record (<see cref="ImportRecords"/>) in the same save as the values, so
    /// <see cref="ImportUndo"/> can undo the conversion: the original bytes inside the vault's encryption, and by name only what
    /// the later steps will change, with <c>.gitignore</c> as it is before them.
    /// </para>
    /// </remarks>
    public FolderAdoptionResult Apply(VaultWriter writeVault, bool deleteDotEnv, string? home = null, TimeProvider? clock = null)
    {
        ArgumentNullException.ThrowIfNull(writeVault);

        List<FolderAdoptionStep> done = [];

        if (Refusal is not null || _read is null)
        {
            return new FolderAdoptionResult(done, FolderAdoptionStep.Vault, Refusal ?? string.Empty, null);
        }

        var record = home is null ? null : new ImportRecord(string.Empty, (clock ?? TimeProvider.System).GetUtcNow(), DotEnvPath, Project, Stage, home)
        {
            GitIgnore = Repository is null ? null : GitIgnoreNow(),
            Mode = ModeOf(DotEnvPath),
        };

        if (WriteVault(writeVault, record, WritesReferenceFile) is { } vaultProblem)
        {
            return new FolderAdoptionResult(done, FolderAdoptionStep.Vault, vaultProblem, null);
        }

        done.Add(FolderAdoptionStep.Vault);

        if (WritesReferenceFile && !EnvReferenceFile.TryWrite(ReferencePath, _references, replace: false, out var writeError))
        {
            return new FolderAdoptionResult(done, FolderAdoptionStep.ReferenceFile, writeError, null);
        }

        done.Add(FolderAdoptionStep.ReferenceFile);

        if (Repository is not null)
        {
            if (GitIgnore.EnsureIgnored(Folder, _fileName, _git, out var ignoreError) == GitIgnoreOutcome.Failed)
            {
                return new FolderAdoptionResult(done, FolderAdoptionStep.GitIgnore, $"{Path.Combine(Folder, GitIgnore.FileName)}: {ignoreError}", null);
            }

            done.Add(FolderAdoptionStep.GitIgnore);
        }

        if (!deleteDotEnv)
        {
            return new FolderAdoptionResult(done, null, string.Empty, null);
        }

        var cleanup = _read.DeleteIfUnchanged(DotEnvPath, out var detail);

        return cleanup switch
        {
            SourceCleanup.Deleted or SourceCleanup.Missing => new FolderAdoptionResult([.. done, FolderAdoptionStep.DeleteDotEnv], null, string.Empty, cleanup),
            SourceCleanup.Changed => new FolderAdoptionResult(done, FolderAdoptionStep.DeleteDotEnv, $"{DotEnvPath} changed after keypaste read it, so it was kept", cleanup),
            SourceCleanup.Stranded => new FolderAdoptionResult(done, FolderAdoptionStep.DeleteDotEnv, $"{DotEnvPath} could not be removed and is now at {detail}", cleanup),
            _ => new FolderAdoptionResult(done, FolderAdoptionStep.DeleteDotEnv, $"{DotEnvPath} was kept: keypaste could not check that it still holds what was read ({detail})", cleanup),
        };
    }

    /// <summary>The vault step: the stage planned again as it is now, written only when that plan is the one shown, with the import record when converting; why not, or null.</summary>
    private string? WriteVault(VaultWriter writeVault, ImportRecord? record, bool references)
    {
        if (_forgotten)
        {
            return $"what keypaste read from {DotEnvPath} was cleared, so nothing was moved; look at it again";
        }

        if (_read is null || !_read.Matches(DotEnvPath))
        {
            return $"{DotEnvPath} changed after keypaste read it, so nothing was moved; look at it again";
        }

        string? stopped = null;
        var failure = writeVault(vault =>
        {
            var store = new EnvStore(vault);
            var plan = EnvImport.PlanText(store, Project, Stage, _text);

            if (plan.Refusal is not null || plan.RefusesAny || !plan.Rows.SequenceEqual(Rows))
            {
                stopped = $"'{Project}/{Stage}' changed since this was shown, so nothing was moved; look at it again";
                return false;
            }

            if (plan.WritesAnything && !store.TryApply(plan.Write, out var rejection))
            {
                stopped = rejection;
                return false;
            }

            if (references)
            {
                // The reference file names each variable by the ID this same save gives it, and its record keeps it as written for undoing.
                ProjectRecords.Ensure(vault, Project);
                _references = WithIds(vault, Project, Stage, Rows);
            }

            if (record is not null)
            {
                var added = plan.Rows.Where(row => row.Change == EnvPasteChange.New && row.Entry is not null).Select(row => new ImportedVariable(row.Key, row.Entry!));
                ImportRecords.Keep(vault, record with { Added = [.. added], References = references ? _references : null }, _original);
                Forget();
            }

            return plan.WritesAnything || record is not null;
        });

        return failure ?? stopped;
    }

    /// <summary>The reference file for the plan's keys, each carrying the ID the project's records give its variable, if any.</summary>
    private static string WithIds(Vault vault, string project, string stage, IReadOnlyList<EnvPasteRow> rows) =>
        EnvReferenceFile.Format(
            project,
            stage,
            [.. rows.Select(row => row.Key)],
            ids: ProjectRecords.IdsOf(vault, project, EnvResolution.List(vault, project, stage).Sources));

    /// <summary>Zeroes the file's bytes this holds, as cancelling a review does; nothing more is written after.</summary>
    public void Forget()
    {
        _forgotten = true;
        CryptographicOperations.ZeroMemory(_original);
    }

    /// <summary>The folder's <c>.gitignore</c> as it is now, before the conversion may add to it; null when it cannot be read, so undoing never touches it.</summary>
    private GitIgnoreBefore? GitIgnoreNow()
    {
        var path = Path.Combine(Folder, GitIgnore.FileName);

        try
        {
            if (!File.Exists(path))
            {
                return new GitIgnoreBefore(false, 0, Convert.ToHexStringLower(SHA256.HashData([])));
            }

            if (new FileInfo(path).Length > GitIgnore.MaximumBytes)
            {
                return null;
            }

            var bytes = File.ReadAllBytes(path);
            return new GitIgnoreBefore(true, bytes.LongLength, Convert.ToHexStringLower(SHA256.HashData(bytes)));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static UnixFileMode? ModeOf(string path)
    {
        if (OperatingSystem.IsWindows())
        {
            return null;
        }

        try
        {
            return File.GetUnixFileMode(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static FolderAdoption Refused(string dotenv, string project, string stage, IProcessRunner git, string refusal) =>
        new(dotenv, project, stage, git, string.Empty, [], null, string.Empty) { Refusal = refusal, ImportRefusal = refusal };
}
