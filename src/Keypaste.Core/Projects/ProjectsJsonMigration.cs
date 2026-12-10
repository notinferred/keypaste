using System.Diagnostics.CodeAnalysis;
using System.Text.Json;
using System.Text.Json.Nodes;
using Keypaste.Core.Home;

namespace Keypaste.Core.Projects;

/// <summary>A folder release 1.0.0 linked in <c>projects.json</c> that now holds a sealed <c>.env.keypaste</c> and this computer's Yes.</summary>
/// <param name="Folder">The folder, as <c>projects.json</c> named it.</param>
/// <param name="Project">The project.</param>
/// <param name="FormerStage">
/// The stages other than dev the folder loaded before, which it no longer does: those its earlier file's references named, else its link's
/// saved stage; null when it loaded dev.
/// </param>
/// <param name="HeaderAdded">Whether its earlier file was given a project line, rather than a new file written or a sealed one found; the earlier one is kept beside it.</param>
/// <param name="StageFreed">Whether that earlier file's stage-named references now follow the stage chosen at run time.</param>
/// <param name="LoadedOnlyWhenChosen">Whether the folder was set not to load on entering it, which no folder is now.</param>
public sealed record MigratedFolder(string Folder, string Project, string? FormerStage, bool HeaderAdded, bool StageFreed, bool LoadedOnlyWhenChosen);

/// <summary>A folder release 1.0.0 linked that the migration left as it is.</summary>
/// <param name="Folder">The folder.</param>
/// <param name="Project">The project.</param>
/// <param name="Why">Why, in words a person reads after the folder.</param>
/// <param name="TriedAgain">Whether the next unlock tries it again, since what stopped it may pass.</param>
public sealed record LeftFolder(string Folder, string Project, string Why, bool TriedAgain);

/// <summary>A folder release 1.0.0 linked to a vault not unlocked yet, whose link waits in <c>projects.json</c>.</summary>
/// <param name="Folder">The folder.</param>
/// <param name="Project">The project.</param>
/// <param name="Vault">The vault file.</param>
public sealed record WaitingFolder(string Folder, string Project, string Vault);

/// <summary>What one unlock's migration did.</summary>
/// <param name="Sealed">The folders sealed and allowed.</param>
/// <param name="Left">The folders left as they are, and why.</param>
/// <param name="Waiting">The folders of other vaults, still waiting.</param>
/// <param name="Renamed">Whether <c>projects.json</c> held no link left to move and became <c>projects.json.1.0.0</c>.</param>
public sealed record ProjectsJsonMigrationResult(IReadOnlyList<MigratedFolder> Sealed, IReadOnlyList<LeftFolder> Left, IReadOnlyList<WaitingFolder> Waiting, bool Renamed)
{
    /// <summary>Nothing done.</summary>
    public static ProjectsJsonMigrationResult None { get; } = new([], [], [], false);

    /// <summary>Whether this unlock moved or left any folder of its vault, which the person is then told once.</summary>
    public bool MigratedAnything => Sealed.Count > 0 || Left.Count > 0;
}

/// <summary>How saving the vault during the move went.</summary>
public enum MigrationSave
{
    /// <summary>The vault's file holds the edit, or nothing needed saving.</summary>
    Saved = 0,

    /// <summary>Another program saved the vault meanwhile, so the edit may not be in the file.</summary>
    VaultChanged = 1,

    /// <summary>The save failed.</summary>
    Failed = 2,
}

/// <summary>The vault whose links the move handles, lent afresh for each folder and saved through whatever holds it open.</summary>
public interface IMigratingVault
{
    /// <summary>The vault's file.</summary>
    string Path { get; }

    /// <summary>Lends the open vault as it is now, with its folder allows in this home, to one read.</summary>
    /// <typeparam name="T">What the read answers.</typeparam>
    /// <param name="read">The read, which must not keep the vault.</param>
    /// <param name="value">What it answered.</param>
    /// <returns>False while the vault is locked.</returns>
    bool TryRead<T>(Func<Vault, FolderAllowances, T> read, [MaybeNullWhen(false)] out T value);

    /// <summary>Runs an edit on the open vault and saves it.</summary>
    /// <param name="edit">The edit, answering whether it changed the vault.</param>
    /// <param name="problem">Why it was not saved, otherwise empty.</param>
    /// <returns>How the save went.</returns>
    MigrationSave Save(Func<Vault, bool> edit, out string problem);
}

