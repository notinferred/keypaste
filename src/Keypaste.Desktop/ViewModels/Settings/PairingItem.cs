using Keypaste.Core.Browser;

namespace Keypaste.Desktop.ViewModels.Settings;

/// <summary>A browser's pairing as Settings lists it.</summary>
/// <param name="name">The pairing's name, as the extension lists it.</param>
/// <param name="browser">The build that paired.</param>
/// <param name="used">When it was last proven here.</param>
/// <param name="extension">What its last check here said of the extension's version, or empty when it has not been checked since keypaste started.</param>
/// <param name="note">What the row's tooltip adds of the extension's version, or empty.</param>
/// <param name="canUpdate">Whether its extension is older than keypaste expects.</param>
internal sealed partial class PairingItem(string name, BrowserIdentity browser, string used, string extension, string note, bool canUpdate) : ObservableObject
{
    internal string Name { get; } = name;

    internal BrowserIdentity Browser { get; } = browser;

    /// <summary>The build that paired, with its extension ID.</summary>
    internal string Identity { get; } = browser.Described;

    /// <summary>The moment of its last use, or empty when it has none.</summary>
    internal string Seen { get; init; } = string.Empty;

    /// <summary>The pairing's name, the build, the moment of its last use and what the row leaves out of its version: shown on pointing at the row.</summary>
    internal string Tip => string.Join('\n', new[] { Name, Identity, Seen, note }.Where(line => line.Length > 0));

    /// <summary>The browser, its extension's version and its last use: Chrome · extension 1.0.3 · used yesterday.</summary>
    internal string Summary { get; } = extension.Length == 0 ? $"{browser.Browser} · {used}" : $"{browser.Browser} · {extension} · {used}";

    /// <summary>The browser that paired, the row's name: Chrome.</summary>
    internal string BrowserName { get; } = browser.Browser;

    /// <summary>Its extension's version and its last use, the row's value: extension 1.0.3 · used just now.</summary>
    internal string Usage { get; } = extension.Length == 0 ? used : $"{extension} · {used}";

    /// <summary>Whether Update… shows: its extension is older than keypaste expects.</summary>
    internal bool CanUpdate { get; } = canUpdate;

    [ObservableProperty]
    internal partial bool IsConfirmingRemove { get; set; }
}
