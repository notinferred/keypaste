using Keypaste.Desktop.Preferences;

namespace Keypaste.Desktop.ViewModels.Suggestions;

/// <summary>The lines the person hid: for good in the app's own settings, except the extension's, which is back when keypaste next opens.</summary>
/// <remarks>The app holds one for its whole run, so a lock and an unlock bring back nothing.</remarks>
internal sealed class HiddenSuggestions
{
    private readonly DesktopPreferences _preferences;
    private bool _browser;

    internal HiddenSuggestions(DesktopPreferences preferences)
    {
        ArgumentNullException.ThrowIfNull(preferences);

        _preferences = preferences;
    }

    internal bool Hides(SetUpKind kind) =>
        NameOf(kind) is { } name ? _preferences.Current.HiddenSuggestions.Contains(name, StringComparer.Ordinal) : _browser;

    internal void Hide(SetUpKind kind)
    {
        if (NameOf(kind) is not { } name)
        {
            _browser = true;
        }
        else if (!Hides(kind))
        {
            _preferences.Record(settings => settings.HiddenSuggestions.Contains(name, StringComparer.Ordinal)
                ? settings
                : settings with { HiddenSuggestions = [.. settings.HiddenSuggestions, name] });
        }
    }

    /// <summary>A kind's name in <c>app.toml</c>, which never changes; null for the one kept only for the run.</summary>
    private static string? NameOf(SetUpKind kind) => kind switch
    {
        SetUpKind.QuickUnlock => "quick-unlock",
        SetUpKind.AITool => "ai-tool",
        SetUpKind.Import => "import",
        SetUpKind.NoteKeys => "note-keys",
        _ => null,
    };
}
