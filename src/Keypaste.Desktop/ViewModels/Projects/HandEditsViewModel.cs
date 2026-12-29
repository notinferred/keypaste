using Keypaste.Core;
using Keypaste.Core.Projects;
using Keypaste.Desktop.Resources;
using Keypaste.Desktop.Session;

namespace Keypaste.Desktop.ViewModels.Projects;

/// <summary>What someone changed in a .env by hand, to put back or take into keypaste. It holds the file's values until it is closed.</summary>
internal sealed partial class HandEditsViewModel : ObservableObject, IDisposable
{
    private readonly ProjectTableViewModel _table;
    private readonly string? _then;
    private readonly RevealTime _shown;

    internal HandEditsViewModel(ProjectTableViewModel table, string folder, HandChanges changes, string? then, IAsyncRelayCommand putBack, IAsyncRelayCommand take, Action cancel)
    {
        _table = table;
        Folder = folder;
        Changes = changes;
        _then = then;
        _shown = new RevealTime(table.Clock, Hide);
        table.Hiding += Hide;
        PutBack = putBack;
        Take = take;
        Cancel = SheetCancel.Of(cancel, putBack, take);
        Show(changes);
    }

    internal string Folder { get; }

    /// <summary>What is shown, which is what the buttons settle.</summary>
    internal HandChanges Changes { get; private set; }

    internal string File => ProjectFilesViewModel.FileIn(Folder);

    internal string MachineWords => ProjectFilesViewModel.WordsWith(_then is null ? [] : [_then]);

    internal bool IsSettling => PutBack.IsRunning || Take.IsRunning;

    /// <summary>Shows the file as it is now.</summary>
    internal void Show(HandChanges changes)
    {
        Changes = changes;
        Read();
        OnPropertyChanged(string.Empty);
        Take.NotifyCanExecuteChanged();
    }

    internal bool HasRows => Rows.Count > 0;

    /// <summary>Whether every change can be taken: they go into keypaste together or not at all.</summary>
    internal bool CanTake => Changes is { Refusal: null, Unreadable: null } && HasRows;

    /// <summary>Why nothing can be taken as the file is, and the way out, or null.</summary>
    internal string? Stands => Changes.Unreadable is { } unreadable ? $"{UseText.CantReadEnv(unreadable)} {Strings.CorrectOrPutBack}"
        : Changes.Refusal is not { } refusal ? null
        : Rows.Any(row => row.IsRefused) ? Strings.CorrectThenTake
        : UseText.CantBeTaken(refusal);

    internal bool HasStands => Stands is not null;

    [ObservableProperty]
    internal partial IReadOnlyList<HandEditRow> Rows { get; private set; } = [];

    internal bool HoldsSecrets { get; private set; }

    /// <summary>What the file holds once this is settled, when that was what was asked for.</summary>
    internal string? Then => _then is null ? null : UseText.ThenEnvChangesTo(_then);

    internal bool HasThen => _then is not null;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(RevealLabel))]
    internal partial bool Reveals { get; private set; }

    partial void OnRevealsChanged(bool value) => _shown.Run(value);

    internal string RevealLabel => Reveals ? Strings.HideValues : Strings.RevealValues;

    internal IAsyncRelayCommand PutBack { get; }

    internal IAsyncRelayCommand Take { get; }

    internal IRelayCommand Cancel { get; }

    [RelayCommand]
    private void Reveal()
    {
        Reveals = !Reveals;
        Read();
    }

    internal void Hide()
    {
        if (Reveals)
        {
            Reveals = false;
            Read();
        }
    }

    private void Read()
    {
        List<HandEditRow> rows = [];

        foreach (var edit in Changes.Edits)
        {
            var ours = _table.SavedCell(edit.Key, Changes.Environment);
            var theirs = edit.Value;
            var hidden = ours?.IsHidden == true || (theirs is not null && ProjectTable.Hides(ours?.Row.IsNotSecret == true, edit.Key, theirs));
            HoldsSecrets |= hidden;
            rows.Add(new HandEditRow(
                EntryNameSanitizer.Sanitize(edit.Key).Text,
                TableKeyIcon.For(edit.Key),
                Side(ours is null ? null : _table.ReadSaved(ours), hidden, ours is null || FieldRelease.GivesStored(ours.Saved.Type)),
                Side(theirs, hidden, shows: true),
                edit.Refusal is { } refusal ? UseText.CantBeTaken(refusal) : null,
                NoteOf(edit)));
        }

        // What stands against taking them is seen without scrolling to it.
        Rows = [.. rows.OrderByDescending(row => row.IsRefused)];

        TableValue Side(string? value, bool hidden, bool shows) => value is null ? TableValue.NotThere : TableValue.Of(value, hidden, Reveals && shows);
    }

    // What taking a change does beyond this environment.
    private string? NoteOf(HandEdit edit)
    {
        List<string> others = [.. edit.AlsoIn.Select(place => ProjectFilesViewModel.Shown(place.Project == _table.Project ? place.Environment : $"{place.Project}/{place.Environment}"))];
        var notes = string.Join(' ', ((string?[])[others.Count > 0 ? UseText.TakingChangesToo(UseText.And(others)) : null, edit.ChangedInKeypasteToo ? Strings.ChangedInKeypasteToo : null]).OfType<string>());
        return edit.Refusal is null && notes.Length > 0 ? notes : null;
    }

    public void Dispose()
    {
        _table.Hiding -= Hide;
        _shown.Run(false);
        Rows = [];
        Changes = new HandChanges([]);
    }
}
