using System.Globalization;
using Keypaste.Core;
using Keypaste.Core.Import;
using Keypaste.Desktop.Resources;

namespace Keypaste.Desktop.ViewModels.Sheets;

/// <summary>One group of the file being imported: where it lands, whether it is copied, and what is wrong.</summary>
internal sealed partial class ImportRowViewModel : ObservableObject
{
    private readonly Action _changed;
    private ImportRow _row;

    internal ImportRowViewModel(ImportRow row, Action changed)
    {
        _row = row;
        _changed = changed;
    }

    /// <summary>The row as the plan will copy it.</summary>
    internal ImportRow Row => _row;

    /// <summary>The group in the file, or <c>No folder</c> for items outside every folder.</summary>
    internal string SourceGroup => _row.IsRootEntries ? Strings.NoFolder : EntryNameSanitizer.SanitizePath(_row.SourceGroup).Text;

    internal int Count => _row.EntryCount;

    internal string CountText => Count.ToString(CultureInfo.InvariantCulture);

    /// <summary>The group path it lands at in the open vault.</summary>
    internal string Destination
    {
        get => _row.Destination;
        set => Change(_row with { Destination = value ?? string.Empty });
    }

    internal bool Include
    {
        get => _row.Include;
        set => Change(_row with { Include = value });
    }

    /// <summary>Why this row cannot be copied as it stands, or a note about it; empty when there is nothing to say.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasProblem))]
    internal partial string Problem { get; private set; } = string.Empty;

    /// <summary>Whether <see cref="Problem"/> stops the import.</summary>
    [ObservableProperty]
    internal partial bool Blocks { get; private set; }

    internal bool HasProblem => Problem.Length > 0;

    /// <summary>Shows what <paramref name="problems"/> say about this row, and how to clear one that blocks.</summary>
    internal void Show(IReadOnlyList<ImportProblem> problems)
    {
        var own = problems.Where(problem => problem.Index == _row.Index).ToList();
        var text = string.Join("; ", own.Select(problem => DisplayTextSanitizer.Sanitize(problem.Message).Text));
        var blocks = own.Any(problem => problem.Blocks);
        Problem = blocks ? $"{text}. Type another destination or untick {SourceGroup}." : text;
        Blocks = blocks;
    }

    private void Change(ImportRow row)
    {
        if (SetProperty(ref _row, row, nameof(Row)))
        {
            OnPropertyChanged(nameof(Destination));
            OnPropertyChanged(nameof(Include));
            _changed();
        }
    }
}
