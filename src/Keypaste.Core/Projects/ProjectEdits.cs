namespace Keypaste.Core.Projects;

/// <summary>One item a deleted or renamed environment changes, and the tags it carries for it.</summary>
/// <param name="Entry">The item.</param>
/// <param name="Tags">Its own tags that name the environment, member tags only.</param>
public sealed record ProjectTagged(EntryName Entry, IReadOnlyList<string> Tags)
{
    /// <inheritdoc/>
    public bool Equals(ProjectTagged? other) =>
        other is not null && Entry == other.Entry && Tags.SequenceEqual(other.Tags, StringComparer.Ordinal);

    /// <inheritdoc/>
    public override int GetHashCode() => HashCode.Combine(Entry, Tags.Count);
}

/// <summary>
/// What deleting an environment does, read before anything is written: its own items, under <c>env/&lt;environment&gt;</c> and
/// in no other environment, go to the recycle bin; every other item tagged into it loses those tags and stays.
/// </summary>
/// <remarks>
/// Nothing outside the environment is deleted: an item another environment also holds is untagged like a login is, and so is one that
/// an item staying behind references. A recycled item is restored from Trash with its tags, which brings the environment back.
/// </remarks>
public sealed class ProjectDeletion
{
    private ProjectDeletion(string project, IReadOnlyList<EntryName> toTrash, IReadOnlyList<ProjectTagged> toUntag, IReadOnlyList<EntryName> loosened, bool recycles)
    {
        Project = project;
        ToTrash = toTrash;
        ToUntag = toUntag;
        Loosened = loosened;
        Recycles = recycles;
    }

    /// <summary>The environment.</summary>
    public string Project { get; }

    /// <summary>Its own items, which go to the recycle bin.</summary>
    public IReadOnlyList<EntryName> ToTrash { get; }

    /// <summary>Whether <see cref="ToTrash"/> can be restored afterwards: false in a vault that keeps no recycle bin, which deletes them.</summary>
    public bool Recycles { get; }

    /// <summary>The other items tagged into it, which lose those tags and stay where they are.</summary>
    public IReadOnlyList<ProjectTagged> ToUntag { get; }

    /// <summary>Those of <see cref="ToUntag"/> that then carry no protected stage's tag, so an agent's request for one need not be asked live.</summary>
    public IReadOnlyList<EntryName> Loosened { get; }

    /// <summary>Whether deleting it writes to the vault. An empty project's record is marked as well, so a yes given for the project ends with it.</summary>
    public bool ChangesVault { get; private init; }

    /// <summary>Reads what deleting <paramref name="project"/> does, writing nothing.</summary>
    /// <param name="vault">The open vault.</param>
    /// <param name="project">The environment.</param>
    /// <returns>The deletion; both lists empty when no item is tagged into it.</returns>
    public static ProjectDeletion Preview(Vault vault, string project)
    {
        ArgumentNullException.ThrowIfNull(vault);
        ArgumentNullException.ThrowIfNull(project);

        var (trash, untag) = ProjectEdit.Part(vault, ProjectEdit.Members(vault, project), entry => IsOwn(vault, entry, project));

        return new ProjectDeletion(project, trash, untag, ProjectEdit.Loosened(vault, untag), vault.RecyclesItems)
        {
            ChangesVault = trash.Count > 0 || untag.Count > 0 || ProjectRecords.Find(vault, project) is not null,
        };
    }

    /// <summary>Deletes the environment as previewed, or nothing when the vault no longer holds what the preview read.</summary>
    /// <param name="vault">The open vault, which the caller saves.</param>
    /// <param name="problem">Why nothing was written, or empty.</param>
    /// <returns>Whether anything was written.</returns>
    public bool TryApply(Vault vault, out string problem)
    {
        ArgumentNullException.ThrowIfNull(vault);

        var now = Preview(vault, Project);

        if (!now.ToTrash.SequenceEqual(ToTrash) || !now.ToUntag.SequenceEqual(ToUntag) || !now.Loosened.SequenceEqual(Loosened) || now.Recycles != Recycles)
        {
            problem = $"'{EntryNameSanitizer.Sanitize(Project).Text}' changed since this was shown, so nothing was deleted; look at it again";
            return false;
        }

        if (!now.ChangesVault)
        {
            problem = $"no item is in '{EntryNameSanitizer.Sanitize(Project).Text}'";
            return false;
        }

        ProjectRecords.Delete(vault, Project);

        foreach (var kept in ToUntag)
        {
            vault.RemoveTags(kept.Entry, kept.Tags);
        }

        foreach (var entry in ToTrash)
        {
            vault.RemoveEntry(entry, out _);
        }

        problem = string.Empty;
        return true;
    }

