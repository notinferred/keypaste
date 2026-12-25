using Keypaste.Core;
using Keypaste.Core.Ownership;
using Keypaste.Desktop.Resources;
using Keypaste.Desktop.Session;

namespace Keypaste.Desktop.ViewModels.Projects;

/// <summary>Blank opens a draft. Its folder choice stays here until the first variable is saved in this unlock.</summary>
internal sealed partial class ProjectSetupViewModel : ObservableObject, IDisposable
{
    private readonly EnvProjectViewModel _project;
    private readonly AppVaultSession _session;
    private readonly IVaultFilePicker? _picker;
    private readonly Action<string?> _report;
    private readonly Action _reload;
    private SessionLifetime? _lifetime;
    private ProjectFolderChoice? _pending;
    private CancellationTokenSource? _selection;
    private bool _saved;

    internal ProjectSetupViewModel(EnvProjectViewModel project, AppVaultSession session, IVaultFilePicker? picker, Action<string?> report, Action reload)
    {
        _project = project;
        _session = session;
        _picker = picker;
        _report = report;
        _reload = reload;
        _session.Changes.Follow(ChooseCommand);
    }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ChooseCommand))]
    internal partial bool IsVisible { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasLink))]
    internal partial AllowedFolderRow? Link { get; private set; }

    [ObservableProperty]
    internal partial bool IsPending { get; private set; }

    [ObservableProperty]
    internal partial bool NeedsFolderChoice { get; private set; }

    [ObservableProperty]
    internal partial bool AlreadyLinked { get; private set; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ChooseCommand))]
    internal partial bool IsLinking { get; private set; }

    internal bool HasLink => Link is not null;

    internal string? Draft => IsPending ? "this folder choice" : null;

    internal ProjectFolderChoice? Pending => IsPending ? _pending : null;

    public static string Example => "keypaste run -- npm run dev";

    internal void Show()
    {
        _lifetime = _session.Lifetime;
        IsVisible = _lifetime is { IsLive: true };
    }

    [RelayCommand]
    private void Hide()
    {
        IsVisible = false;
        NeedsFolderChoice = false;
    }

    [RelayCommand]
    private async Task CopyAsync()
    {
        await _project.Clipboard.CopyPlainAsync(Example, Strings.CopyRunCommand).ConfigureAwait(true);
        _project.RunCommandCopied?.Invoke();
    }

    private bool CanChoose => _session.Changes.Allowed && IsVisible && !IsLinking && _picker is not null;

    [RelayCommand(CanExecute = nameof(CanChoose))]
    private async Task ChooseAsync()
    {
        if (!CanChoose || _lifetime is not { IsLive: true } lifetime
            || await _picker!.PickDotEnvFolderAsync(Link?.Folder).ConfigureAwait(true) is not { } folder
            || !ReferenceEquals(lifetime, _lifetime) || !IsVisible)
        {
            return;
        }

        if (Choose(folder, lifetime) is not { } choice)
        {
            return;
        }

        Cancel();
        if (choice.Existing)
        {
            _project.Seal.Refresh();
            Link = Allowed(choice.Folder);
            AlreadyLinked = HasLink;
            return;
        }

        _selection = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Waiting);
        _pending = choice = choice with { Waiting = _selection.Token };
        IsPending = !_saved;
        Link = new AllowedFolderRow(choice.Folder, false, Cancel, _ => Task.FromResult(IsPending), _project.ShellHookNeedsLink);
        Link.PropertyChanged += PendingChanged;
        _project.Folder.RefreshLinkReview();

        if (_saved)
        {
            await LinkAsync(lifetime, choice, automatic: false, converted: false).ConfigureAwait(true);

            if (ReferenceEquals(lifetime, _lifetime) && lifetime.IsLive)
            {
                _reload();
            }
        }
    }

    private ProjectFolderChoice? Choose(string folder, SessionLifetime lifetime)
    {
        using var read = _session.Read();

        if (read.Vault is not { } vault || !ReferenceEquals(vault, _session.UnlockedFor(lifetime)) || _session.FoldersOf(vault) is not { } folders)
        {
            return null;
        }

        var choice = ProjectFolderChoice.Choose(folder, _project.Name, vault, folders, out var problem);
        _report(problem);
        return choice;
    }

    private void PendingChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs args)
    {
        if (args.PropertyName == nameof(AllowedFolderRow.AutomaticLoading))
        {
            _project.Folder.RefreshLinkReview();
        }
    }

    [RelayCommand]
    private void Cancel()
    {
        ClearPending();
        Link = null;
        AlreadyLinked = false;
        NeedsFolderChoice = false;
    }

    private void OfferRetry()
    {
        Cancel();
        NeedsFolderChoice = true;
        IsVisible = true;
    }

    private void ClearPending()
    {
        if (_pending is null)
        {
            return;
        }

        if (Link is { } link)
        {
            link.PropertyChanged -= PendingChanged;
        }

        _selection?.Cancel();
        _selection?.Dispose();
        _selection = null;
        _pending = null;
        IsPending = false;
        _project.Folder.RefreshLinkReview();
    }

    internal ProjectVariableSave PrepareSave() => new(_session, _project.Name, _saved ? null : _lifetime, Pending);

    internal async Task<string?> SavedAsync(ProjectVariableSave save, bool converted = false)
    {
        if (!save.Saved || _lifetime is not { IsLive: true } lifetime)
        {
            return null;
        }

        _saved |= save.HasVariables;

        if (Pending is not { } choice || Link is not { } link)
        {
            return null;
        }

        if (!ReferenceEquals(choice, save.Choice) || save.Updated is not { } updated)
        {
            OfferRetry();
            _report(Strings.FolderLinkChanged);
            return Strings.FolderLinkChanged;
        }

        _pending = updated;
        return _saved ? await LinkAsync(lifetime, updated, link.AutomaticLoading, converted).ConfigureAwait(true) : null;
    }

    private async Task<string?> LinkAsync(SessionLifetime lifetime, ProjectFolderChoice choice, bool automatic, bool converted)
    {
        var session = _session;
        IsLinking = true;
        try
        {
            var problem = await session.WritingAsync(() => choice.Create(session, lifetime, automatic, converted)).ConfigureAwait(true);

            if (!ReferenceEquals(choice, _pending) || !ReferenceEquals(lifetime, _lifetime) || !lifetime.IsLive)
            {
                return null;
            }

            _report(problem);

            if (problem is not null)
            {
                OfferRetry();
            }
            else
            {
                ClearPending();
            }

            return problem;
        }
        finally
        {
            IsLinking = false;
        }
    }

    private AllowedFolderRow? Allowed(string folder) =>
        _project.Seal.AllowedFolders.FirstOrDefault(row => string.Equals(row.Folder, folder, PathIdentity.Comparison));

    internal void Refresh()
    {
        if (_pending is null && Link is { } previous)
        {
            Link = Allowed(previous.Folder);
            AlreadyLinked &= HasLink;

            if (previous.HasInstructions)
            {
                Link?.ShowInstructions();
            }
        }
    }

    internal void Forget()
    {
        _lifetime = null;
        IsVisible = false;
        Cancel();
    }

    public void Dispose() => Forget();
}
