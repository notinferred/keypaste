namespace Keypaste.Core.Projects;

/// <summary>How far Git would take a folder's file, from the least to the most.</summary>
public enum KeptEnvGit
{
    /// <summary>The folder is in no Git repository, or Git ignores the file.</summary>
    Ignored = 0,

    /// <summary>The folder is in a repository and Git couldn't say, such as where it isn't installed.</summary>
    Unknown = 1,

    /// <summary>Git doesn't ignore the file, so adding everything commits it.</summary>
    NotIgnored = 2,

    /// <summary>Git already tracks the file, so the next commit of all changes holds the values.</summary>
    Tracked = 3,
}

/// <summary>How a folder's file stands.</summary>
public enum KeptEnvStatus
{
    /// <summary>It holds the stage's values.</summary>
    UpToDate = 0,

    /// <summary>Somebody changed a value, a name or both by hand; nothing is written until the person settles it.</summary>
    ChangedByHand = 1,

    /// <summary>It changed by hand into something keypaste can't read, or holds a <c>kp://</c> reference; nothing is written until the person settles it.</summary>
    Unreadable = 2,

    /// <summary>Somebody removed the file; it isn't made again until the person asks.</summary>
    Removed = 3,

    /// <summary>The project or the stage is gone from the vault; the file stays as it was until the person switches it or turns it off.</summary>
    StageGone = 4,

    /// <summary>Git would now commit the file and the person hasn't been told; nothing more is written until they are.</summary>
    GitWouldCommit = 5,

    /// <summary>It couldn't be read or written, for the reason <see cref="KeptEnvState.Problem"/> gives; keypaste tries again by itself, within a minute.</summary>
    CannotWrite = 6,

    /// <summary>The vault has a change that isn't saved or merged yet; the file follows once it is.</summary>
    Waiting = 7,

    /// <summary>
    /// The vault says this file is on, and this computer doesn't remember the person choosing it so, for the reason
    /// <see cref="KeptEnvState.Doubt"/> gives; nothing is read or written until they confirm it or turn it off.
    /// </summary>
    NotConfirmed = 8,

    /// <summary>
    /// The variables in <see cref="KeptEnvState.Unanswered"/> have a value the file can't be given. Where one of them has a line in the
    /// file, the whole file stays as it was (<see cref="KeptEnvState.IsBehind"/>), so that no program loses a value unasked. The person says
    /// what reads the file, changes the value, or goes on without them.
    /// </summary>
    LeavesOut = 9,

    /// <summary>
    /// The person turned this file on here and the vault doesn't have it on, as one restored from an earlier backup may not; nothing is
    /// written. They turn it on again (<see cref="KeptEnvFiles.TurnOn"/>) or off, which stops telling them.
    /// </summary>
    NotKept = 10,
}

/// <summary>Why this computer can't tell that the person chose a file that the vault says is on.</summary>
public enum KeptEnvDoubt
{
    /// <summary>It can.</summary>
    None = 0,

    /// <summary>Nothing here says so, as with a copy of the vault, a restored one, or one that was moved.</summary>
    NoRecord = 1,

    /// <summary>The person last chose another stage here, <see cref="KeptEnvState.FileStage"/>, as with a restored vault.</summary>
    OtherStage = 2,

    /// <summary>Another folder, or a link to one, is at the folder's path.</summary>
    OtherFolder = 3,
}

/// <summary>What the folder's files suggest reads the file, for the person to confirm.</summary>
/// <param name="Reader">The reader to set (<see cref="KeptEnvFiles.SetReader"/>).</param>
/// <param name="Readers">The programs found, such as Vite.</param>
public sealed record KeptEnvSuggestion(KeptEnvReader Reader, IReadOnlyList<string> Readers);

/// <summary>Another <c>.env</c> file in the folder that some programs, such as Vite and Next.js, read after this one.</summary>
/// <param name="File">Its name.</param>
/// <param name="Names">The variables it gives another value than this file does.</param>
public sealed record KeptEnvOverride(string File, IReadOnlyList<string> Names);

/// <summary>How one folder's file stands, for a screen to show. Never holds a value.</summary>
/// <param name="Folder">The folder, by its canonical path.</param>
/// <param name="Name">The file's name.</param>
/// <param name="Project">The project's name, or null when it is gone.</param>
/// <param name="Stage">The stage the person chose, or null when it is gone.</param>
/// <param name="Status">How it stands.</param>
public sealed record KeptEnvState(string Folder, string Name, string? Project, string? Stage, KeptEnvStatus Status)
{
    /// <summary>Why it couldn't be written, for <see cref="KeptEnvStatus.CannotWrite"/>.</summary>
    public KeptEnvDiskProblem Problem { get; init; }

    /// <summary>Why the person is asked to confirm it, for <see cref="KeptEnvStatus.NotConfirmed"/>.</summary>
    public KeptEnvDoubt Doubt { get; init; }

