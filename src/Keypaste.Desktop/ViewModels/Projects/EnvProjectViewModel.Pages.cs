using System.Security.Cryptography;
using Keypaste.Core;
using Keypaste.Core.Projects;
using Keypaste.Desktop.Presentation;
using Keypaste.Desktop.Resources;
using Keypaste.Desktop.Session;
using Keypaste.Desktop.ViewModels.Shell;

namespace Keypaste.Desktop.ViewModels.Projects;

// The project's pages: its table, its folders on this computer and what agents can read; and the import check, which any of them can open.
internal sealed partial class EnvProjectViewModel
{
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowsValues), nameof(ShowsHere), nameof(ShowsAgents))]
    internal partial ProjectPage Page { get; private set; }

    internal bool ShowsValues => Page == ProjectPage.Values;

    internal bool ShowsHere => Page == ProjectPage.Here;

    internal bool ShowsAgents => Page == ProjectPage.Agents;

    [RelayCommand]
    internal void ShowPage(ProjectPage page)
    {
        Table.EndEdit();
        LeaveFolders(page);
        Page = page;

        if (page == ProjectPage.Agents)
        {
            Agents.Read();
        }

        // A switch pressed twice must stay chosen, though it had already let go.
        OnPropertyChanged(string.Empty);
    }

    private void LeaveFolders(ProjectPage? next)
    {
        if (ShowsHere && next != ProjectPage.Here)
        {
            Files.Leave();
        }
    }

    /// <summary>Whether the window has room for one environment only.</summary>
    internal bool IsNarrow
    {
        get => Table.IsNarrow;
        set
        {
            if (Table.IsNarrow != value)
            {
                Table.IsNarrow = value;
                OnPropertyChanged(nameof(IsNarrow));
            }
        }
    }

    /// <summary>The import check that is open, or null.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsImporting))]
    internal partial ImportCheckViewModel? Import { get; private set; }

    internal bool IsImporting => Import is not null;

    /// <summary>What an environment's menu offers; dev, which a command uses when it names none, keeps its name and stays, and says why.</summary>
    internal IReadOnlyList<TableMenuChoice> EnvironmentMenu(string environment)
    {
        var stays = string.Equals(environment, EnvProfileNames.Default, StringComparison.Ordinal);
        var shown = EntryNameSanitizer.Sanitize(environment).Text;
        return
        [
            .. OffersCopyValues(environment) ? [new TableMenuChoice(Strings.CopyValuesFromLabel, "layers", Changes.Command(() => BeginCopyValuesCommand.Execute(null)))] : Array.Empty<TableMenuChoice>(),
            new TableMenuChoice(Strings.CopyAsDotEnv, "copy", new RelayCommand(() => _ = Copy.CopyAsync(environment))),
            .. stays || Table.IsSaved(environment)
                ?
                [
                    new TableMenuChoice(Strings.RenameEnvironmentLabel, "pencil", stays ? null : Changes.Command(() => BeginRenameEnvironment(environment))) { StartsGroup = true },
                    new TableMenuChoice(UseText.DeleteEnvironmentLabel(shown), "trash", stays ? null : Changes.Command(() => BeginRemoveEnvironment(environment))) { IsDanger = !stays, Why = stays ? UseText.EnvironmentStays(shown) : null },
                ]
                : Array.Empty<TableMenuChoice>(),
        ];
    }

    /// <summary>Checks the <c>.env</c> text an item holds, in its notes or an attachment.</summary>
    /// <param name="item">The item.</param>
    internal void CheckItem(EntryName item)
    {
        string? held = null;

        if (!_session.Read(vault => EnvImport.TryTextOf(vault, item, out held, out _), false) || held is null)
        {
            _report(UseText.HoldsNoEnvText(EntryNameSanitizer.Sanitize(item.Title).Text));
            return;
        }

        _ = CheckAsync(held, null);
    }

    /// <summary>Has the person choose a .env, and checks it.</summary>
    [RelayCommand(CanExecute = nameof(CanChange))]
    private async Task ImportFileAsync()
    {
        Table.EndEdit();

        if (_picker is not null && await _picker.PickDotEnvAsync(Files.Folders is [var first, ..] ? first.Path : null).ConfigureAwait(true) is { } path)
        {
            await CheckFileAsync(path).ConfigureAwait(true);
        }
    }

    /// <summary>Checks a chosen or dropped .env, or the one a folder holds.</summary>
    /// <param name="path">The file or folder.</param>
    internal Task CheckFileAsync(string path) => CheckFileAsync(path, null);

    private async Task CheckFileAsync(string path, string? environment)
    {
        var file = Path.GetFullPath(path);

        if (Directory.Exists(file))
        {
            if (FolderEnvScan.Candidates(file) is not [var found, ..])
            {
                _report(UseText.NoEnvIn(ShownPath.Of(file)));
                return;
            }

            file = found;
        }

        byte[] bytes = [];

        try
        {
            if (new FileInfo(file).Length > DotEnv.MaximumBytes)
            {
                _report(UseText.NotAnEnvFile(ShownPath.Of(file)));
                return;
            }

            bytes = await File.ReadAllBytesAsync(file).ConfigureAwait(true);

            if (!DotEnv.TryDecode(bytes, out var text, out _))
            {
                _report(UseText.NotAnEnvFile(ShownPath.Of(file)));
                return;
            }

            await CheckAsync(text, file, SHA256.HashData(bytes), environment).ConfigureAwait(true);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            _report(UseText.CouldntReadFile(ShownPath.Of(file)));
        }
        finally
        {
            CryptographicOperations.ZeroMemory(bytes);
        }
    }

    /// <summary>Shows what a .env brings, writing nothing.</summary>
    /// <param name="text">What it holds.</param>
    /// <param name="file">The file it was read from, or null for text that was pasted.</param>
    /// <param name="fileRead">The hash of what the file held, by which it is known to be the same when it is removed.</param>
    /// <param name="environment">The environment that gets the values at first, or null for the one the file's name says.</param>
    internal async Task CheckAsync(string text, string? file, byte[]? fileRead = null, string? environment = null)
    {
        if (ReadOnlyReason is { } refusal)
        {
            _announce(refusal, ToastTone.Information);
            return;
        }

        _ = DotEnv.TryParse(text, out var document);

        if (document.Variables.Count == 0)
        {
            if (file is null)
            {
                _announce(Strings.NothingToImport, ToastTone.Information);
            }
            else
            {
                _report(UseText.NotAnEnvFile(ShownPath.Of(file)));
            }

            return;
        }

        var isKept = file is not null && string.Equals(Path.GetFileName(file), ProjectFilesViewModel.FileName, StringComparison.Ordinal);
        var facts = isKept ? await _connections.Files.LookAsync(Path.GetDirectoryName(file!)!).ConfigureAwait(true) : default;

        if (_left || !_session.IsUnlocked)
        {
            return;
        }

        _report(null);
        Table.EndEdit();
        Table.CloseBlankNewKey();
        CloseImport();
        Import = new ImportCheckViewModel(Table, document, file, fileRead, environment ?? EnvironmentOf(file), facts, Clipboard, ImportAsync, CloseImport);
    }

    // A file named for an environment, such as .env.staging, gives its values to that one; anything else to the first that shows.
    private string EnvironmentOf(string? file)
    {
        var suffix = file is null ? string.Empty : Path.GetExtension(file).TrimStart('.');
        return Table.Environments.FirstOrDefault(environment => suffix.Length > 0 && (environment.Equals(suffix, StringComparison.OrdinalIgnoreCase) || (environment == "prod" && suffix == "production")))
            ?? Table.InView ?? Table.Environments[0];
    }

    private async Task ImportAsync()
    {
        if (Import is not { } check)
        {
            return;
        }

        var changes = check.Changes(Clipboard);
        var (count, held, folder, keeps, read) = (check.Count, check.Holds, check.OffersFileChoice ? Path.GetDirectoryName(check.File!) : null, check.KeepsFile, check.FileRead);
        var keep = new EnvFileKeep(check.Git, check is { ShowsIgnore: true, IgnoresFirst: true }) { Imported = read };
        IReadOnlyList<string> reached = check.Environments;

        try
        {
            if (await Table.WriteAsync([.. Table.Beginning(), .. changes], Strings.RedoImport).ConfigureAwait(true) is not (true, var undo))
            {
                return;
            }

            var offer = Table.Undoing(undo);
            Table.TakeOver(changes);
            CloseImport();
            Table.Reload();
            _projectsChanged();
            var finished = await FinishFileAsync().ConfigureAwait(true);
            var updated = finished?.Settles is null ? await Files.UpdateAsync(reached).ConfigureAwait(true) : null;
            Table.SayWritten(UseText.ImportedKeys(count), finished is null || updated?.Settles is not null ? updated : finished, offer);
        }
        finally
        {
            changes.ForEach(change => change.Dispose());
        }

        async Task<SaveNote?> FinishFileAsync()
        {
            if (folder is null || held is null)
            {
                return null;
            }

            var problem = keeps ? await _connections.Files.KeepAsync(Name, folder, held, keep).ConfigureAwait(true) : await _connections.Files.RemoveImportedAsync(Name, folder, held, read ?? []).ConfigureAwait(true);

            if (problem is not null)
            {
                _report(EntryNameSanitizer.SanitizeProse(problem, 1024).Text);
                return null;
            }

            return keeps ? Files.NoteOf(folder, Strings.KeypasteKeepsEnvUpToDate) : new SaveNote(Strings.EnvRemoved);
        }
    }

    [RelayCommand]
    private void CloseImport()
    {
        var closed = Import;
        Import = null;
        closed?.Dispose();
    }
}
