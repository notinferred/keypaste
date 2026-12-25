using Keypaste.Core.Agents;
using Keypaste.Desktop.Resources;

namespace Keypaste.Desktop.ViewModels.Agents;

/// <summary>The sheet that chooses when agents ask before they use a key, for everything at once.</summary>
internal sealed partial class WhenSheetViewModel : AgentSheetViewModel
{
    private readonly Func<WhenItAsks, Task<string?>> _save;
    private readonly Action _close;

    /// <param name="now">When they ask now.</param>
    /// <param name="save">Saves what was chosen.</param>
    /// <param name="close">Closes it.</param>
    internal WhenSheetViewModel(WhenItAsks now, Func<WhenItAsks, Task<string?>> save, Action close)
        : base(Strings.WhenShouldItAskYou, close)
    {
        (_save, _close) = (save, close);
        Tiles =
        [
            Tile("bell", WhenItAsks.EveryTime, now),
            Tile("box", WhenItAsks.PerProject, now),
            Tile("square-check", WhenItAsks.Picked, now),
            Tile("lock-open", WhenItAsks.Never, now),
        ];
        Chosen = now;
    }

    /// <summary>The four choices.</summary>
    internal IReadOnlyList<ChoiceTile> Tiles { get; }

    /// <summary>The one taken.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Line), nameof(SecondLine))]
    internal partial WhenItAsks Chosen { get; private set; }

    /// <summary>What the choice comes to, where its name doesn't say it.</summary>
    internal string Line => Chosen switch
    {
        WhenItAsks.Never => Strings.EveryKeyItCanSee,
        WhenItAsks.Picked => Strings.AsTheRowsSay,
        _ => Strings.WhatYouSetStays,
    };

    /// <summary>What still asks.</summary>
    internal string SecondLine => Chosen == WhenItAsks.Never ? Strings.TheseStillAsk : string.Empty;

    /// <summary>A choice in words.</summary>
    internal static string Words(WhenItAsks when) => when switch
    {
        WhenItAsks.EveryTime => Strings.EveryTime,
        WhenItAsks.PerProject => Strings.PerProject,
        WhenItAsks.Never => Strings.DontAsk,
        _ => Strings.YouPick,
    };

    private ChoiceTile Tile(string icon, WhenItAsks when, WhenItAsks now) => new(icon, Words(when), () => Chosen = when) { IsTaken = when == now };

    /// <summary>Saves what is chosen.</summary>
    [RelayCommand]
    private async Task SaveAsync()
    {
        if (await TryAsync(() => _save(Chosen)))
        {
            _close();
        }
    }
}
