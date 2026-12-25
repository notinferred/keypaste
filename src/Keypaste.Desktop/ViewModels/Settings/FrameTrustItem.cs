using Keypaste.Core.Browser;
using Keypaste.Desktop.Globalization;

namespace Keypaste.Desktop.ViewModels.Settings;

/// <summary>A sign-in frame of another site the person trusted, as Settings lists it.</summary>
/// <param name="trust">What this computer records.</param>
internal sealed partial class FrameTrustItem(FrameTrust trust) : ObservableObject
{
    internal FrameTrust Trust { get; } = trust;

    /// <summary>The frame and the page it is trusted on: idmsa.apple.com on www.icloud.com.</summary>
    internal string Name { get; } = $"{trust.Frame} on {trust.Top}";

    /// <summary>The pairing and when it was trusted: Chrome on Mac · trusted 2026-11-25.</summary>
    internal string Summary { get; } = $"{trust.Pairing} · allowed {PersonTime.Date(trust.Created.ToLocalTime())}";

    [ObservableProperty]
    internal partial bool IsConfirmingRemove { get; set; }
}
