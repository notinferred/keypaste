using Keypaste.Core;
using Keypaste.Desktop.Presentation;
using Keypaste.Desktop.Resources;
using Keypaste.Desktop.Session;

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

    /// <summary>Which items it lists, for a place.</summary>
    internal Func<IEnumerable<HeldItem>>? Lists { get; init; }

    /// <summary>Whether it is ticked by itself.</summary>
    internal Func<bool> Holds { get; init; } = () => false;

    /// <summary>Whether a place it is in is ticked.</summary>
    internal Func<bool> IsCovered { get; init; } = () => false;

    /// <summary>The part of the name a search found.</summary>
    [ObservableProperty]
    internal partial IReadOnlyList<TextSpan> Found { get; set; } = [];

    /// <inheritdoc/>
    public bool IsHeading => toggle is null;

    /// <summary>Whether it is ticked, by itself or as part of a place that is.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Status), nameof(IsFull), nameof(IsSolid), nameof(IsFaint))]
    internal partial bool IsOn { get; set; }

    /// <summary>Whether something it holds is ticked and not all of it.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Status))]
    internal partial bool IsPartly { get; set; }

    /// <summary>Whether a place it is in is ticked, which covers it.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Status), nameof(IsFull), nameof(IsSolid), nameof(IsFaint))]
    internal partial bool IsIncluded { get; set; }

    /// <summary>Whether its box shows a tick, its own or its place's.</summary>
    internal bool IsFull => IsOn || IsIncluded;

    /// <summary>Whether its tick shows as its own: an item its place covers is ticked like any other, since the place is ticked beside it.</summary>
    internal bool IsSolid => IsOn || (IsIncluded && Lists is null);

    /// <summary>Whether its tick shows as the place's around it.</summary>
    internal bool IsFaint => IsIncluded && Lists is not null;

    /// <summary>Whether its name is in words rather than one in code.</summary>
    internal bool IsWords => !IsName;

    /// <summary>What a screen reader says for it.</summary>
    internal string Spoken => Count.Length > 0 ? $"{Name}, {Count}" : Name;

    /// <summary>Its tick, as a screen reader says it.</summary>
    internal string Status => (IsHeading, IsIncluded, IsOn, IsPartly) switch
    {
        (true, _, _, _) => string.Empty,
        (_, true, _, _) => Strings.TickedWithItsPlace,
        (_, _, true, _) => Strings.Ticked,
        (_, _, _, true) => Strings.PartlyTicked,
        _ => Strings.NotTicked,
    };

    /// <summary>Reads its tick again.</summary>
    /// <param name="everything">Whether every item is ticked.</param>
    /// <param name="some">Whether something it holds is.</param>
    internal void Refresh(bool everything, bool some)
    {
        var covered = everything || IsCovered();
        IsOn = !covered && Holds();
        IsIncluded = covered;
        IsPartly = !covered && !IsOn && some;
    }

    /// <inheritdoc/>
    public void Toggle()
    {
        if (!IsIncluded)
        {
            toggle?.Invoke();
        }
    }
}