/// <summary>
/// Moves release 1.0.0's folder links for one vault out of <c>projects.json</c> into each folder's sealed <c>.env.keypaste</c> and this
/// computer's Yes, at that vault's unlock in the app; the folder's saved stage, autoload and command are dropped.
/// </summary>
/// <remarks>
/// <para>
/// A folder with no file gets a header-only one. A file 1.0.0 would have used for the link's project, its stage-named references to
/// that project beside any literals, is given its project line and seal, its references made stage-free, and the original is kept
/// beside it as <c>.env.keypaste.1.0.0</c>. Any other file is left and listed, since sealing it would vouch for what the person never
/// chose. A new file is written under a temporary name and renamed into place without replacing anything; an earlier one is renamed
/// aside and compared with the bytes read first, so an edit made meanwhile is never sealed unseen, and an aside file a crash left is
/// put back before anything else.
/// </para>
/// <para>
/// The vault is read afresh for each folder after its project's seal key is saved, and a key the vault's file may not hold seals nothing.
/// Each link handled is marked in <c>projects.json</c> rather than removed, which release 1.0.0 reads past; once no link is left to move,
/// the file becomes <c>projects.json.1.0.0</c>. A link whose move failed for a reason that may pass is left unmarked and tried again at
/// the next unlock; one of a vault not unlocked yet waits. Once none of a vault's links waits, the vault records that its move finished
/// in this home, and no <c>projects.json</c> is read for it again.
/// </para>
/// </remarks>
public static class ProjectsJsonMigration
{
    /// <summary>The name <c>projects.json</c> takes once no link in it is left to move.</summary>
    public const string KeptFileName = KeypasteHome.ProjectsFileName + ".1.0.0";

    /// <summary>The name an adopted folder file's 1.0.0 original is kept under, beside the sealed one.</summary>
    public const string KeptEnvFileName = MigratedEnvFiles.KeptFileName;

    /// <summary>The property marking a link handled, with how: <c>sealed</c>, <c>left</c> or <c>missing</c>.</summary>
    internal const string MarkField = "migrated";

    /// <summary>The largest <c>projects.json</c> read, as release 1.0.0 read it.</summary>
    internal const int MaximumBytes = 256 * 1024;

    private const string _again = "; tried again at the next unlock";

    // Two vaults unlocking together each rewrite projects.json.
    private static readonly Lock _gate = new();

    /// <summary>Where <c>projects.json</c> is kept once no link in it is left to move.</summary>
    /// <param name="keypasteHome">The <c>KEYPASTE_HOME</c> override, or null.</param>
    /// <returns>The path.</returns>
    public static string KeptPath(string? keypasteHome) => Path.Combine(KeypasteHome.Resolve(keypasteHome), KeptFileName);

    /// <summary>Moves the links of the vault just unlocked and lists what happened.</summary>
    /// <param name="keypasteHome">The <c>KEYPASTE_HOME</c> override, or null.</param>
    /// <param name="target">The open vault.</param>
    /// <param name="clock">When each Yes is recorded.</param>
    /// <returns>
    /// What it did; <see cref="ProjectsJsonMigrationResult.None"/> with no <c>projects.json</c>, one it cannot read, or a vault whose move
    /// already finished in this home.
    /// </returns>
    public static ProjectsJsonMigrationResult Run(string? keypasteHome, IMigratingVault target, TimeProvider clock)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(clock);

