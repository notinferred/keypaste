using Keypaste.Core.Projects;
using Keypaste.Desktop.Resources;

namespace Keypaste.Desktop.ViewModels.Projects;

/// <summary>One value a key can have where two copies of the vault differ: the one in use, or another copy's.</summary>
internal sealed partial class OtherValueSide : ObservableObject
{
    internal OtherValueSide(OtherValueRow row, OtherValue? other)
    {
        Row = row;
        Other = other;
    }

    internal OtherValueRow Row { get; }

    /// <summary>What another copy has, or null for the value in use.</summary>
    internal OtherValue? Other { get; }

    internal string Title => Other is null ? Strings.InUse : Strings.OtherCopy;

    /// <summary>When it was set, both times where a merge doesn't say which. A removal says it in place of a value.</summary>
    internal string When => Other is { } other
        ? other.IsRemoval ? string.Empty : UseText.SetOn(other.Set, other.SetAgain)
        : Row.Key.InUseSince is { } since ? UseText.SetOn(since, null) : string.Empty;

    internal bool HasWhen => When.Length > 0;

    private bool HasValue => Other is { } other ? !other.IsRemoval : Row.Key.IsHere;

    // Another copy's value starts hidden whatever this one's key is marked, since nobody here has seen it.
    private bool IsHidden => Other is not null || !Row.ShowsInUse;

    /// <summary>What the row shows: dots until its eye is pressed, so a value is read only then.</summary>
    internal TableValue Value =>
        !HasValue ? new TableValue(Other is { } removed ? UseText.RemovedOn(removed.Set) : Strings.NotHere, 0, false, true)
        : IsHidden && !Reveals ? new TableValue(Presentation.Mask.Stored, 0, true, false)
        : TableValue.Of(Row.Read(Other), IsHidden, reveals: true);

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Value), nameof(RevealLabel), nameof(RevealIcon))]
    internal partial bool Reveals { get; set; }

    internal bool HasEye => HasValue && IsHidden;

    internal string RevealIcon => Reveals ? "eye-off" : "eye";

    internal string RevealLabel => $"{(Reveals ? Strings.Hide : Strings.Reveal)}: {Label}";

    [RelayCommand]
    private void ToggleReveal() => Reveals = !Reveals;

    internal bool IsChosen => ReferenceEquals(Row.Chosen, this);

    internal string Act => Other is null ? Strings.Keep : Other.IsRemoval ? Strings.Remove : Strings.UseIt;

    /// <summary>What a screen reader calls it: which value, of which key, and when it was set.</summary>
    internal string Label => string.Join(", ", new[] { Title, Row.Subject, HasValue ? null : Value.Text, When }.Where(part => !string.IsNullOrEmpty(part)));

    internal string ActLabel => $"{Act}: {Label}";

    [RelayCommand]
    internal void Choose() => Row.Choose(this);

    internal void Say() => OnPropertyChanged(nameof(IsChosen));
}
