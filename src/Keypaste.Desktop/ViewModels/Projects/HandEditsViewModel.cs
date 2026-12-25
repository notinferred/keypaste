using Keypaste.Core;
using Keypaste.Core.Projects;
using Keypaste.Desktop.Resources;
using Keypaste.Desktop.Session;

namespace Keypaste.Desktop.ViewModels.Projects;

/// <summary>What someone changed in a .env by hand, to put back or take into keypaste. It holds the file's values until it is closed.</summary>
internal sealed partial class HandEditsViewModel : ObservableObject, IDisposable
{
    private readonly ProjectTableViewModel _table;
    private readonly ProjectFolder _folder;
    private readonly IReadOnlyList<HandEdit> _edits;
    private readonly string? _then;

    internal HandEditsViewModel(ProjectTableViewModel table, ProjectFolder folder, IReadOnlyList<HandEdit> edits, string? then, IAsyncRelayCommand putBack, IAsyncRelayCommand take, Action cancel)
    {
        _table = table;
        _folder = folder;
        _edits = edits;
        _then = then;
        PutBack = putBack;
        Take = take;
        Cancel = SheetCancel.Of(cancel, putBack, take);
        Read();
    }

    internal string File => ProjectFilesViewModel.FileIn(_folder.Path);

    internal string MachineWords => ProjectFilesViewModel.WordsWith(_then is null ? [] : [_then]);

    [ObservableProperty]
    internal partial IReadOnlyList<HandEditRow> Rows { get; private set; } = [];

    internal bool HoldsSecrets { get; private set; }

    /// <summary>What the file holds once this is settled, when that was what was asked for.</summary>
    internal string? Then => _then is null ? null : UseText.ThenEnvChangesTo(_then);

    internal bool HasThen => _then is not null;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(RevealLabel))]
    internal partial bool Reveals { get; private set; }

    internal string RevealLabel => Reveals ? Strings.HideValues : Strings.RevealValues;

    internal IRelayCommand PutBack { get; }

    internal IRelayCommand Take { get; }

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

        foreach (var edit in _edits)
        {
            var ours = _table.SavedCell(edit.Key, _folder.Environment);
            var theirs = edit.Value?.Compose();
            var hidden = ours?.IsHidden == true || (theirs is not null && ProjectTable.Hides(ours?.Row.IsNotSecret == true, edit.Key, theirs));
            HoldsSecrets |= hidden;
            rows.Add(new HandEditRow(
                EntryNameSanitizer.Sanitize(edit.Key).Text,
                TableKeyIcon.For(edit.Key),
                Side(ours is null ? null : _table.ReadSaved(ours), hidden),
                Side(theirs, hidden)));
        }

        Rows = rows;

        TableValue Side(string? value, bool hidden) => value is null ? TableValue.NotThere : TableValue.Of(value, hidden, Reveals);
    }

    public void Dispose()
    {
        Rows = [];

        foreach (var edit in _edits)
        {
            edit.Dispose();
        }
    }
}