    private static bool IsOwn(Vault vault, EntryName entry, string project) =>
        EnvConvention.IsHomeGroup(vault.GroupNamesOf(entry) ?? [], project)
        && (vault.Tags(entry) ?? []).Select(ProjectTag.Read).Where(tag => tag.Kind == ProjectTagKind.Member)
            .All(tag => string.Equals(tag.Project, project, StringComparison.Ordinal));
}

/// <summary>
/// What renaming an environment does, read before anything is written: every <c>env:&lt;old&gt;[:stage]</c> tag becomes
/// <c>env:&lt;new&gt;[:stage]</c>, and its own group <c>env/&lt;old&gt;</c> becomes <c>env/&lt;new&gt;</c>, so its own items
/// stay its own; its record (<see cref="ProjectRecords"/>) takes the new name and keeps its IDs.
/// </summary>
public sealed class ProjectRename
{
    private ProjectRename(string project, string renamed, IReadOnlyList<ProjectTagged> retagged, bool movesGroup, string? refusal)
    {
        Project = project;
        Renamed = renamed;
        Retagged = retagged;
        MovesGroup = movesGroup;
        Refusal = refusal;
    }

    /// <summary>The environment's name now.</summary>
    public string Project { get; }

    /// <summary>Its new name.</summary>
    public string Renamed { get; }

    /// <summary>Each item tagged into it, with the tags that change.</summary>
    public IReadOnlyList<ProjectTagged> Retagged { get; }

    /// <summary>Whether its own group, <c>env/&lt;old&gt;</c>, is there and is renamed with it.</summary>
    public bool MovesGroup { get; }

    /// <summary>Why it cannot be renamed, or null.</summary>
    public string? Refusal { get; }

    /// <summary>The tag an old one becomes, its stage kept.</summary>
    /// <param name="tag">A member tag of the environment.</param>
    /// <param name="renamed">The new name.</param>
    /// <returns>The new tag.</returns>
    public static string Retag(string tag, string renamed)
    {
        var read = ProjectTag.Read(tag);
        return read.Environment is { } stage && !string.Equals(tag, $"{ProjectTag.Prefix}{read.Project}", StringComparison.Ordinal)
            ? $"{ProjectTag.Prefix}{renamed}:{stage}"
            : $"{ProjectTag.Prefix}{renamed}";
    }

    /// <summary>Reads what renaming <paramref name="project"/> to <paramref name="renamed"/> does, writing nothing.</summary>
    /// <param name="vault">The open vault.</param>
    /// <param name="project">The environment.</param>
    /// <param name="renamed">Its new name.</param>
    /// <returns>The rename, or why not in <see cref="Refusal"/>.</returns>
    public static ProjectRename Preview(Vault vault, string project, string renamed)
    {
        ArgumentNullException.ThrowIfNull(vault);
        ArgumentNullException.ThrowIfNull(project);
        ArgumentNullException.ThrowIfNull(renamed);

        var retagged = ProjectEdit.Members(vault, project);
        var movesGroup = vault.ReadGroupPaths().Contains(EnvConvention.GroupPath(project), StringComparer.Ordinal);
        string? refusal = null;

        if (!EnvConvention.IsValidProject(renamed, out var invalid))
        {
            refusal = invalid;
        }
        else if (string.Equals(project, renamed, StringComparison.Ordinal))
        {
            refusal = "the new name is the one it has";
        }
        else if (ProjectCatalog.Read(vault).Find(renamed) is not null)
        {
            refusal = $"'{EntryNameSanitizer.Sanitize(renamed).Text}' is already a project; choose another name";
        }
        else if (movesGroup && vault.ReadGroupPaths().Contains(EnvConvention.GroupPath(renamed), StringComparer.Ordinal))
        {
            refusal = $"the group {EnvConvention.GroupPath(renamed)} is already there; rename or move it first";
        }
        else if (retagged.Count == 0)
        {
            refusal = $"no item is in '{EntryNameSanitizer.Sanitize(project).Text}'";
        }

        return new ProjectRename(project, renamed, retagged, movesGroup, refusal);
    }

