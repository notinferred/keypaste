using Keypaste.Core.Processes;

namespace Keypaste.Core.Projects;

/// <summary>One step of moving a folder's <c>.env</c> into keypaste, in the order they run.</summary>
public enum FolderAdoptionStep
{
    /// <summary>The values are written to the stage and the vault saved.</summary>
    Vault = 0,

    /// <summary>The project's sealed <c>.env.keypaste</c> is written or the existing one is kept.</summary>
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

    /// <summary>git tracks the chosen file. Its values may be in the repository's history.</summary>
    DotEnvTracked = 1,

    /// <summary>The folder is in a git work tree, but git could not be asked, so whether it tracks <c>.env</c> was not checked.</summary>
    /// <remarks>Whether git ignores <c>.env.keypaste</c> is not asked: a sealed file works tracked or ignored.</remarks>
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
/// Imports the chosen file's values into a stage. Conversion also writes or keeps a sealed <c>.env.keypaste</c>,
/// adds the source to <c>.gitignore</c> in a git work tree and, if asked, deletes the source.
/// </summary>
/// <remarks>
/// <para>
/// <see cref="Prepare"/> reads and checks everything and writes nothing, so a refusal leaves the folder and the vault as they
/// were. <see cref="Apply"/> runs the steps of <see cref="FolderAdoptionStep"/> in order and stops at the first that fails,
/// each step either done whole or not at all. The values reach the vault before anything in the folder changes, and
/// the source is deleted last, after checking that both it and the sealed file hold the expected bytes (<see cref="SourceSnapshot"/>).
/// </para>
/// <para>
/// Between the two calls this holds the file's text, as every <c>.env</c> read does (<see cref="DotEnv"/>'s remarks), and its
/// bytes, which a conversion keeps in its import record (<see cref="ImportRecords"/>). The vault edit takes those bytes once
/// and clears them on completion. <see cref="Forget"/> clears them if the edit has yet to start.
/// </para>
/// </remarks>
public sealed class FolderAdoption
{
    private readonly string _text;
    private byte[]? _original;
    private readonly SourceSnapshot? _read;
    private readonly IProcessRunner _git;
    private string _references;
    private readonly string _fileName;
    private EnvImportChoices _choices = EnvImportChoices.None;
    private string? _conflict;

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

    private SourceSnapshot? ExistingReference { get; init; }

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
    /// <remarks>A line the person left out is only in the file, so moving it, which deletes the file, would lose its value.</remarks>
    public string? Refusal => ImportRefusal ?? _conflict ?? (Rows.Any(row => row.IsLeftOut && Changes(row)) ? $"{DotEnvPath} holds lines you left out" : null);

    /// <summary>Why its values cannot even be imported, leaving the file as it is; null when they can, though a different <c>.env.keypaste</c> or a line left out may stop the move.</summary>
    public string? ImportRefusal { get; private set; }

    /// <summary>Whether the person left out every line that would change the stage, so importing would do nothing.</summary>
    public bool LeavesEverythingOut => Rows.Any(Changes) && Rows.Where(Changes).All(row => row.IsLeftOut);

    /// <summary>Each name and what moving does to it in the stage: new, replaces or unchanged, and which other stages change too.</summary>
    public IReadOnlyList<EnvPasteRow> Rows { get; private set; } = [];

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

        if (RefusedRows(dotenv, plan) is { } refused)
        {
            CryptographicOperations.ZeroMemory(bytes);
            return Refused(dotenv, project, stage, git, refused);
        }

        var referencePath = Path.Combine(folder, EnvReferenceFile.FileName);
        SourceSnapshot? reviewed = null;
        string? conflict = null;

        if (File.Exists(referencePath) || Directory.Exists(referencePath))
        {
            if (!DotEnvFile.TryRead(referencePath, out var existing, out _, out var existingError))
            {
                conflict = $"{referencePath} is already there and could not be read ({existingError})";
            }
            else if (!IsSealedFor(vault, existing, project))
            {
                conflict = $"{referencePath} is already there and is not this project's sealed file, and keypaste never writes over it";
            }
            else
            {
                reviewed = SourceSnapshot.Take(referencePath, existing);
            }
        }

        var dotenvState = GitIgnore.Inspect(dotenv, git);
        var warnings = FolderAdoptionWarnings.None;

        if (dotenvState.Repository is not null)
        {
            warnings |= dotenvState.Tracked == true ? FolderAdoptionWarnings.DotEnvTracked : FolderAdoptionWarnings.None;
            warnings |= dotenvState.Tracked is null ? FolderAdoptionWarnings.GitUnchecked : FolderAdoptionWarnings.None;
        }

        return new FolderAdoption(dotenv, project, stage, git, text, bytes, read, string.Empty)
        {
            _conflict = conflict,
            Rows = plan.Rows,
            ExistingReference = reviewed,
            WritesReferenceFile = conflict is null && reviewed is null,
            Repository = dotenvState.Repository,
            Warnings = warnings,
        };
    }

    /// <summary>Plans the text already read again with what the person chose for its lines, writing nothing and reading no file.</summary>
    /// <param name="vault">The open vault, only read.</param>
    /// <param name="choices">What they chose.</param>
    /// <remarks>A line the chosen type refuses stays in <see cref="Rows"/> with why, and nothing can be imported until it is chosen again.</remarks>
    /// <exception cref="ObjectDisposedException">The vault has been disposed.</exception>
    public void Choose(Vault vault, EnvImportChoices choices)
    {
        ArgumentNullException.ThrowIfNull(vault);
        ArgumentNullException.ThrowIfNull(choices);

        if (_read is null)
        {
            return;
        }

        var plan = EnvImport.PlanText(new EnvStore(vault), Project, Stage, _text, choices);
        _choices = choices;
        Rows = plan.Rows;
        ImportRefusal = plan.Refusal is { } refusal ? $"{DotEnvPath}: {refusal}" : RefusedRows(DotEnvPath, plan);
    }

