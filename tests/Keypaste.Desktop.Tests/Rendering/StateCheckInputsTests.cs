using Avalonia.Controls;
using Xunit;

namespace Keypaste.Desktop.Tests.Rendering;

[Collection(nameof(ScreenDrawing))]
[Trait("Level", "UI")]
public sealed class StateCheckInputsTests
{
    [Fact]
    public void Each_run_keeps_every_sample_for_an_id_in_order_and_checks_the_finished_list()
    {
        var path = Path.GetTempFileName();
        try
        {
            File.WriteAllText(path, """
                {
                    "states": [
                        { "id": "one", "file": "first", "sample": { "vault": "North" }, "text": ["line"] },
                        { "id": "One", "file": "other" },
                        { "id": "one", "file": "second" }
                    ],
                    "finished": ["one"]
                }
                """);
            var inputs = new StateChecks.Inputs(path);
            var first = inputs.Named("one").First().Sample;
            Assert.NotNull(first);
            Assert.Equal(["line"], first.Text);

            File.WriteAllText(path, """{ "states": [], "finished": ["missing"] }""");
            Assert.Same(first, inputs.Named("one").First().Sample);
            Assert.Equal(["first", "second"], inputs.Named("one").Select(state => state.File));
            Assert.Equal("other", Assert.Single(inputs.Named("One")).File);
            Assert.Equal(["one"], inputs.Finished());

            var next = new StateChecks.Inputs(path);
            Assert.Empty(next.Named("one"));
            var error = Assert.Throws<Xunit.Sdk.TrueException>(() => next.Finished());
            Assert.Contains("missing", error.Message, StringComparison.Ordinal);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void Generic_samples_and_hand_drawn_groups_are_routed_disjointly()
    {
        var path = Path.GetTempFileName();
        try
        {
            var handDrawnId = DrawnStates.Ids.First();
            File.WriteAllText(path, $$"""{"states":[{"id":"sample","file":"sample"},{"id":"{{handDrawnId}}","file":"hand"}],"finished":["sample","{{handDrawnId}}"]}""");

            Assert.Equal(["sample"], StateChecks.GenericIds(path));
            var inputs = new StateChecks.Inputs(path);
            Assert.Equal(["sample", handDrawnId], inputs.Finished());
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public Task A_check_still_visits_the_window_and_only_an_export_writes_the_frame_and_words() => HeadlessSession.On(() =>
    {
        var folder = Directory.CreateTempSubdirectory("keypaste-frame-output-");
        var window = new Window { Width = 320, Height = 200, Content = new TextBlock { Text = "Sample" } };
        var visited = new List<string>();
        var checking = Path.Combine(folder.FullName, "checking");
        try
        {
            window.Show();
            ScreenDrawing.EachFrame = (drawn, name) =>
            {
                Assert.Same(window, drawn);
                visited.Add(name);
            };

            ScreenDrawing.Save(window, ScreenDrawing.NoExport, checking);
            Assert.Empty(folder.GetFiles());
            ScreenDrawing.Save(window, folder.FullName, "exported");
            Assert.Equal([checking, "exported"], visited);
            Assert.True(new FileInfo(Path.Combine(folder.FullName, "exported.png")).Length > 0);
            Assert.Contains("Sample", File.ReadAllText(Path.Combine(folder.FullName, "exported.text")), StringComparison.Ordinal);
        }
        finally
        {
            ScreenDrawing.EachFrame = null;
            window.Close();
            folder.Delete(recursive: true);
        }
    });
}