    /// <summary>Renames the environment as previewed, or nothing when the vault no longer holds what the preview read.</summary>
    /// <param name="vault">The open vault, which the caller saves.</param>
    /// <param name="problem">Why nothing was written, or empty.</param>
    /// <returns>Whether anything was written.</returns>
    public bool TryApply(Vault vault, out string problem)
    {
        ArgumentNullException.ThrowIfNull(vault);

        var now = Preview(vault, Project, Renamed);

        if ((now.Refusal ?? Refusal) is { } refused)
        {
            problem = refused;
            return false;
        }

        if (!now.Retagged.SequenceEqual(Retagged) || now.MovesGroup != MovesGroup)
        {
            problem = $"'{EntryNameSanitizer.Sanitize(Project).Text}' changed since this was shown, so nothing was renamed; look at it again";
            return false;
        }

        // Read before the rename moves them: which entries sit in the project's own group.
        var home = Retagged.Where(tagged => EnvConvention.IsHomeGroup(vault.GroupNamesOf(tagged.Entry) ?? [], Project)).ToHashSet();

        // The group first: its rename refuses a collision whole, before any tag has changed.
        if (MovesGroup && vault.RenameGroup(EnvConvention.GroupPath(Project), Renamed, out _) != GroupOutcome.Renamed)
        {
            problem = $"the group {EnvConvention.GroupPath(Project)} could not be renamed";
            return false;
        }

        // An empty project that has the name already is deleted by this, so nothing said of it passes to this one.
        ProjectRecords.Delete(vault, Renamed);

        // The record before the tags: a tag still spelling the old name goes on meaning this project, where a new one would name no project yet.
        vault.SettleMemberships();
        ProjectRecords.Rename(vault, Project, Renamed);

        foreach (var tagged in Retagged)
        {
            var entry = MovesGroup && home.Contains(tagged)
                ? new EntryName(EnvConvention.GroupPath(Renamed), tagged.Entry.Title) { Uuid = tagged.Entry.Uuid }
                : tagged.Entry;
            vault.RenameTags(entry, [.. tagged.Tags.Select(tag => (tag, Retag(tag, Renamed)))]);
        }

        problem = string.Empty;
        return true;
    }
}

/// <summary>
/// What renaming one stage of an environment does, read before anything is written: every <c>env:&lt;environment&gt;:&lt;old&gt;</c>
/// tag becomes <c>env:&lt;environment&gt;:&lt;new&gt;</c>, and the project's record keeps the stage's ID under the new name.
/// </summary>
/// <remarks>
/// <c>dev</c> is refused either way: it is the stage a command uses when it names none, and its tag is <c>env:&lt;environment&gt;</c>
/// with no stage, so renaming it would leave every command naming no stage with nothing to run, and renaming to it would fold
/// one stage into another.
/// </remarks>
public sealed class StageRename
{
    private StageRename(string project, string stage, string renamed, IReadOnlyList<ProjectTagged> retagged, string? refusal)
    {
        Project = project;
        Stage = stage;
        Renamed = renamed;
        Retagged = retagged;
        Refusal = refusal;
    }

    /// <summary>The environment.</summary>
    public string Project { get; }

    /// <summary>The stage's name now.</summary>
    public string Stage { get; }

    /// <summary>Its new name.</summary>
    public string Renamed { get; }

    /// <summary>Each item tagged into the stage, with the tags that change.</summary>
    public IReadOnlyList<ProjectTagged> Retagged { get; }

    /// <summary>Why it cannot be renamed, or null.</summary>
    public string? Refusal { get; }

