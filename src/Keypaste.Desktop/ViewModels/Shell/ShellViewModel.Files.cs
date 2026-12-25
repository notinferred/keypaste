using Keypaste.Core;
using Keypaste.Core.Import;
using Keypaste.Core.Ownership;
using Keypaste.Desktop.ViewModels.Items;
using Keypaste.Desktop.ViewModels.Projects;
using Keypaste.Desktop.ViewModels.Sheets;

namespace Keypaste.Desktop.ViewModels.Shell;

/// <summary>Files dropped on the window, and files the system or a second start names while a vault is open.</summary>
internal sealed partial class ShellViewModel
{
    private Action? _openHanded;

    /// <summary>What the file's kind makes of a drop anywhere on the shell: an import for what keypaste can import, otherwise an attachment to the open item; null when nothing here takes it.</summary>
    internal FileDrop? OfferFile(string path)
    {
        ArgumentNullException.ThrowIfNull(path);

        if (TakesNoFile || !HandedFile.IsWholeFile(path))
        {
            return null;
        }

        var name = Shown(Path.GetFileName(path));

        if (!CanImport && (IsVaultOrExport(path) || IsDotEnv(name)))
        {
            return null;
        }

        if (IsVaultOrExport(path))
        {
            return new FileDrop($"Import {name}", () => OpenImport(path), OnItem: false, Icon: "download");
        }

        if (IsDotEnv(name))
        {
            if (Content is EnvSetsViewModel { IsAdding: true } adding)
            {
                return adding.OfferDotEnv(path, name);
            }

            if (Content is EnvSetsViewModel { OpenProject: { PendingDrop: { } draft } current })
            {
                return new FileDrop($"Import {name} into {Shown(current.Name)}", Take, OnItem: false, Icon: "braces", Draft: draft);

                void Take()
                {
                    if (!TakesNoFile && Content is EnvSetsViewModel { IsAdding: false } screen && ReferenceEquals(current, screen.OpenProject))
                    {
                        current.ReviewDrop(draft, path);
                    }
                }
            }

            return (Content as EnvSetsViewModel)?.OpenProject?.Name is { } project
                ? new FileDrop($"Import {name} into {Shown(project)}", () => ReviewDotEnv(_itemsVault, project, path), OnItem: false, Icon: "braces")
                : _picker is null ? null
                : new FileDrop($"Import {name}", () => OpenImportSheetAsync(ImportKind.DotEnv, path), OnItem: false, Icon: "braces");
        }

        return ItemTakingFiles is { Selected: { } item, Detail: { } detail } && detail.Attachments.RefusalOfDropped(path) is null
            ? new FileDrop($"Attach {name} to {item.DisplayTitle}", () => _ = detail.Attachments.AddDroppedAsync(path), OnItem: true)
            : null;
    }

    private static bool IsVaultOrExport(string path) =>
        KdbxImport.TryProbe(path, out _, out _) || Core.Import.ExportImport.Recognize(path, Core.Import.ExportImport.Readers) is not null;

    // Nothing is attached while a form in this view holds work, which an attachment's write and refresh would go past.
    private EntriesViewModel? ItemTakingFiles => Content is EntriesViewModel { HoldsNoForm: true, Selected: not null, Detail: not null } entries ? entries : null;

    /// <summary>Says a file that reached the window after all was not taken, since a platform may only name it once it is dropped.</summary>
    internal void RefuseFile(string path)
    {
        ArgumentNullException.ThrowIfNull(path);

        var refusal = !CanImport && (IsVaultOrExport(path) || IsDotEnv(Shown(Path.GetFileName(path))))
            ? VaultForScreens.Session.Changes.ReadOnlyNote
            : ItemTakingFiles?.Detail?.Attachments.RefusalOfDropped(path);
        ShowToast(refusal ?? $"keypaste can't take {Shown(Path.GetFileName(path))} here. It imports vaults, exports and .env files, and attaches other files to an open item.", ToastTone.Information);
    }

    /// <summary>What "Lock … and open …?" says while it is asked over the window, or null.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasHandedPrompt))]
    internal partial string? HandedPrompt { get; private set; }

    /// <summary>Where the file asked about is, so the person sees which one this is before answering.</summary>
    [ObservableProperty]
    internal partial string? HandedLocation { get; private set; }

    internal bool HasHandedPrompt => HandedPrompt is not null;

    /// <summary>
    /// Asks before a file the system or a second start named may lock this vault to go to the unlock screen. Nothing outside
    /// this process can answer, what is already up here is left as it is, and a file the unlock screen would refuse never costs the person their session.
    /// </summary>
    /// <param name="path">The file.</param>
    /// <param name="open">Locks and offers the file; runs only on the person's answer, past the discard ask for any draft.</param>
    internal void AskOpenHanded(string path, Action open)
    {
        ArgumentNullException.ThrowIfNull(path);
        ArgumentNullException.ThrowIfNull(open);

        if (_disposed)
        {
            return;
        }

        var name = Shown(Path.GetFileName(path));

        if (RefusalOfHanded(path, name) is { } refusal)
        {
            ShowToast(refusal, ToastTone.Information);
            return;
        }

        if (TakesNoFile)
        {
            ShowToast($"keypaste left {name} unopened. Answer what's open here, then open it again.", ToastTone.Information);
            return;
        }

        _openHanded = open;
        HandedLocation = DisplayTextSanitizer.Escaped(path);
        HandedPrompt = $"Lock {VaultName} and open {name}?";
    }

    private string? RefusalOfHanded(string path, string name) =>
        !HandedFile.IsLocal(path) ? $"keypaste won't open {name} from a network location it was handed. Lock this vault and choose it with Open a vault instead."
        : _session.VaultPath is { } open && PathIdentity.SameFile(path, open) ? $"{name} is already open."
        : !KdbxHeader.IsVaultFile(path) ? $"keypaste can't open {name}: it isn't there, or it isn't a readable KeePass vault."
        : null;

    [RelayCommand]
    private void KeepVault() => CloseHandedPrompt();

    [RelayCommand]
    private void LockAndOpen()
    {
        var open = _openHanded;
        CloseHandedPrompt();

        if (open is not null)
        {
            Leave(open);
        }
    }

    private void CloseHandedPrompt()
    {
        _openHanded = null;
        HandedLocation = null;
        HandedPrompt = null;
    }

    private bool TakesNoFile =>
        _disposed || HasImport || HasDiscardPrompt || HasHandedPrompt || HasShare || HasGeneratorPopover || HasGeneratorHistory || IsWaitingForTouch || Authority?.IsAsking == true;

    private static string Shown(string text) => DisplayTextSanitizer.Sanitize(text).Text;

    // A .env.keypaste holds references for a project to read, not values to import.
    private static bool IsDotEnv(string name) =>
        !name.EndsWith(".keypaste", StringComparison.OrdinalIgnoreCase)
        && (name.Equals(".env", StringComparison.OrdinalIgnoreCase)
            || name.StartsWith(".env.", StringComparison.OrdinalIgnoreCase)
            || name.EndsWith(".env", StringComparison.OrdinalIgnoreCase));

    private void ReviewDotEnv(VaultSection vault, string project, string path) => Leave(() =>
    {
        ShowProject(project, vault);
        (Content as EnvSetsViewModel)?.OpenProject?.Folder.ReviewChosen(path);
    });
}
