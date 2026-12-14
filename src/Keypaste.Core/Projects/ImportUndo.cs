namespace Keypaste.Core.Projects;

/// <summary>What undoing a conversion does to one file.</summary>
public enum ImportUndoAction
{
    /// <summary>It is as the conversion left it, so undoing puts it back.</summary>
    Undoes = 0,

    /// <summary>It is already as it was before the conversion, or the conversion did not touch it; nothing is done.</summary>
    NothingToUndo = 1,

    /// <summary>It changed since the conversion, or could not be read, so it is left as it is.</summary>
    ChangedSince = 2,
}

/// <summary>One step of undoing a conversion, in the order they run.</summary>
public enum ImportUndoStep
{
    /// <summary><c>.env</c> is written back with its original bytes.</summary>
    DotEnv = 0,

    /// <summary>The <c>.env.keypaste</c> the conversion wrote is removed.</summary>
    ReferenceFile = 1,

    /// <summary>The line the conversion added to <c>.gitignore</c> is taken out, or the file it created removed.</summary>
    GitIgnore = 2,

    /// <summary>The chosen variables leave the stage and the record is deleted, and the vault is saved.</summary>
    Vault = 3,
}

/// <summary>How far undoing a conversion got.</summary>
/// <param name="Done">The steps that ran, in order.</param>
/// <param name="Failed">The step that failed, after which nothing ran; null when every step ran.</param>
/// <param name="Problem">Why it failed, naming files and never a value; empty otherwise.</param>
public sealed record ImportUndoResult(IReadOnlyList<ImportUndoStep> Done, ImportUndoStep? Failed, string Problem)
{
    /// <summary>Whether every step ran.</summary>
    public bool Succeeded => Failed is null;
}

/// <summary>
/// Undoes one "Import and convert to references": puts <c>.env</c> back byte for byte, removes the <c>.env.keypaste</c> and
/// the <c>.gitignore</c> line it added, and, if asked, the variables it added; each only while it is as the conversion left it.
/// </summary>
/// <remarks>
/// <para>
/// <see cref="Prepare"/> reads and writes nothing in the folder, and says what undoing does to each thing and what changed
/// since and is left alone. <see cref="Apply"/> checks each again just before it acts. <c>.env</c> comes back first, so
/// the values are in the folder again before anything else changes, and a failure at any step stops the rest and keeps the
/// record, so undoing can be tried again.
/// </para>
/// <para>
/// It holds the original file's bytes from <see cref="Prepare"/> until <see cref="Apply"/> or <see cref="Dispose"/>
/// zeroes them; they are written nowhere but back to <c>.env</c>.
/// </para>
/// </remarks>
public sealed class ImportUndo : IDisposable
{
    private readonly byte[] _original;

    private ImportUndo(ImportRecord record, byte[] original)
    {
        Record = record;
        _original = original;
    }

    /// <summary>The conversion undone.</summary>
    public ImportRecord Record { get; }

    /// <summary>Why it cannot be undone at all, naming files and never a value; null when it can.</summary>
    public string? Refusal { get; private init; }

    /// <summary>What undoing does to <c>.env</c>.</summary>
    public ImportUndoAction DotEnv { get; private init; } = ImportUndoAction.NothingToUndo;

    /// <summary>What undoing does to <c>.env.keypaste</c>.</summary>
    public ImportUndoAction ReferenceFile { get; private init; } = ImportUndoAction.NothingToUndo;

    /// <summary>What undoing does to <c>.gitignore</c>.</summary>
    public ImportUndoAction GitIgnore { get; private init; } = ImportUndoAction.NothingToUndo;

    /// <summary>The keys of the added variables undoing can remove, in the order they were added.</summary>
    public IReadOnlyList<string> RemovableKeys => [.. Removable.Select(variable => variable.Key)];

    /// <summary>The keys of the added variables changed or moved since, which undoing leaves as they are.</summary>
    public IReadOnlyList<string> ChangedKeys => [.. ChangedVariables.Select(variable => variable.Key)];

    /// <summary>The added variables still on their item with the value the conversion wrote: the only ones undoing can remove.</summary>
    private List<ImportedVariable> Removable { get; init; } = [];

    /// <summary>The added variables changed or moved since, which undoing leaves as they are.</summary>
    private IReadOnlyList<ImportedVariable> ChangedVariables { get; init; } = [];

    /// <summary>The <c>.env</c> put back.</summary>
    public string DotEnvPath => Record.DotEnvPath;