    /// <summary>Whether the stage stops or starts being protected, which a front end says before asking: true when it becomes protected, false when it stops, null when neither.</summary>
    public bool? BecomesProtected =>
        EnvProfileNames.IsProtected(Stage) == EnvProfileNames.IsProtected(Renamed) ? null : EnvProfileNames.IsProtected(Renamed);

    /// <summary>Reads what renaming the stage does, writing nothing.</summary>
    /// <param name="vault">The open vault.</param>
    /// <param name="project">The environment.</param>
    /// <param name="stage">The stage.</param>
    /// <param name="renamed">Its new name.</param>
    /// <returns>The rename, or why not in <see cref="Refusal"/>.</returns>
    public static StageRename Preview(Vault vault, string project, string stage, string renamed)
    {
        ArgumentNullException.ThrowIfNull(vault);
        ArgumentNullException.ThrowIfNull(project);
        ArgumentNullException.ThrowIfNull(stage);
        ArgumentNullException.ThrowIfNull(renamed);

        var retagged = ProjectEdit.MembersOf(vault, project, stage);
        var stages = ProjectCatalog.Read(vault).Find(project)?.Environments.Select(environment => environment.Name).ToList() ?? [];
        string? refusal = null;

        if (string.Equals(stage, EnvProfileNames.Default, StringComparison.Ordinal))
        {
            refusal = "dev can't be renamed: it is the stage a command uses when it names none, and items tagged env:<project> are in it";
        }
        else if (!EnvProfileNames.IsValid(renamed, out var invalid))
        {
            refusal = invalid;
        }
        else if (string.Equals(stage, renamed, StringComparison.Ordinal))
        {
            refusal = "the new name is the one it has";
        }
        else if (string.Equals(renamed, EnvProfileNames.Default, StringComparison.Ordinal) || stages.Contains(renamed, StringComparer.Ordinal))
        {
            refusal = $"{renamed} is already a stage of {EntryNameSanitizer.Sanitize(project).Text}";
        }
        else if (retagged.Count == 0)
        {
            refusal = $"no item is in {EntryNameSanitizer.Sanitize(project).Text}/{stage}";
        }

        return new StageRename(project, stage, renamed, retagged, refusal);
    }

    /// <summary>Renames the stage as previewed, or nothing when the vault no longer holds what the preview read.</summary>
    /// <param name="vault">The open vault, which the caller saves.</param>
    /// <param name="problem">Why nothing was written, or empty.</param>
    /// <returns>Whether anything was written.</returns>
    public bool TryApply(Vault vault, out string problem)
    {
        ArgumentNullException.ThrowIfNull(vault);

        var now = Preview(vault, Project, Stage, Renamed);

        if ((now.Refusal ?? Refusal) is { } refused)
        {
            problem = refused;
            return false;
        }

        if (!now.Retagged.SequenceEqual(Retagged))
        {
            problem = $"{EntryNameSanitizer.Sanitize(Project).Text}/{Stage} changed since this was shown, so nothing was renamed; look at it again";
            return false;
        }

        if (!ProjectTag.TryFor(Project, Renamed, out var tag, out var invalid))
        {
            problem = invalid;
            return false;
        }

        // An empty stage of the new name ends first, and the record changes before the tags, as in a project's rename.
        ProjectRecords.Delete(vault, Project, Renamed);
        vault.SettleMemberships();
        ProjectRecords.RenameStage(vault, Project, Stage, Renamed);

        foreach (var tagged in Retagged)
        {
            vault.RenameTags(tagged.Entry, [.. tagged.Tags.Select(old => (old, tag))]);
        }

        problem = string.Empty;
        return true;
    }
}

