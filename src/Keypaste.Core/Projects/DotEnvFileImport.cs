using Keypaste.Core.Processes;

namespace Keypaste.Core.Projects;

/// <summary>Runs an edit on the open vault, and saves the vault when the edit says it changed something.</summary>
/// <param name="edit">The edit; it returns whether it changed the vault, and when false nothing may be saved.</param>
/// <returns>Null when the edit ran and whatever it changed was saved; otherwise why not, and nothing was saved.</returns>
public delegate string? VaultWriter(Func<Vault, bool> edit);

/// <summary>Imports a <c>.env</c> file's values into a stage, reviewed first, and leaves the file as it is.</summary>
/// <remarks>
/// <see cref="Prepare"/> reads and checks everything and writes nothing. Between that and <see cref="Import"/> this holds the file's
/// text, as every <c>.env</c> read does (<see cref="DotEnv"/>'s remarks). The vault edit runs once, and never after <see cref="Forget"/>.
/// </remarks>
public sealed class DotEnvFileImport
{
    private readonly string _text;
    private readonly SourceSnapshot? _read;
    private EnvImportChoices _choices = EnvImportChoices.None;
    private int _settled;

    private DotEnvFileImport(string path, string project, string stage, string text, SourceSnapshot? read)
    {
        FilePath = path;
        Folder = Path.GetDirectoryName(path) ?? path;
        Project = project;
        Stage = stage;
        _text = text;
        _read = read;
    }

    /// <summary>The file, whatever its name.</summary>
    public string FilePath { get; }

    /// <summary>The folder the file is in.</summary>
    public string Folder { get; }

    /// <summary>The project.</summary>
    public string Project { get; }

    /// <summary>The stage the values go to.</summary>
    public string Stage { get; }

    /// <summary>Why the values cannot be imported, naming files and lines and never a value; null when they can.</summary>
    public string? Refusal { get; private set; }

    /// <summary>Whether the person left out every line that would change the stage, so importing would do nothing.</summary>
    public bool LeavesEverythingOut => Rows.Any(Changes) && Rows.Where(Changes).All(row => row.IsLeftOut);

    /// <summary>Each name and what importing does to it in the stage: new, replaces or unchanged, and which other stages change too.</summary>
    public IReadOnlyList<EnvPasteRow> Rows { get; private set; } = [];

    /// <summary>Whether git tracks the file, so its values may be in the repository's history.</summary>
    public bool IsTracked { get; private init; }

    /// <summary>Whether the file is in a git work tree that could not be asked whether it tracks the file.</summary>
    public bool IsGitUnchecked { get; private init; }

    /// <summary>Reads a <c>.env</c> anywhere, whatever its name, and checks that it can be imported into a stage, writing nothing.</summary>
    /// <param name="vault">The open vault, only read.</param>
    /// <param name="dotenv">The file, as a full path.</param>
    /// <param name="project">The project.</param>
    /// <param name="stage">The stage.</param>
    /// <param name="git">What asks git about the folder; null for git itself.</param>
    /// <returns>The plan, or why there is none in <see cref="Refusal"/>.</returns>
    /// <exception cref="ObjectDisposedException">The vault has been disposed.</exception>
    public static DotEnvFileImport Prepare(Vault vault, string dotenv, string project, string stage, IProcessRunner? git = null)
    {
        ArgumentNullException.ThrowIfNull(vault);
        ArgumentException.ThrowIfNullOrEmpty(dotenv);
        ArgumentNullException.ThrowIfNull(project);
        ArgumentNullException.ThrowIfNull(stage);

        if (!Path.IsPathFullyQualified(dotenv))
        {
            return Refused($"there is no file at {dotenv}");
        }

        if (!DotEnvFile.TryRead(dotenv, out var bytes, out var failure, out var readError))
        {
            return Refused(failure == DotEnvFileFailure.Missing ? $"there is no file at {dotenv}" : $"{dotenv}: {readError}");
        }

        var read = SourceSnapshot.Take(dotenv, bytes);
        var decoded = DotEnv.TryDecode(bytes, out var text, out var decodeError);
        CryptographicOperations.ZeroMemory(bytes);

        if (!decoded)
        {
            return Refused($"{dotenv}: {decodeError}");
        }

        var plan = EnvImport.PlanText(new EnvStore(vault), project, stage, text);

        if ((plan.Refusal is { } refusal ? $"{dotenv}: {refusal}" : RefusedRows(dotenv, plan)) is { } refused)
        {
            return Refused(refused);
        }

        var state = GitIgnore.Inspect(dotenv, git ?? new SystemProcessRunner());

        return new DotEnvFileImport(dotenv, project, stage, text, read)
        {
            Rows = plan.Rows,
            IsTracked = state.Repository is not null && state.Tracked == true,
            IsGitUnchecked = state.Repository is not null && state.Tracked is null,
        };

        DotEnvFileImport Refused(string why) => new(dotenv, project, stage, string.Empty, null) { Refusal = why };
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
        Refusal = plan.Refusal is { } refusal ? $"{FilePath}: {refusal}" : RefusedRows(FilePath, plan);
    }

    /// <summary>Imports the values into the stage and leaves the file exactly as it is.</summary>
    /// <param name="writeVault">Runs the edit on the open vault and saves it.</param>
    /// <returns>Why nothing was imported, or null once the values are in.</returns>
    /// <remarks>Refuses, writing nothing, when the file changed since <see cref="Prepare"/> read it or the stage no longer plans what <see cref="Rows"/> shows.</remarks>
    public string? Import(VaultWriter writeVault)
    {
        ArgumentNullException.ThrowIfNull(writeVault);

        if (Refusal is not null || _read is null)
        {
            return Refusal ?? string.Empty;
        }

        if (!_read.Matches(FilePath))
        {
            return $"{FilePath} changed after keypaste read it, so nothing was imported; look at it again";
        }

        string? stopped = null;
        var failure = writeVault(vault =>
        {
            // The review can be closed while this edit waits its turn, and then nothing it showed is written.
            if (Interlocked.Exchange(ref _settled, 1) != 0)
            {
                stopped = $"The review of {FilePath} was closed. Review it again";
                return false;
            }

            return Edit(vault, out stopped);
        });

        return failure ?? stopped;
    }

    /// <summary>Retires a review, so an edit that has yet to start writes nothing. One already underway finishes.</summary>
    public void Forget() => Interlocked.Exchange(ref _settled, 1);

    private static bool Changes(EnvPasteRow row) => row.Change is EnvPasteChange.New or EnvPasteChange.Replaces;

    /// <summary>Why the plan refuses some of the file's lines, each reason once; null when it refuses none.</summary>
    private static string? RefusedRows(string dotenv, EnvPastePlan plan) => plan.RefusesAny
        ? $"{dotenv}: {string.Join("; ", plan.Rows.Where(row => row.Change == EnvPasteChange.Refused).Select(row => row.Reason).Distinct(StringComparer.Ordinal))}"
        : null;

    private bool Edit(Vault vault, out string? stopped)
    {
        stopped = null;
        var store = new EnvStore(vault);
        var plan = EnvImport.PlanText(store, Project, Stage, _text, _choices);

        if (plan.Refusal is not null || plan.RefusesAny || !plan.Rows.SequenceEqual(Rows))
        {
            stopped = $"'{Project}/{Stage}' changed since this was shown, so nothing was imported; look at it again";
            return false;
        }

        if (!plan.WritesAnything)
        {
            return false;
        }

        if (!store.TryApply(plan.Write, out var rejection))
        {
            stopped = rejection;
            return false;
        }

        return true;
    }
}
