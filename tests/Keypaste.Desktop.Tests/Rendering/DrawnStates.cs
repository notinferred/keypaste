using System.Text.Json;

namespace Keypaste.Desktop.Tests.Rendering;

/// <summary>
/// The drawn states the app renders headless, each under the drawing's own state ID and seeded with the drawing's own data, so a
/// comparison pairs a drawing with the same state of the app and nothing else: the groups drawn by hand, and the states the seeder
/// draws from each drawing's sample in the list of drawn states (<see cref="ScreenDrawing.DrawSeededStates"/>).
/// </summary>
/// <remarks>
/// A state the app can't show yet with the drawing's data is missing: it is listed as missing and never replaced by another frame,
/// since a frame of another state or other data hides what differs.
/// </remarks>
internal static class DrawnStates
{
    /// <summary>Each group of states drawn together, by the IDs it writes.</summary>
    internal static IReadOnlyList<(string[] Ids, Action<string> Draw)> Groups { get; } =
    [
        (ScreenDrawing.VaultScreenStates, ScreenDrawing.DrawVaultScreenStates),
    ];

    /// <summary>Every state ID the groups drawn by hand render.</summary>
    internal static IEnumerable<string> Ids => Groups.SelectMany(group => group.Ids);

    /// <summary>The state IDs a list of drawn states holds, read from its <c>states</c> array of objects with an <c>id</c>.</summary>
    internal static IReadOnlyList<string> Listed(string path)
    {
        using var document = JsonDocument.Parse(File.ReadAllText(path));
        return [.. document.RootElement.GetProperty("states").EnumerateArray().Select(state => state.GetProperty("id").GetString()!)];
    }
}