    /// <summary>The reference file the conversion wrote.</summary>
    public string ReferencePath => Path.Combine(Record.Folder, EnvReferenceFile.FileName);

    /// <summary>The folder's ignore file.</summary>
    public string GitIgnorePath => Path.Combine(Record.Folder, Projects.GitIgnore.FileName);

    /// <summary>Whether undoing would change anything.</summary>
    public bool DoesAnything =>
        Refusal is null
        && (DotEnv == ImportUndoAction.Undoes || ReferenceFile == ImportUndoAction.Undoes || GitIgnore == ImportUndoAction.Undoes || Removable.Count > 0);

    /// <summary>Reads what undoing a conversion would do, writing nothing.</summary>
    /// <param name="vault">The open vault holding the record, only read.</param>
    /// <param name="record">The conversion, from <see cref="ImportRecords.Latest"/>.</param>
    /// <param name="home">This keypaste home's identity; a record another home made is refused.</param>
    /// <returns>The plan, or why there is none in <see cref="Refusal"/>.</returns>
    public static ImportUndo Prepare(Vault vault, ImportRecord record, string? home)
    {
        ArgumentNullException.ThrowIfNull(vault);
        ArgumentNullException.ThrowIfNull(record);

        if (home is null || !string.Equals(record.Home, home, StringComparison.Ordinal))
        {
            return new ImportUndo(record, []) { Refusal = "this import was made on another computer, and only that computer can undo it" };
        }

        if (Outside(record) is { } outside)
        {
            return new ImportUndo(record, []) { Refusal = outside };
        }

        if (vault.ReadImportOriginal(record.Id) is not { } original)
        {
            return new ImportUndo(record, []) { Refusal = "the vault no longer holds what this import did, so it cannot be undone" };
        }

        var (removable, changed) = JudgeVariables(vault, record, original);

        return new ImportUndo(record, original)
        {
            DotEnv = JudgeDotEnv(record.DotEnvPath, original),
            ReferenceFile = JudgeReferenceFile(Path.Combine(record.Folder, EnvReferenceFile.FileName), record.References),
            GitIgnore = JudgeGitIgnore(Path.Combine(record.Folder, Projects.GitIgnore.FileName), Path.GetFileName(record.DotEnvPath), record.GitIgnore),
            Removable = removable,
            ChangedVariables = changed,
        };
    }

    /// <summary>Runs each step that undoes something, in order, checking each again first and stopping at the first that fails.</summary>
    /// <param name="writeVault">Runs the vault step's edit on the open vault and saves it.</param>
    /// <param name="removeVariables">Whether <see cref="Removable"/>'s variables leave the stage, each only while still unchanged.</param>
    /// <returns>How far it got, and why it stopped.</returns>
    public ImportUndoResult Apply(VaultWriter writeVault, bool removeVariables)
    {
        ArgumentNullException.ThrowIfNull(writeVault);

        List<ImportUndoStep> done = [];

        try
        {
            if ((Refusal ?? Outside(Record)) is { } refusal)
            {
                return new ImportUndoResult(done, ImportUndoStep.DotEnv, refusal);
            }

            if (DotEnv == ImportUndoAction.Undoes)
            {
                if (JudgeDotEnv(DotEnvPath, _original) != ImportUndoAction.Undoes)
                {
                    return new ImportUndoResult(done, ImportUndoStep.DotEnv, $"{DotEnvPath} appeared since this was shown, so nothing was undone; look at it again");
                }

                if (!DotEnvFile.TryWrite(DotEnvPath, _original, replace: false, out var writeError))
                {
                    return new ImportUndoResult(done, ImportUndoStep.DotEnv, $"{DotEnvPath}: {writeError}");
                }

                if (Record.Mode is { } mode && !OperatingSystem.IsWindows())
                {
                    TryKeepMode(DotEnvPath, mode);
                }

                done.Add(ImportUndoStep.DotEnv);
            }

            if (ReferenceFile == ImportUndoAction.Undoes)
            {
                if (JudgeReferenceFile(ReferencePath, Record.References) != ImportUndoAction.Undoes || !TryDelete(ReferencePath))
                {
                    return new ImportUndoResult(done, ImportUndoStep.ReferenceFile, $"{ReferencePath} changed since this was shown, or could not be removed, so it was kept");
                }

                done.Add(ImportUndoStep.ReferenceFile);
            }

            if (GitIgnore == ImportUndoAction.Undoes)
            {
                if (!TryTakeOutLine(GitIgnorePath, Path.GetFileName(DotEnvPath), Record.GitIgnore!))
                {
                    return new ImportUndoResult(done, ImportUndoStep.GitIgnore, $"{GitIgnorePath} changed since this was shown, or could not be written, so it was kept");
                }

                done.Add(ImportUndoStep.GitIgnore);
            }

            string? stopped = null;
            var failure = writeVault(vault =>
            {
                if (removeVariables && Removable.Count > 0)
                {
                    var (stillRemovable, _) = JudgeVariables(vault, Record, _original);
                    var store = new EnvStore(vault);

                    foreach (var variable in Removable.Where(stillRemovable.Contains))
                    {
                        if (store.Remove(Record.Project, Record.Stage, variable.Key, variable.Entry).Outcome is not (EnvRemoveOutcome.FieldRemoved or EnvRemoveOutcome.ItemTrashed))
                        {
                            stopped = $"{variable.Key} could not be removed from {EntryName.Shown(variable.Entry)}";
                            return false;
                        }
                    }
                }

                vault.ForgetImport(Record.Id);
                return true;
            });

            if ((failure ?? stopped) is { } problem)
            {
                return new ImportUndoResult(done, ImportUndoStep.Vault, problem);
            }

            done.Add(ImportUndoStep.Vault);
            return new ImportUndoResult(done, null, string.Empty);
        }
        finally
        {
            Dispose();
        }
    }

