using Keypaste.Core.Recommendations;
using Keypaste.Desktop.Resources;
using Keypaste.Desktop.ViewModels.Security;

namespace Keypaste.Desktop.ViewModels;

/// <summary>One item left out of Security's checks by its mark in the vault, as Security lists it, with Put back.</summary>
internal sealed class LeftOutRow
{
    internal LeftOutRow(RecommendationsViewModel owner, CheckedItem item)
    {
        ArgumentNullException.ThrowIfNull(owner);
        ArgumentNullException.ThrowIfNull(item);

        Item = item;
        Entry = owner.Named(item.Entry);
        Mark = owner.MarkOf(item.Uuid);
        PutBackCommand = new AsyncRelayCommand(() => owner.PutBackAsync(this));
    }

    internal CheckedItem Item { get; }

    /// <summary>The item's title as a sentence names it.</summary>
    internal string Entry { get; }

    /// <summary>The item's group path and title, for its tooltip.</summary>
    internal string EntryPath => RecommendationsViewModel.Shown(Item.Entry);

    /// <summary>The tile Items draws for the item.</summary>
    internal Controls.ItemMark Mark { get; }

    /// <summary>What picks the tile's hue, as Items picks it: the item's UUID.</summary>
    internal Guid Hue => Guid.TryParseExact(Item.Uuid, "N", out var id) ? id : Guid.Empty;

    /// <summary>What a screen reader hears for Put back.</summary>
    internal string PutBackName => UseText.PutBackInChecks(Entry);

    /// <summary>Puts the item back in Security's checks.</summary>
    internal AsyncRelayCommand PutBackCommand { get; }
}