    private static bool Changes(EnvPasteRow row) => row.Change is EnvPasteChange.New or EnvPasteChange.Replaces;

    /// <summary>Why the plan refuses some of the file's lines, each reason once; null when it refuses none.</summary>
    private static string? RefusedRows(string dotenv, EnvPastePlan plan) => plan.RefusesAny
        ? $"{dotenv}: {string.Join("; ", plan.Rows.Where(row => row.Change == EnvPasteChange.Refused).Select(row => row.Reason).Distinct(StringComparer.Ordinal))}"
        : null;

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

        return WriteVault(writeVault, record: null, converting: false) is { } problem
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

        if (WriteVault(writeVault, record, converting: true) is { } vaultProblem)
        {
            return new FolderAdoptionResult(done, FolderAdoptionStep.Vault, vaultProblem, null);
        }

        done.Add(FolderAdoptionStep.Vault);

        if (WritesReferenceFile && !EnvReferenceFile.TryWrite(ReferencePath, _references, replace: false, out var writeError))
        {
            return new FolderAdoptionResult(done, FolderAdoptionStep.ReferenceFile, writeError, null);
        }

        if (ExistingReference is { } kept && !kept.Matches(ReferencePath))
        {
            return ReferenceChanged(done);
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

        // Writing the vault or asking git can leave time for the file beside the source to change.
        var reference = ExistingReference ?? SourceSnapshot.Take(ReferencePath, Encoding.UTF8.GetBytes(_references));
        if (!reference.Matches(ReferencePath))
        {
            return ReferenceChanged(done);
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

    private FolderAdoptionResult ReferenceChanged(List<FolderAdoptionStep> done) =>
        new(done, done.Contains(FolderAdoptionStep.ReferenceFile) ? FolderAdoptionStep.DeleteDotEnv : FolderAdoptionStep.ReferenceFile,
            $"{ReferencePath} changed or is missing. The original file was kept", null);

    /// <summary>The vault step: the stage planned again as it is now, written only when that plan is the one shown, with the import record when converting; why not, or null.</summary>
    private string? WriteVault(VaultWriter writeVault, ImportRecord? record, bool converting)
    {
        if (_read is null || !_read.Matches(DotEnvPath))
        {
            return $"{DotEnvPath} changed after keypaste read it, so nothing was moved; look at it again";
        }

        string? stopped = null;
        var failure = writeVault(vault =>
        {
            // The review can be retired while this edit waits. Once editing starts, only this edit may clear the bytes for Undo.
            if (Interlocked.Exchange(ref _original, null) is not { } original)
            {
                stopped = $"The review of {DotEnvPath} was closed. Review it again";
                return false;
            }

            try
            {
                return Edit(vault, record, converting, original, out stopped);
            }
            finally
            {
                CryptographicOperations.ZeroMemory(original);
            }
        });

        return failure ?? stopped;
    }

    private bool Edit(Vault vault, ImportRecord? record, bool converting, byte[] original, out string? stopped)
    {
        stopped = null;
        if (converting && ExistingReference is { } kept && (!kept.Matches(ReferencePath)
            || !DotEnvFile.TryRead(ReferencePath, out var current, out _, out _) || !IsSealedFor(vault, current, Project)))
        {
            stopped = $"{ReferencePath} changed, is missing or no longer verifies for this project. The original file was kept";
            return false;
        }

        var references = converting && WritesReferenceFile;
        var store = new EnvStore(vault);
        var plan = EnvImport.PlanText(store, Project, Stage, _text, _choices);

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

        var sealedNow = false;

        if (references)
        {
            // The sealed file names the project by the ID, and is sealed by the key, this same save keeps; its record keeps it as written for undoing.
            var made = FolderSeal.New(vault, Project);

            if (!made.Sealed)
            {
                stopped = made.Problem;
                return false;
            }

            _references = made.Text;
            sealedNow = made.VaultChanged;
        }

        if (record is not null)
        {
            var added = plan.Rows.Where(row => row.Change == EnvPasteChange.New && row.Entry is not null).Select(row => new ImportedVariable(row.Key, row.Entry!));
            ImportRecords.Keep(vault, record with { Added = [.. added], References = references ? _references : null }, original);
        }

        return plan.WritesAnything || record is not null || sealedNow;
    }

    /// <summary>Whether a file already in the folder is this project's own sealed file, which loads the stage the values go into.</summary>
    private static bool IsSealedFor(Vault vault, byte[] existing, string project) =>
        SealedEnvFile.TryRead(existing, out var file, out _) == SealedEnvFileRead.Read
        && file!.TryVerify(vault, out var verified, out _) == EnvSealCheck.Verified
        && verified!.ProjectIn(vault) is { } record
        && string.Equals(record.Name, project, StringComparison.Ordinal);

    /// <summary>Retires a review. An edit already underway keeps its original bytes until it records Undo.</summary>
    public void Forget()
    {
        if (Interlocked.Exchange(ref _original, null) is { } original)
        {
            CryptographicOperations.ZeroMemory(original);
        }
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
        new(dotenv, project, stage, git, string.Empty, [], null, string.Empty) { ImportRefusal = refusal };
}
