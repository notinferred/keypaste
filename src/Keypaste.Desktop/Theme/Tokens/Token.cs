using Avalonia;

namespace Keypaste.Desktop.Theme.Tokens;

/// <summary>Reads a value of <c>Tokens.axaml</c> where a size is worked out in code, so the value is written there alone.</summary>
internal static class Token
{
    /// <summary>What the token <paramref name="key"/> holds.</summary>
    /// <remarks>Read as it is needed, never into a static field: a type can be initialised before the app has loaded its tokens.</remarks>
    internal static T Of<T>(string key) =>
        Application.Current is { } app && app.TryGetResource(key, app.ActualThemeVariant, out var held) && held is T value
            ? value
            : throw new InvalidOperationException($"No token {key} holds a {typeof(T).Name}.");
}
