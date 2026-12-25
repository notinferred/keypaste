using Keypaste.Core;
using Keypaste.Core.Projects;
using Keypaste.Desktop.Resources;

namespace Keypaste.Desktop.ViewModels.Projects;

/// <summary>A key another copy of the vault has another value for, and what the person chose, which waits for Save as any change does.</summary>
internal sealed class OtherValueRow : ObservableObject
{
    private readonly ProjectTableViewModel _table;

    internal OtherValueRow(ProjectTableViewModel table, KeyWithOtherValues key)
    {
        _table = table;
        Key = key;
        InUse = new OtherValueSide(this, null);
        Others = [.. key.Others.Select(other => new OtherValueSide(this, other))];
    }

    internal KeyWithOtherValues Key { get; }

    internal OtherValueSide InUse { get; }

    internal IReadOnlyList<OtherValueSide> Others { get; }

    internal IReadOnlyList<OtherValueSide> Sides => [InUse, .. Others];

    /// <summary>What the person chose, or null while it is open.</summary>
    internal OtherValueSide? Chosen { get; private set; }

    internal bool IsOpen => Chosen is null;

    /// <summary>Whether another copy's value is to be used.</summary>
    internal bool TakesOther => Chosen is { Other: not null };

    internal string ShownName => EntryNameSanitizer.Sanitize(Key.Key).Text;

    internal string Icon => TableKeyIcon.For(Key.Key);

    internal string ShownEnvironments => string.Join(", ", Key.Environments.Select(environment => EntryNameSanitizer.Sanitize(environment).Text));

    /// <summary>The key and where it is, as the box and a screen reader name it.</summary>
    internal string Subject => UseText.KeyIn(ShownName, ShownEnvironments);

    internal string ChooseLabel => UseText.ChooseTheValueOf(Subject);

    internal string Explanation => Others.All(side => side.Other!.IsRemoval) ? Strings.AnotherCopyRemovedTheKey : Strings.AnotherCopyHasAnotherValue;

    /// <summary>Raised once one side is chosen, which closes the box it was chosen in.</summary>
    internal event EventHandler? Decided;

    /// <summary>The group its choices are one of, which no other key shares.</summary>
    internal string Group => $"{nameof(OtherValueRow)}:{Key.Id}";

    /// <summary>Whether the value in use shows without its eye, as its key is marked "not secret".</summary>
    internal bool ShowsInUse => _table.ShowsInUse(this);

    internal string? Read(OtherValue? other) => _table.ReadSide(this, other);

    internal void Choose(OtherValueSide side)
    {
        _table.ChooseValue(this, side);
        Decided?.Invoke(this, EventArgs.Empty);
    }

    internal void Put(OtherValueSide? chosen)
    {
        Chosen = chosen;
        OnPropertyChanged(string.Empty);

        foreach (var side in Sides)
        {
            side.Say();
        }
    }

    /// <summary>Hides what an eye showed.</summary>
    internal void Hide()
    {
        foreach (var side in Sides)
        {
            side.Reveals = false;
        }
    }
}