        lock (_gate)
        {
            var path = KeypasteHome.ProjectsPath(keypasteHome);

            if (!target.TryRead((_, allows) => allows.ProjectsJsonMoved, out var finished) || finished)
            {
                return ProjectsJsonMigrationResult.None;
            }

            if (Read(path) is not { } links)
            {
                // A home whose list was already kept has nothing left for this vault, so a list appearing later is never read for it.
                if (!File.Exists(path) && File.Exists(KeptPath(keypasteHome)))
                {
                    MarkFinished(target);
                }

                return ProjectsJsonMigrationResult.None;
            }

            List<MigratedFolder> moved = [];
            List<LeftFolder> left = [];
            var marked = false;

            foreach (var link in links.Waiting.Where(link => PathIdentity.SameFile(link.Vault, target.Path)).ToList())
            {
                var (mark, done, stopped) = Move(link, target, clock);

                if (done is not null)
                {
                    moved.Add(done);
                }

                if (stopped is not null)
                {
                    left.Add(stopped);
                }

                if (mark is not null)
                {
                    link.Element[MarkField] = mark;
                    links.Waiting.Remove(link);
                    marked = true;
                }
            }

            if (marked && !TryWrite(path, links.Root))
            {
                // The folders are sealed and allowed either way, and the next unlock finds them so.
                return new ProjectsJsonMigrationResult(moved, left, Waiting(links), false);
            }

            if (!links.Waiting.Any(link => PathIdentity.SameFile(link.Vault, target.Path)))
            {
                MarkFinished(target);
            }

            var renamed = links.Waiting.Count == 0 && TryKeep(path, KeptPath(keypasteHome));
            return new ProjectsJsonMigrationResult(moved, left, Waiting(links), renamed);
        }
    }

    /// <summary>The links still waiting to move, every vault's, for doctor; null when there is no <c>projects.json</c> or it cannot be read.</summary>
    /// <param name="keypasteHome">The <c>KEYPASTE_HOME</c> override, or null.</param>
    /// <returns>The links.</returns>
    public static IReadOnlyList<WaitingFolder>? Unmoved(string? keypasteHome) =>
        Read(KeypasteHome.ProjectsPath(keypasteHome)) is { } links ? Waiting(links) : null;

    private static List<WaitingFolder> Waiting(Links links) => [.. links.Waiting.Select(link => new WaitingFolder(link.Directory, link.Project, link.Vault))];

    // A mark that could not be saved is written at the next unlock that finds nothing of this vault waiting.
    private static void MarkFinished(IMigratingVault target) => target.TryRead((_, allows) => allows.TryMarkProjectsJsonMoved(out string _), out _);

    private static (string? Mark, MigratedFolder? Done, LeftFolder? Stopped) Move(Link link, IMigratingVault target, TimeProvider clock)
    {
        if (!Directory.Exists(link.Directory))
        {
            return ("missing", null, Left(link, "its folder isn't there"));
        }

        var path = Path.Combine(link.Directory, EnvReferenceFile.FileName);

        if (MigratedEnvFiles.Recover(path) is { } unrecovered)
        {
            return (null, null, Again(link, unrecovered));
        }

        if (new FileInfo(path).LinkTarget is not null)
        {
            return ("left", null, Left(link, $"its {EnvReferenceFile.FileName} is a symbolic link"));
        }

        // The seal key is saved before any file names it, and the vault read again after, so no file is sealed under a key its file may not hold.
        switch (target.Save(open => ProjectSealKey.Ensure(open, link.Project).Changed, out var unsaved))
        {
            case MigrationSave.VaultChanged:
                return (null, null, Again(link, "another program saved the vault meanwhile"));

            case MigrationSave.Failed:
                return (null, null, Again(link, $"the vault couldn't be saved: {Trimmed(unsaved)}"));
        }

        return target.TryRead((vault, allows) => Seal(link, path, vault, allows, clock), out var step)
            ? step
            : (null, null, Again(link, "the vault was locked"));
    }

    private static (string? Mark, MigratedFolder? Done, LeftFolder? Stopped) Seal(Link link, string path, Vault vault, FolderAllowances allows, TimeProvider clock)
    {
        if (vault.SaveState().Status == VaultSaveStatus.ChangedOnDisk)
        {
            return (null, null, Again(link, "another program saved the vault meanwhile"));
        }

        const string unsavedKey = "its project's seal key isn't saved in the vault";
        var found = new DiscoveredEnvFile(link.Directory, path);
        string text;
        bool headerAdded = false, stageFreed = false;
        var former = string.Equals(link.Stage, EnvProfileNames.Default, StringComparison.Ordinal) ? null : link.Stage;

        if (!File.Exists(path))
        {
            var made = FolderSeal.New(vault, link.Project);

            if (made.VaultChanged)
            {
                return (null, null, Again(link, unsavedKey));
            }

            if (!made.Sealed)
            {
                return ("left", null, Left(link, "no item is tagged into its project"));
            }

            if (!MigratedEnvFiles.TryPlace(path, made.Text, out var unwritten))
            {
                return (null, null, Again(link, $"its {EnvReferenceFile.FileName} couldn't be written: {Trimmed(unwritten)}"));
            }

            text = made.Text;
        }
        else
        {
            if (!EnvFileDiscovery.TryRead(found, out var bytes, out var unread))
            {
                return ("left", null, Left(link, $"its {EnvReferenceFile.FileName} couldn't be read: {Trimmed(unread)}"));
            }

            switch (SealedEnvFile.TryRead(bytes, out var file, out var refused))
            {
                case SealedEnvFileRead.Refused:
                    return ("left", null, Left(link, $"its {EnvReferenceFile.FileName} can't be used: {Trimmed(refused)}"));

                case SealedEnvFileRead.Read:
                    if (file!.TryVerify(vault, out var already, out _) != EnvSealCheck.Verified || already!.ProjectIn(vault)?.Name != link.Project)
                    {
                        return ("left", null, Left(link, $"its {EnvReferenceFile.FileName} names a project its seal doesn't vouch for here"));
                    }

                    text = Encoding.UTF8.GetString(bytes);

                    // A move that swapped the file in but couldn't keep its Yes left the original beside it, whose references name the stages it loaded.
                    if (KeptStages(link, out var keptStages))
                    {
                        headerAdded = true;
                        stageFreed = true;
                        former = keptStages.Count > 0 ? string.Join(", ", keptStages) : null;
                    }

                    break;

                default:
                    if (Unadoptable(bytes, link.Project, out var stages) is { } why)
                    {
                        return ("left", null, Left(link, why));
                    }

                    if (MigratedEnvFiles.HasKept(path))
                    {
                        return ("left", null, Left(link, $"a {KeptEnvFileName} is already there"));
                    }

                    var adopted = FolderSeal.Reseal(vault, bytes, link.Project);

                    if (adopted.VaultChanged)
                    {
                        return (null, null, Again(link, unsavedKey));
                    }

                    if (!adopted.Sealed)
                    {
                        return ("left", null, Left(link, $"its {EnvReferenceFile.FileName} can't be sealed: {Trimmed(adopted.Problem)}"));
                    }

                    if (!MigratedEnvFiles.TryReplaceChecked(path, bytes, adopted.Text, out var changed, out var unreplaced))
                    {
                        return (null, null, Again(link, changed ? $"its {EnvReferenceFile.FileName} changed while keypaste read it" : $"its {EnvReferenceFile.FileName} couldn't be replaced: {Trimmed(unreplaced)}"));
                    }

                    text = adopted.Text;
                    headerAdded = true;
                    stageFreed = true;

                    // 1.0.0 ran a folder's file in the stages its references named, which now follow the stage chosen, dev unless another is.
                    former = stages.Count > 0 ? string.Join(", ", stages) : null;
                    break;
            }
        }

        if (SealedEnvFile.TryRead(Encoding.UTF8.GetBytes(text), out var written, out _) != SealedEnvFileRead.Read
            || written!.TryVerify(vault, out var verified, out _) != EnvSealCheck.Verified)
        {
            return (null, null, Again(link, $"its new {EnvReferenceFile.FileName} didn't verify"));
        }

        if (!allows.TryAllow(link.Directory, verified!.ProjectId, verified.ShownText, clock.GetUtcNow(), out var unallowed))
        {
            return (null, null, Again(link, $"this computer's Yes for it couldn't be kept: {Trimmed(unallowed)}"));
        }

        return ("sealed", new MigratedFolder(link.Directory, link.Project, former, headerAdded, stageFreed, !link.Autoload), null);
    }

    /// <summary>Whether the folder keeps a 1.0.0 original this move would adopt for the link's project, with the stages other than dev it named.</summary>
    private static bool KeptStages(Link link, out IReadOnlyList<string> stages)
    {
        stages = [];
        var kept = Path.Combine(link.Directory, KeptEnvFileName);
        return File.Exists(kept)
            && EnvFileDiscovery.TryRead(new DiscoveredEnvFile(link.Directory, kept), out var bytes, out _)
            && SealedEnvFile.TryRead(bytes, out _, out _) == SealedEnvFileRead.NoHeader
            && Unadoptable(bytes, link.Project, out stages) is null;
    }

    private static LeftFolder Left(Link link, string why) => new(link.Directory, link.Project, why, TriedAgain: false);

    private static LeftFolder Again(Link link, string why) => new(link.Directory, link.Project, why + _again, TriedAgain: true);

    /// <summary>
    /// Why a file with no project line is left rather than sealed for the project, or null when release 1.0.0 would have used it for
    /// that project: stage-named references to it alone, beside any literals; with the stages other than dev that it named.
    /// </summary>
    private static string? Unadoptable(byte[] bytes, string project, out IReadOnlyList<string> stages)
    {
        stages = [];

        if (!EnvReferenceFile.TryParse(bytes, out var document))
        {
            return $"its {EnvReferenceFile.FileName} can't be read: {Trimmed(document.Problems[0].Message)}";
        }

        if (document.Lines.Any(line => line.Reference is EntryReference))
        {
            return "its file holds item references";
        }

        // 1.0.0 refused a reference without a stage, so such a file was never one it used.
        if (document.Lines.Any(line => line.Reference is StageFreeReference))
        {
            return "its file holds references with no stage, which 1.0.0 didn't read";
        }

        var references = document.Lines.Select(line => line.Reference).OfType<EnvReference>().ToList();
        var named = references.Select(reference => reference.Project).Distinct(StringComparer.Ordinal).ToList();

        if (named.Count == 0)
        {
            return "its file names no project's variables";
        }

        if (named.Count > 1)
        {
            return "its file names several projects";
        }

        if (!string.Equals(named[0], project, StringComparison.Ordinal))
        {
            return $"its file names project {EntryNameSanitizer.Sanitize(named[0]).Text}";
        }

        stages = [.. references.Select(reference => reference.Profile).Where(stage => !string.Equals(stage, EnvProfileNames.Default, StringComparison.Ordinal)).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)];
        return null;
    }

    private static bool TryWrite(string path, JsonObject root)
    {
        try
        {
            HomeFiles.Replace(path, Encoding.UTF8.GetBytes(root.ToJsonString(new JsonSerializerOptions { WriteIndented = true })));
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static bool TryKeep(string path, string kept)
    {
        try
        {
            HomeFiles.MoveWithoutReplacing(path, kept);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static string Trimmed(string problem) => problem.TrimEnd('.');

    /// <summary>The file's links not yet marked, each with its element so the mark goes where it was read; null with no file or one that cannot be read.</summary>
    private static Links? Read(string path)
    {
        try
        {
            if (!File.Exists(path) || new FileInfo(path).Length > MaximumBytes)
            {
                return null;
            }

            if (JsonNode.Parse(File.ReadAllBytes(path)) is not JsonObject root || root["projects"] is not JsonArray projects)
            {
                return null;
            }

            List<Link> waiting = [.. projects.OfType<JsonObject>().Where(element => !element.ContainsKey(MarkField)).Select(Link.Of).OfType<Link>()];
            return new Links(root, waiting);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException)
        {
            return null;
        }
    }

    private sealed record Links(JsonObject Root, List<Link> Waiting);

    /// <summary>One 1.0.0 link: <c>vault</c>, <c>project</c> and <c>directory</c> required, <c>stage</c> and <c>autoload</c> optional, <c>command</c> ignored.</summary>
    private sealed record Link(JsonObject Element, string Vault, string Project, string Directory, string Stage, bool Autoload)
    {
        internal static Link? Of(JsonObject element)
        {
            if (Text(element, "vault") is not { } vault
                || Text(element, "project") is not { } project
                || Text(element, "directory") is not { } directory
                || !Path.IsPathFullyQualified(vault)
                || !Path.IsPathFullyQualified(directory))
            {
                return null;
            }

            var stage = Text(element, "stage") is { } named && EnvProfileNames.IsValid(named, out _) ? named : EnvProfileNames.Default;
            var autoload = element["autoload"] is not JsonValue value || value.GetValueKind() != JsonValueKind.False;
            return new Link(element, vault, project, directory, stage, autoload);
        }

        private static string? Text(JsonObject element, string name) =>
            element[name] is JsonValue value && value.GetValueKind() == JsonValueKind.String && value.GetValue<string>() is { Length: > 0 } text ? text : null;
    }
}
