using Keypaste.Core;

namespace Keypaste.Desktop.ViewModels.Projects;

/// <summary>One environment in the import check, and what it gets.</summary>
internal sealed partial class ImportTarget : ObservableObject
{
    private readonly Action _changed;

    internal ImportTarget(string environment, ImportChoice choice, Action changed)
    {
        Environment = environment;
        _changed = changed;
        Choice = choice;
    }

    internal string Environment { get; }

    internal string Name => EntryNameSanitizer.Sanitize(Environment).Text;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(GetsValues), nameof(GetsNames), nameof(Skips))]
    internal partial ImportChoice Choice { get; private set; }

    internal bool GetsValues
    {
        get => Choice == ImportChoice.Values;
        set => Choose(value, ImportChoice.Values);
    }

    internal bool GetsNames
    {
        get => Choice == ImportChoice.Names;
        set => Choose(value, ImportChoice.Names);
    }

    internal bool Skips
    {
        get => Choice == ImportChoice.Skip;
        set => Choose(value, ImportChoice.Skip);
    }

    private void Choose(bool chosen, ImportChoice choice)
    {
        if (chosen && Choice != choice)
        {
            Choice = choice;
            _changed();
        }
    }
}