/// <summary>
/// What removing one stage of an environment does, read before anything is written: its own items, under <c>env/&lt;environment&gt;</c>
/// and in no other stage or environment, go to the recycle bin; every other item in it loses the stage's tag and stays.
/// </summary>
/// <remarks>
/// <para>
/// An own item that an item staying behind references stays too, untagged, so no other stage loses a value with this one. A recycled
/// item keeps its history and is restored from Trash with its tags, which brings the stage back under a new ID, its old one kept
/// as an earlier ID so what was refused for it still is.
/// </para>
/// <para><c>dev</c> is refused, as <see cref="StageRename"/> refuses it: it is the stage a command uses when it names none.</para>
/// </remarks>
public sealed class StageRemoval
{
    private StageRemoval(string project, string stage, IReadOnlyList<EntryName> toTrash, IReadOnlyList<ProjectTagged> toUntag, IReadOnlyList<EntryName> loosened, bool recycles, string? refusal)
    {
        Project = project;
        Stage = stage;
        Recycles = recycles;
        ToTrash = toTrash;
        ToUntag = toUntag;
        Loosened = loosened;
        Refusal = refusal;
    }

    /// <summary>The environment.</summary>
    public string Project { get; }

    /// <summary>The stage.</summary>
    public string Stage { get; }

    /// <summary>The stage's own items, which go to the recycle bin.</summary>
    public IReadOnlyList<EntryName> ToTrash { get; }

    /// <summary>Whether <see cref="ToTrash"/> can be restored afterwards: false in a vault that keeps no recycle bin, which deletes them.</summary>
    public bool Recycles { get; }

    /// <summary>The other items in the stage, which lose its tag and stay where they are.</summary>
    public IReadOnlyList<ProjectTagged> ToUntag { get; }

    /// <summary>Those of <see cref="ToUntag"/> that then carry no protected stage's tag, so an agent's request for one need not be asked live.</summary>
    public IReadOnlyList<EntryName> Loosened { get; }

    /// <summary>Why it cannot be removed, or null.</summary>
    public string? Refusal { get; }

    /// <summary>Reads what removing the stage does, writing nothing.</summary>
    /// <param name="vault">The open vault.</param>
    /// <param name="project">The environment.</param>
    /// <param name="stage">The stage.</param>
    /// <returns>The removal, or why not in <see cref="Refusal"/>.</returns>
    public static StageRemoval Preview(Vault vault, string project, string stage)
    {
        ArgumentNullException.ThrowIfNull(vault);
        ArgumentNullException.ThrowIfNull(project);
        ArgumentNullException.ThrowIfNull(stage);

        var tagged = ProjectEdit.MembersOf(vault, project, stage);
        var refusal = string.Equals(stage, EnvProfileNames.Default, StringComparison.Ordinal)
            ? "dev can't be removed: it is the stage a command uses when it names none"
            : tagged.Count == 0 ? $"no item is in {EntryNameSanitizer.Sanitize(project).Text}/{stage}" : null;
        var (trash, untag) = ProjectEdit.Part(vault, tagged, entry => IsOwn(vault, entry, project, stage));

        return new StageRemoval(project, stage, trash, untag, ProjectEdit.Loosened(vault, untag), vault.RecyclesItems, refusal);
    }

    /// <summary>Removes the stage as previewed, or nothing when the vault no longer holds what the preview read.</summary>
    /// <param name="vault">The open vault, which the caller saves.</param>
    /// <param name="problem">Why nothing was written, or empty.</param>
    /// <returns>Whether anything was written.</returns>
    public bool TryApply(Vault vault, out string problem)
    {
        ArgumentNullException.ThrowIfNull(vault);

        var now = Preview(vault, Project, Stage);

        if ((now.Refusal ?? Refusal) is { } refused)
        {
            problem = refused;
            return false;
        }

        if (!now.ToTrash.SequenceEqual(ToTrash) || !now.ToUntag.SequenceEqual(ToUntag) || !now.Loosened.SequenceEqual(Loosened) || now.Recycles != Recycles)
        {
            problem = $"{EntryNameSanitizer.Sanitize(Project).Text}/{Stage} changed since this was shown, so nothing was removed; look at it again";
            return false;
        }

        ProjectRecords.Delete(vault, Project, Stage);

        foreach (var kept in ToUntag)
        {
            vault.RemoveTags(kept.Entry, kept.Tags);
        }

        foreach (var entry in ToTrash)
        {
            vault.RemoveEntry(entry, out _);
        }

        problem = string.Empty;
        return true;
    }

