using Keypaste.Core;
using Keypaste.Core.Projects;
using Keypaste.Desktop.Resources;

namespace Keypaste.Desktop.Session;

/// <summary>The .env files of one open vault, as its keeper has them.</summary>
/// <param name="keeper">The keeper, or null where no vault is kept open, which then has no folders.</param>
internal sealed class KeptProjectFiles(EnvFileKeeper? keeper) : IProjectFiles
{
    public event EventHandler? Changed
    {
        add => keeper?.Changed += value;
        remove => keeper?.Changed -= value;
    }

    public IReadOnlyList<ProjectFolder> FoldersOf(string project) =>
        [.. (keeper?.Files?.Folders ?? []).Where(folder => string.Equals(folder.Project, project, StringComparison.Ordinal)).Select(ProjectFolder.Of)];

    public Task<string?> LinkAsync(string project, string folder, string environment) => DoAsync(files => files.Link(folder, project, environment));

    public Task<EnvFileStopped> UnlinkAsync(string folder) => StoppedAsync(files => files.Unlink(folder));

    public Task<string?> RelinkAsync(string folder, string moved) => DoAsync(files => files.Move(folder, moved));

    public Task<EnvFileFacts> LookAsync(string folder) => AskAsync(
        files =>
        {
            var git = files.GitIn(folder, out var isInHistory);
            return new EnvFileFacts(git, isInHistory == true || git == KeptEnvGit.Tracked) { SyncedBy = SyncedFolder.Of(PathIdentity.Canonical(folder)) };
        },
        new EnvFileFacts(KeptEnvGit.Unknown, false));

    public Task<bool> NeedsImportAsync(string project, string folder, string environment) =>
        AskAsync(files => files.Preview(folder, KeptEnvFiles.FileName, project, environment).NeedsImport.Count > 0, false);

    public Task<string?> KeepAsync(string project, string folder, string environment, EnvFileKeep keep) => AskAsync(
        files =>
        {
            if (files.Unsaveable is { } refusal)
            {
                return Said(refusal);
            }

            if (keep.IgnoreInGit && files.IgnoreInGit(folder, KeptEnvFiles.FileName, out var error) == GitIgnoreOutcome.Failed)
            {
                return Said(error);
            }

            // An import may bring in what somebody typed in a file that is already kept.
            if (files.Folders.FirstOrDefault(held => PathIdentity.SameFile(held.Path, folder)) is { File: { Status: not KeptEnvStatus.NotKept } kept })
            {
                files.Refresh();
                return string.Equals(kept.Stage, environment, StringComparison.Ordinal) ? null : Said(files.Switch(folder, KeptEnvFiles.FileName, environment));
            }

            var preview = files.Preview(folder, KeptEnvFiles.FileName, project, environment);

            // What it can't hold is asked about once it is written, so nothing counts as told here.
            return Said(files.TurnOn(preview with { Git = preview.Git < keep.Told ? preview.Git : keep.Told, LeftOut = [] }, keep.Reader, keep.Imported));
        },
        Strings.VaultIsLocked);

    public Task<string?> HoldAsync(string folder, string environment) => DoAsync(files => files.Switch(folder, KeptEnvFiles.FileName, environment));

    public Task<EnvFileStopped> StopAsync(string folder, bool removeFile) => StoppedAsync(files => files.TurnOff(folder, KeptEnvFiles.FileName, removeFile));

    public Task<string?> RemoveImportedAsync(string project, string folder, string environment, byte[] read) => DoAsync(files => files.RemoveImported(folder, project, environment, read));

    public Task<string?> FixAsync(ProjectFolder folder) => AskAsync(
        files =>
        {
            if (folder.Stop == EnvFileStop.NotIgnored && files.IgnoreInGit(folder.Path, KeptEnvFiles.FileName, out var error) == GitIgnoreOutcome.Failed)
            {
                return Said(error);
            }

            if (folder.Stop == EnvFileStop.FileDeleted && files.Difference(folder.Path, KeptEnvFiles.FileName) is { Status: KeptEnvStatus.Removed } removed)
            {
                return Said(files.PutBack(removed));
            }

            files.Refresh();
            return null;
        },
        Strings.VaultIsLocked);