    /// <summary>Zeroes the original file's bytes.</summary>
    public void Dispose() => CryptographicOperations.ZeroMemory(_original);

    private static ImportUndoAction JudgeDotEnv(string path, byte[] original)
    {
        if (!File.Exists(path) && !Directory.Exists(path))
        {
            return ImportUndoAction.Undoes;
        }

        if (!DotEnvFile.TryRead(path, out var bytes, out _, out _))
        {
            return ImportUndoAction.ChangedSince;
        }

        var same = CryptographicOperations.FixedTimeEquals(bytes, original);
        CryptographicOperations.ZeroMemory(bytes);
        return same ? ImportUndoAction.NothingToUndo : ImportUndoAction.ChangedSince;
    }

    private static ImportUndoAction JudgeReferenceFile(string path, string? written)
    {
        if (written is null || (!File.Exists(path) && !Directory.Exists(path)))
        {
            return ImportUndoAction.NothingToUndo;
        }

        return DotEnvFile.TryRead(path, out var bytes, out _, out _) && bytes.AsSpan().SequenceEqual(Encoding.UTF8.GetBytes(written))
            ? ImportUndoAction.Undoes
            : ImportUndoAction.ChangedSince;
    }

    /// <summary>
    /// Why the record cannot be undone here: its <c>.env</c> path is not one keypaste converted, its folder is not on this
    /// computer, or one of the three files it would write leads outside the folder, through a link; null when each is inside.
    /// </summary>
    /// <remarks>A record comes from a vault another program can edit, so undoing writes only these three names in this one folder.</remarks>
    private static string? Outside(ImportRecord record)
    {
        var path = record.DotEnvPath;
        var name = Path.GetFileName(path);

        if (!Path.IsPathFullyQualified(path)
            || !string.Equals(Path.GetFullPath(path), path, StringComparison.Ordinal)
            || name.Length == 0
            || string.Equals(name, EnvReferenceFile.FileName, PathIdentity.Comparison)
            || string.Equals(name, Projects.GitIgnore.FileName, PathIdentity.Comparison))
        {
            return $"this import names {path}, which is not a file keypaste converts, so nothing can be undone";
        }

        if (!Directory.Exists(record.Folder))
        {
            return $"there is no folder at {record.Folder} on this computer";
        }

        var folder = PathIdentity.Canonical(record.Folder);

        foreach (var target in new[] { path, Path.Combine(record.Folder, EnvReferenceFile.FileName), Path.Combine(record.Folder, Projects.GitIgnore.FileName) })
        {
            if (!string.Equals(Path.GetDirectoryName(PathIdentity.Canonical(target)), folder, PathIdentity.Comparison))
            {
                return $"{target} leads outside {record.Folder}, so nothing can be undone";
            }
        }

        return null;
    }

    /// <summary>
    /// Undoes only when the file is exactly what it was before followed by the one line the conversion appends, as
    /// <see cref="Projects.GitIgnore.EnsureIgnored"/> writes it.
    /// </summary>
    private static ImportUndoAction JudgeGitIgnore(string path, string name, GitIgnoreBefore? recorded)
    {
        if (recorded is null)
        {
            return ImportUndoAction.NothingToUndo;
        }

        try
        {
            if (!File.Exists(path))
            {
                return recorded.Existed ? ImportUndoAction.ChangedSince : ImportUndoAction.NothingToUndo;
            }

            // A .gitignore the conversion created is removed, so one that is a link now is not the file it made.
            if (!recorded.Existed && new FileInfo(path).LinkTarget is not null)
            {
                return ImportUndoAction.ChangedSince;
            }

            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            return JudgeGitIgnore(stream, name, recorded);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return ImportUndoAction.ChangedSince;
        }
    }