    private static bool IsOwn(Vault vault, EntryName entry, string project, string stage) =>
        EnvConvention.IsHomeGroup(vault.GroupNamesOf(entry) ?? [], project)
        && (vault.Tags(entry) ?? []).Select(ProjectTag.Read).Where(tag => tag.Kind == ProjectTagKind.Member)
            .All(tag => string.Equals(tag.Project, project, StringComparison.Ordinal) && string.Equals(tag.Environment, stage, StringComparison.Ordinal));
}

/// <summary>A folder's <c>.env.keypaste</c> pointed at a renamed environment, written only when asked, and sealed again when it was sealed.</summary>
/// <remarks>A sealed file's project line takes the new name too; its ID, which decides, stays. A file whose seal held before is sealed again under its project's key, so the person's own rename never asks to seal it again.</remarks>
public static class ProjectReferenceRename
{
    /// <summary>How many of a reference file's lines name the environment, and the file as it reads under the new name.</summary>
    /// <param name="vault">The open vault, whose project key seals the file again.</param>
    /// <param name="path">The reference file.</param>
    /// <param name="project">The environment's old name.</param>
    /// <param name="renamed">Its new name.</param>
    /// <param name="text">The file with every <c>kp://&lt;old&gt;/</c> reference naming the new name; empty when none does.</param>
    /// <param name="problem">Why a file that is there could not be read, otherwise empty.</param>
    /// <returns>How many references change; zero when the file is missing, unreadable or names none.</returns>
    public static int Plan(Vault vault, string path, string project, string renamed, out string text, out string problem)
    {
        ArgumentNullException.ThrowIfNull(project);
        ArgumentNullException.ThrowIfNull(renamed);

        return Rewrite(vault, path, $"{KpReferences.Scheme}{project}/", $"{KpReferences.Scheme}{renamed}/", (project, renamed), out text, out problem);
    }

    /// <summary>How many of a reference file's lines name one stage of the environment, and the file as it reads under the stage's new name.</summary>
    /// <param name="vault">The open vault, whose project key seals the file again.</param>
    /// <param name="path">The reference file.</param>
    /// <param name="project">The environment.</param>
    /// <param name="stage">The stage's old name.</param>
    /// <param name="renamed">Its new name.</param>
    /// <param name="text">The file with every <c>kp://&lt;environment&gt;/&lt;old&gt;/</c> reference naming the new stage; empty when none does.</param>
    /// <param name="problem">Why a file that is there could not be read, otherwise empty.</param>
    /// <returns>How many references change.</returns>
    public static int PlanStage(Vault vault, string path, string project, string stage, string renamed, out string text, out string problem)
    {
        ArgumentNullException.ThrowIfNull(project);
        ArgumentNullException.ThrowIfNull(stage);
        ArgumentNullException.ThrowIfNull(renamed);

        return Rewrite(vault, path, $"{KpReferences.Scheme}{project}/{stage}/", $"{KpReferences.Scheme}{project}/{renamed}/", null, out text, out problem);
    }

    private static int Rewrite(Vault vault, string path, string from, string to, (string From, string To)? header, out string text, out string problem)
    {
        ArgumentNullException.ThrowIfNull(vault);
        ArgumentNullException.ThrowIfNull(path);

        text = string.Empty;

        if (!DotEnvFile.TryRead(path, out var bytes, out _, out problem) || !DotEnv.TryDecode(bytes, out var read, out problem))
        {
            return 0;
        }

        var wasSealed = SealedEnvFile.TryRead(bytes, out var before, out _) == SealedEnvFileRead.Read
            && before!.TryVerify(vault, out _, out _) == EnvSealCheck.Verified;
        var changed = 0;
        var lines = read.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');

        if (wasSealed && header is { } names && lines[0] == SealedEnvFile.Header(names.From, before!.ProjectId))
        {
            lines[0] = SealedEnvFile.Header(names.To, before.ProjectId);
            changed++;
        }

        for (var i = 0; i < lines.Length; i++)
        {
            var equals = lines[i].IndexOf('=', StringComparison.Ordinal);

            if (lines[i].TrimStart().StartsWith('#', StringComparison.Ordinal) || equals < 0)
            {
                continue;
            }

            var value = lines[i][(equals + 1)..];
            var quote = value.StartsWith('"', StringComparison.Ordinal) ? "\"" : string.Empty;

            if (value[quote.Length..].StartsWith(from, StringComparison.Ordinal))
            {
                lines[i] = string.Concat(lines[i].AsSpan(0, equals + 1), quote, to, value.AsSpan(quote.Length + from.Length));
                changed++;
            }
        }

        text = changed > 0 ? string.Join('\n', lines) : string.Empty;

        // Sealed again only when its seal held before, so a rename never seals an edit nobody looked at.
        if (changed > 0 && wasSealed && FolderSeal.Reseal(vault, Encoding.UTF8.GetBytes(text), project: null) is { Sealed: true, VaultChanged: false } resealed)
        {
            text = resealed.Text;
        }

        return changed;
    }

