namespace Keypaste.Core;

/// <summary>What an item's own marks leave it out of, as KeePassXC reads them too.</summary>
/// <param name="LeftOutOfChecks">KDBX 4.1's <c>QualityCheck</c> is off, or KeePassXC 2.6's <c>KnownBad</c> is set: Security's password checks skip it.</param>
/// <param name="HiddenFromBrowsers">KeePassXC's <c>BrowserHideEntry</c> is set on the item itself: no browser is offered it.</param>
public sealed record ItemExclusions(bool LeftOutOfChecks, bool HiddenFromBrowsers)
{
    /// <summary>Whether a folder above the item hides it from browser fill, as KeePassXC's <c>BrowserHideEntry</c> on the group does, whatever the item's own mark says.</summary>
    public bool HiddenByFolder { get; init; }
}