    private static ImportUndoAction JudgeGitIgnore(FileStream stream, string name, GitIgnoreBefore recorded)
    {
        if (stream.Length > Projects.GitIgnore.MaximumBytes || stream.Length < recorded.Length)
        {
            return ImportUndoAction.ChangedSince;
        }

        var current = new byte[stream.Length];
        stream.ReadExactly(current);
        var prefix = current.AsSpan(0, (int)recorded.Length);

        if (!string.Equals(Convert.ToHexStringLower(SHA256.HashData(prefix)), recorded.Digest, StringComparison.Ordinal))
        {
            return ImportUndoAction.ChangedSince;
        }

        if (current.LongLength == recorded.Length)
        {
            return ImportUndoAction.NothingToUndo;
        }

        var newline = prefix.IndexOf("\r\n"u8) >= 0 ? "\r\n" : "\n";
        var separator = prefix.Length == 0 || prefix[^1] == (byte)'\n' ? string.Empty : newline;
        var added = Encoding.UTF8.GetBytes(separator + "/" + name + newline);

        return current.AsSpan((int)recorded.Length).SequenceEqual(added) ? ImportUndoAction.Undoes : ImportUndoAction.ChangedSince;
    }

    /// <summary>
    /// Takes the conversion's line out of <c>.gitignore</c> in place, cutting the file back to what it held before, so its
    /// permissions, its ACL and a link to it stay; a <c>.gitignore</c> the conversion created is removed instead.
    /// </summary>
    /// <remarks>The file is judged again through the handle that cuts it, so nothing written in between is lost.</remarks>
    private static bool TryTakeOutLine(string path, string name, GitIgnoreBefore recorded)
    {
        try
        {
            if (!recorded.Existed && recorded.Length == 0)
            {
                if (JudgeGitIgnore(path, name, recorded) != ImportUndoAction.Undoes)
                {
                    return false;
                }

                File.Delete(path);
                return true;
            }

            using var stream = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);

            if (JudgeGitIgnore(stream, name, recorded) != ImportUndoAction.Undoes)
            {
                return false;
            }

            stream.SetLength(recorded.Length);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>The added variables still as the conversion wrote them, each held once on its item; and those changed or moved since. A variable gone since is in neither.</summary>
    private static (List<ImportedVariable> Removable, List<ImportedVariable> Changed) JudgeVariables(Vault vault, ImportRecord record, byte[] original)
    {
        List<ImportedVariable> removable = [];
        List<ImportedVariable> changed = [];

        if (record.Added.Count == 0)
        {
            return (removable, changed);
        }

        Dictionary<string, string> written = new(StringComparer.Ordinal);

        // The parser takes a string, as every .env read does; FolderAdoption held the same text when it converted.
        if (Core.DotEnv.TryDecode(original, out var text, out _) && Core.DotEnv.TryParse(text, out var document))
        {
            foreach (var variable in document.Variables)
            {
                written[variable.Key] = variable.Value;
            }
        }

        var listing = EnvResolution.List(vault, record.Project, record.Stage);

        foreach (var variable in record.Added)
        {
            var holding = Enumerable.Range(0, listing.Variables.Count)
                .Where(index => string.Equals(listing.Variables[index].Key, variable.Key, StringComparison.Ordinal))
                .ToList();

            if (holding.Count == 0)
            {
                continue;
            }

            var unchanged = holding.Count == 1
                && listing.Sources[holding[0]].Entry == variable.Entry
                && written.TryGetValue(variable.Key, out var value)
                && string.Equals(listing.Variables[holding[0]].Value, value, StringComparison.Ordinal);

            (unchanged ? removable : changed).Add(variable);
        }

        return (removable, changed);
    }

    private static bool TryDelete(string path)
    {
        try
        {
            File.Delete(path);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    [System.Runtime.Versioning.UnsupportedOSPlatform("windows")]
    private static void TryKeepMode(string path, UnixFileMode mode)
    {
        try
        {
            File.SetUnixFileMode(path, mode);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // The bytes are back; the file keeps the owner-only mode it was written with, which reveals less.
        }
    }
}
