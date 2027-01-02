using Keypaste.Core;
using Keypaste.Desktop.Presentation;
using Keypaste.Desktop.Resources;

namespace Keypaste.Desktop.ViewModels.Agents;

/// <summary>A row that is ticked: a project, a folder or an item the person shows or picks, or a heading over them.</summary>
/// <param name="name">What it says.</param>
/// <param name="toggle">Ticks it, or null for a heading.</param>
internal sealed partial class SeenRow(string name, Action? toggle) : ObservableObject, ITickRow
{
    /// <summary>What it says.</summary>
    internal string Name => name;

    /// <summary>Its icon, or null for none.</summary>
    internal string? Icon { get; init; }

    /// <summary>Whether its name is one in code, drawn in the monospace.</summary>
    internal bool IsName { get; init; }

    /// <summary>Whether it stands under the row above it.</summary>
    internal bool IsInside { get; init; }

    /// <summary>How many items it holds, or nothing.</summary>
    internal string Count { get; init; } = string.Empty;

    /// <summary>The ID of the project it is for, or null.</summary>
    internal string? Id { get; init; }

    /// <summary>The part of the name a search found.</summary>
    [ObservableProperty]
    internal partial IReadOnlyList<TextSpan> Found { get; set; } = [];

    /// <inheritdoc/>
    public bool IsHeading => toggle is null;

    /// <summary>Whether it is ticked by itself.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Status), nameof(IsFull))]
    internal partial bool IsOn { get; set; }

    /// <summary>Whether the row it stands under is ticked, which covers it.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Status), nameof(IsFull))]
    internal partial bool IsIncluded { get; set; }

    /// <summary>Whether it is marked as what decides a request.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Status))]
    internal partial bool IsMarked { get; set; }

    /// <summary>Whether its box shows a tick, its own or that of the row over it.</summary>
    internal bool IsFull => IsOn || IsIncluded;

    /// <summary>Whether its name is in words rather than one in code.</summary>
    internal bool IsWords => !IsName;

    /// <summary>What a screen reader says for it.</summary>
    internal string Spoken => Count.Length > 0 ? $"{Name}, {Count}" : Name;

    /// <summary>Its tick, and its mark, which is only drawn, as a screen reader says them.</summary>
    internal string Status => IsMarked ? $"{Tick}. {Strings.DecidesTheRequest}" : Tick;

    private string Tick => (IsHeading, IsIncluded, IsOn) switch
    {
        (true, _, _) => string.Empty,
        (_, true, _) => Strings.TickedWithItsPlace,
        (_, _, true) => Strings.Ticked,
        _ => Strings.NotTicked,
    };

    /// <inheritdoc/>
    public void Toggle()
    {
        if (!IsIncluded)
        {
            toggle?.Invoke();
        }
    }
}