    /// <summary>The stage whose values the file holds, which is another than <see cref="Stage"/> until a switch is written; null when there is none.</summary>
    public string? FileStage { get; init; }

    /// <summary>What reads the file, as the person said.</summary>
    public KeptEnvReader Reader { get; init; }

    /// <summary>What to offer the person as what reads the file, when a variable is left out that it would give a form; otherwise null.</summary>
    public KeptEnvSuggestion? Suggestion { get; init; }

    /// <summary>How many variables it holds.</summary>
    public int Count { get; init; }

    /// <summary>The names another stage of the project has and this one doesn't, and those this one has without a value.</summary>
    public IReadOnlyList<string> Missing { get; init; } = [];

    /// <summary>The stage's variables the file doesn't hold, and why.</summary>
    public IReadOnlyList<KeptEnvLeftOut> LeftOut { get; init; } = [];

    /// <summary>The variables whose value uses another of them; a line keypaste writes says it as plain text, so no program fills it in.</summary>
    public IReadOnlyList<string> UsingOthers { get; init; } = [];

    /// <summary>Those of <see cref="LeftOut"/> the person wasn't told of yet, for <see cref="KeptEnvStatus.LeavesOut"/>.</summary>
    public IReadOnlyList<string> Unanswered { get; init; } = [];

    /// <summary>Whether the file holds the values from before a change, until <see cref="Unanswered"/> is settled.</summary>
    public bool IsBehind { get; init; }

    /// <summary>Files in the folder that give a program that reads them too another value.</summary>
    public IReadOnlyList<KeptEnvOverride> Overrides { get; init; } = [];

    /// <summary>The private keys the file holds that the person hasn't been told of; told once, by <see cref="KeptEnvFiles.ToldOfPrivateKeys"/>.</summary>
    public IReadOnlyList<string> NewPrivateKeys { get; init; } = [];

    /// <summary>What Git would do with it now.</summary>
    public KeptEnvGit Git { get; init; }

    /// <summary>How many comments went at a switch because each held a value of the stage left.</summary>
    public int CommentsRemoved { get; init; }

    /// <summary>The folders beside the file that keep a save made to it as it was before keypaste replaced it; <see cref="KeptEnvFiles.Words(IReadOnlyList{string})"/> tells the person.</summary>
    public IReadOnlyList<string> EditedCopies { get; init; } = [];

    /// <summary>When keypaste last wrote it or found it as it should be, or null before that.</summary>
    public DateTimeOffset? At { get; init; }
}

/// <summary>What turning a folder's file on would do, which a screen shows before it does. Never holds a value.</summary>
/// <param name="Folder">The folder, by its canonical path.</param>
/// <param name="Name">The file's name.</param>
/// <param name="Project">The project.</param>
/// <param name="Stage">The stage.</param>
public sealed record KeptEnvPreview(string Folder, string Name, string Project, string Stage)
{
    /// <summary>Why it can't be turned on, in words, or empty when it can.</summary>
    public string Refusal { get; init; } = string.Empty;

    /// <summary>The project that has this folder already, when that is the refusal.</summary>
    public string? HeldBy { get; init; }

    /// <summary>
    /// The names in the folder's own file that the stage lacks or holds with another value, when that is the refusal: they go through
    /// the import check first.
    /// </summary>
    public IReadOnlyList<string> NeedsImport { get; init; } = [];

    /// <summary>Whether the folder has the file already.</summary>
    public bool FileExists { get; init; }

    /// <summary>What Git would do with it.</summary>
    public KeptEnvGit Git { get; init; }

    /// <summary>Whether a commit already holds a file of this name, or null when Git couldn't say.</summary>
    public bool? InGitHistory { get; init; }

    /// <summary>The service that copies the folder to other computers, where its path says so.</summary>
    public string? SyncedBy { get; init; }

    /// <summary>Whether the stage is a protected one, such as prod.</summary>
    public bool IsProtectedStage { get; init; }

    /// <summary>
    /// The stage's variables whose value uses another of them, such as <c>$DB_HOST</c> in an address. The folder's own line stays as it
    /// is, but one keypaste writes, as after a switch, says the value as plain text, so a program such as Vite no longer fills it in.
    /// </summary>
    public IReadOnlyList<string> UsingOthers { get; init; } = [];

    /// <summary>The variables the file will hold.</summary>
    public IReadOnlyList<string> Names { get; init; } = [];

    /// <summary>The names another stage of the project has and this one doesn't, and those this one has without a value.</summary>
    public IReadOnlyList<string> Missing { get; init; } = [];

    /// <summary>The stage's variables it won't, and why.</summary>
    public IReadOnlyList<KeptEnvLeftOut> LeftOut { get; init; } = [];

    /// <summary>What to offer the person as what reads the file, when a variable is left out that it would give a form; otherwise null.</summary>
    public KeptEnvSuggestion? Suggestion { get; init; }

