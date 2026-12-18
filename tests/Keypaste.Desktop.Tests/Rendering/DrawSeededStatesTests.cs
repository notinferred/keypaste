using Xunit;

namespace Keypaste.Desktop.Tests.Rendering;

/// <summary>
/// The seeder reads every state the design lists, including a narrow window's (410, 411), whose rail marks its selected row without a
/// place's words: such a state is not a sectioned place's, and is listed missing with its reason rather than stopping the run.
/// </summary>
[Trait("Level", "UI")]
public sealed class DrawSeededStatesTests
{
    [Fact]
    public Task A_selected_rail_row_with_no_place_is_listed_missing_not_thrown() => HeadlessSession.On(() =>
    {
        var directory = Directory.CreateTempSubdirectory("keypaste-seeded-states-").FullName;

        try
        {
            var list = Path.Combine(directory, "states.json");
            File.WriteAllText(list, """
                {"states": [
                  {"id": "410-narrow-1100", "file": "final-2026-12-13/screens/410-narrow-1100.html", "sample": {"vault": "Personal", "sidebar": [{"selected": true}, {"place": "Settings"}]}},
                  {"id": "411-narrow-820", "file": "final-2026-12-13/screens/411-narrow-820.html", "sample": {"vault": "Personal", "sidebar": [{"selected": true}]}}
                ]}
                """);

            var missing = ScreenDrawing.DrawSeededStates(list, Path.Combine(directory, "out"));

            Assert.Equal(["410-narrow-1100", "411-narrow-820"], missing.Keys.Order(StringComparer.Ordinal));
            Assert.All(missing.Values, reason => Assert.StartsWith("the seeder doesn't show ", reason, StringComparison.Ordinal));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    });
}