    /// <summary>Writes what <see cref="Plan"/> made over the file.</summary>
    /// <param name="path">The reference file.</param>
    /// <param name="text">The renamed text.</param>
    /// <param name="error">Why nothing was written, otherwise empty.</param>
    /// <returns>Whether the file was written.</returns>
    public static bool TryWrite(string path, string text, out string error) => EnvReferenceFile.TryWrite(path, text, replace: true, out error);
}

/// <summary>What deleting and renaming an environment and its stages share.</summary>
internal static class ProjectEdit
{
    /// <summary>Every live item tagged into the environment, with its member tags for it, in the vault's order.</summary>
    internal static IReadOnlyList<ProjectTagged> Members(Vault vault, string project) =>
    [
        .. vault.ReadTags()
            .Where(tagged => !ReservedGroups.IsReserved(tagged.Name.GroupPath))
            .Select(tagged => new ProjectTagged(
                tagged.Name,
                [.. tagged.Tags.Where(tag => ProjectTag.Read(tag) is { Kind: ProjectTagKind.Member } read && string.Equals(read.Project, project, StringComparison.Ordinal))]))
            .Where(tagged => tagged.Tags.Count > 0),
    ];

    /// <summary>Every live item tagged into one stage of the environment, with its member tags for that stage.</summary>
    internal static IReadOnlyList<ProjectTagged> MembersOf(Vault vault, string project, string stage) =>
    [
        .. Members(vault, project)
            .Select(tagged => tagged with { Tags = [.. tagged.Tags.Where(tag => string.Equals(ProjectTag.Read(tag).Environment, stage, StringComparison.Ordinal))] })
            .Where(tagged => tagged.Tags.Count > 0),
    ];

    /// <summary>Which members go to the recycle bin and which stay, losing their tags: an own item stays when an item that stays references it.</summary>
    internal static (IReadOnlyList<EntryName> Trash, IReadOnlyList<ProjectTagged> Untag) Part(Vault vault, IReadOnlyList<ProjectTagged> members, Func<EntryName, bool> isOwn)
    {
        var references = vault.ReadReferences();
        var going = members.Where(member => isOwn(member.Entry)).Select(member => member.Entry.Uuid ?? string.Empty).ToHashSet(StringComparer.OrdinalIgnoreCase);

        // An item kept for its reference keeps those it references in turn.
        while (going.RemoveWhere(references.Where(held => !going.Contains(held.Key)).SelectMany(held => held.Value).ToHashSet(StringComparer.OrdinalIgnoreCase).Contains) > 0)
        {
        }

        var parted = members.ToLookup(member => going.Contains(member.Entry.Uuid ?? string.Empty));
        return ([.. parted[true].Select(member => member.Entry)], [.. parted[false]]);
    }

    /// <summary>The items an edit leaves in no protected stage, by the tags it takes off them.</summary>
    internal static IReadOnlyList<EntryName> Loosened(Vault vault, IEnumerable<ProjectTagged> untagged) =>
    [
        .. untagged.Where(kept => EnvProfileNames.LosesProtection(vault.Tags(kept.Entry) ?? [], kept.Tags)).Select(kept => kept.Entry),
    ];
}