    /// <summary>What the folder's file holds, when an import just took all of it.</summary>
    internal byte[]? Imported { get; init; }

    /// <summary>Those of <see cref="LeftOut"/> that have a line in the folder's file now.</summary>
    internal IReadOnlyList<string> Losing { get; init; } = [];

    /// <summary>Those of <see cref="Names"/> that are private keys.</summary>
    public IReadOnlyList<string> PrivateKeys { get; init; } = [];

    /// <summary>Files in the folder that give a program that reads them too another value.</summary>
    public IReadOnlyList<KeptEnvOverride> Overrides { get; init; } = [];
}

/// <summary>What happened to one variable in a file changed by hand.</summary>
public enum KeptEnvChange
{
    /// <summary>Its value is another.</summary>
    Changed = 0,

    /// <summary>The stage has no such variable.</summary>
    Added = 1,

    /// <summary>Its line is gone.</summary>
    Removed = 2,
}

/// <summary>One variable changed by hand. Its values are read one at a time, only to show them.</summary>
public sealed class KeptEnvRow
{
    internal KeptEnvRow(string name, KeptEnvChange change, string? inFile, string? inVault)
    {
        Name = name;
        Change = change;
        InFile = inFile;
        InVault = inVault;
    }

    /// <summary>The variable.</summary>
    public string Name { get; }

    /// <summary>What happened to it.</summary>
    public KeptEnvChange Change { get; }

    /// <summary>The file's value, a secret, or null where its line is gone.</summary>
    public string? InFile { get; }

    /// <summary>The stage's value, a secret, or null where it has none.</summary>
    public string? InVault { get; }

    /// <summary>Whether the value also changed in keypaste since the file was last written.</summary>
    public bool ChangedInVaultToo { get; internal init; }

    /// <summary>The other stages and projects that share the value, which taking the change into keypaste changes too.</summary>
    public IReadOnlyList<ProjectMembership> AlsoIn { get; internal init; } = [];

    /// <summary>What the value follows, such as <c>GitHub › password</c>, which is changed there and not through this file; otherwise null.</summary>
    public string? Follows { get; internal init; }

    /// <summary>Why its line can't be taken into keypaste, naming no value, or empty when it can. One such line stops all of them.</summary>
    public string Refusal { get; internal set; } = string.Empty;

    /// <summary>Its name only, so a log line or a debugger never shows a value.</summary>
    public override string ToString() => Name;
}

/// <summary>What the person settles when a file isn't as keypaste left it: bound to the bytes shown, so a later edit is asked about again.</summary>
public sealed class KeptEnvDifference
{
    internal KeptEnvDifference(string folder, string name, KeptEnvStatus status, string stage, IReadOnlyList<KeptEnvRow> rows, byte[]? bytes)
    {
        Folder = folder;
        Name = name;
        Status = status;
        Stage = stage;
        Rows = rows;
        Bytes = bytes;
    }

    /// <summary>The folder.</summary>
    public string Folder { get; }

    /// <summary>The file's name.</summary>
    public string Name { get; }

    /// <summary><see cref="KeptEnvStatus.ChangedByHand"/>, <see cref="KeptEnvStatus.Unreadable"/> or <see cref="KeptEnvStatus.Removed"/>.</summary>
    public KeptEnvStatus Status { get; }

    /// <summary>The stage the changes were made to, which is where taking them puts them.</summary>
    public string Stage { get; }

    /// <summary>Each variable changed; none for a file that is unreadable or gone.</summary>
    public IReadOnlyList<KeptEnvRow> Rows { get; }

    /// <summary>Why it can't be read, naming lines and never a value.</summary>
    public string Why { get; internal init; } = string.Empty;

    /// <summary>Why the changes can't be taken into keypaste as they are, or empty when they can; each line's own reason is its row's.</summary>
    public string Refusal { get; internal init; } = string.Empty;

    internal byte[]? Bytes { get; }
}

/// <summary>What came of something the person asked.</summary>
/// <param name="Done">Whether it was done.</param>
/// <param name="Reason">Why not, in words, naming no value; otherwise empty.</param>
/// <param name="State">How the file stands now, or null when keypaste doesn't keep it.</param>
public sealed record KeptEnvResult(bool Done, string Reason, KeptEnvState? State)
{
    /// <summary>The folders with a save of somebody's that stay beside a file keypaste stopped keeping, as <see cref="KeptEnvState.EditedCopies"/>.</summary>
    public IReadOnlyList<string> EditedCopies { get; init; } = [];

    /// <summary>Whether a file that was to go couldn't, and is in its place.</summary>
    public bool IsStillThere { get; init; }

    /// <summary>Whether keypaste stopped updating the file though what was asked wasn't done.</summary>
    public bool StoppedUpdating { get; init; }
}