    public Task<string?> WriteAnywayAsync(ProjectFolder folder) => DoAsync(files => files.AcceptGit(folder.Path, KeptEnvFiles.FileName, folder.File!.Git));

    public Task<string?> ConfirmAsync(ProjectFolder folder) => DoAsync(files => files.Confirm(folder.File!));

    public Task<string?> GoWithoutAsync(ProjectFolder folder) => DoAsync(files => files.GoWithout(folder.File!));

    public Task<string?> WriteForAsync(string folder, KeptEnvReader reader) => DoAsync(files => files.SetReader(folder, KeptEnvFiles.FileName, reader));

    public Task ToldOfPrivateKeysAsync(ProjectFolder folder) => AskAsync(
        files =>
        {
            files.ToldOfPrivateKeys(folder.File!);
            return true;
        },
        false);

    public Task<HandChanges?> HandEditsAsync(string folder) => keeper?.Files is { } files ? Task.Run(() => Read(files, folder)) : Task.FromResult<HandChanges?>(null);

    public Task<string?> SettleAsync(HandChanges shown, bool take) => DoAsync(files => take ? files.Take(shown.Shown!) : files.PutBack(shown.Shown!));

    public async Task FollowAsync()
    {
        try
        {
            await (keeper?.Working ?? Task.CompletedTask).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            // Each folder that wasn't written says so itself.
        }
    }

    private static HandChanges? Read(KeptEnvFiles files, string folder)
    {
        try
        {
            return files.Difference(folder, KeptEnvFiles.FileName) is not { } shown ? null : new HandChanges([.. shown.Rows.Select(Edit)])
            {
                Environment = shown.Stage,
                Unreadable = shown.Status == KeptEnvStatus.Unreadable ? Shown(shown.Why) : null,
                Refusal = shown.Refusal.Length > 0 ? Shown(shown.Refusal) : null,
                Shown = shown,
            };
        }
        catch (ObjectDisposedException)
        {
            return null;
        }

        static HandEdit Edit(KeptEnvRow row) => new(row.Name)
        {
            Value = row.InFile,
            Refusal = row.Refusal.Length > 0 ? Shown(row.Refusal) : null,
            AlsoIn = row.AlsoIn,
            ChangedInKeypasteToo = row.ChangedInVaultToo,
        };
    }

    private Task<T> AskAsync<T>(Func<KeptEnvFiles, T> ask, T locked) => keeper?.AskAsync(ask, locked) ?? Task.FromResult(locked);

    private Task<string?> DoAsync(Func<KeptEnvFiles, KeptEnvResult> act) => AskAsync(files => Said(act(files)), Strings.VaultIsLocked);

    private Task<EnvFileStopped> StoppedAsync(Func<KeptEnvFiles, KeptEnvResult> act) => AskAsync(
        files =>
        {
            var done = act(files);
            return new EnvFileStopped(Said(done), done.EditedCopies);
        },
        new EnvFileStopped(Strings.VaultIsLocked, []));

    /// <summary>What came of something, for the person, or null when it was done.</summary>
    internal static string? Said(KeptEnvResult done) => done.Done ? null
        : string.Join(' ', ((string?[])[done.Reason == KeptEnvFiles.ChangedSinceRead ? Strings.EnvChangedSoItStays : Said(done.Reason), done.IsStillThere ? Strings.EnvIsStillThere : null, done.StoppedUpdating ? Strings.StoppedUpdatingEnv + "." : null]).OfType<string>());

    private static string Said(string reason) => UseText.ThatWasntDone(Shown(reason));

    private static string Shown(string reason) => EntryNameSanitizer.SanitizeProse(reason.TrimEnd('.'), 1024).Text;
}
