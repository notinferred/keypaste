using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using Keypaste.Core.Agents;
using Keypaste.Desktop.Controls;
using Keypaste.Desktop.Platform;
using Keypaste.Desktop.Tests.Views.Agents;
using Keypaste.Desktop.Views.Agents;
using Xunit;

namespace Keypaste.Desktop.Tests.Rendering;

/// <summary>Draws the parts of an agent's two pages to files, in each state, window size and zoom, when <c>KEYPASTE_AGENT_PARTS_OUT</c> names a folder.</summary>
[Collection(nameof(ScreenDrawing))]
[Trait("Level", "UI")]
public sealed class AgentPartsExport
{
    private const string _variable = "KEYPASTE_AGENT_PARTS_OUT";

    [Theory]
    [InlineData(1280, 800, 100)]
    [InlineData(1280, 800, 200)]
    [InlineData(720, 520, 100)]
    [InlineData(720, 520, 200)]
    public Task The_parts_are_drawn_to_files(int width, int height, int zoom) => HeadlessSession.On(() =>
    {
        var output = Environment.GetEnvironmentVariable(_variable);
        Assert.SkipWhen(string.IsNullOrEmpty(output), $"{_variable} is not set");
        Directory.CreateDirectory(output!);

        Draw("scope", on => Scope(on, isOpen: false));
        Draw("scope-open", on => Scope(on, isOpen: true));
        Draw("scope-end", on =>
        {
            Scope(on, isOpen: false);
            Scroll(on, double.MaxValue);
        });
        Draw("scope-many", on =>
        {
            var projects = AgentPartsSample.ProjectSwitch(400);
            projects.IsOpen = true;
            on.DrawScope([projects, AgentPartsSample.Switch("globe", "Logins", "Searched by name", false)]);
        });
        Draw("scope-long", on =>
        {
            var projects = AgentPartsSample.ProjectSwitch(name: AgentPartsSample.LongProject);
            projects.IsOpen = true;
            on.DrawScope([projects], AgentPartsSample.Picked("folder", AgentPartsSample.LongName, "Folder, 8 items"));
        });
        Draw("scope-focus", on =>
        {
            Scope(on, isOpen: false);
            on.App.Window.GetVisualDescendants().OfType<HeldSwitch>().First().Focus(NavigationMethod.Tab);
        });
        Draw("tabs-focus", on =>
        {
            on.DrawAccess();
            on.App.Window.GetVisualDescendants().OfType<TabStripItem>().Last().Focus(NavigationMethod.Tab);
        });
        Draw("access", on => on.DrawAccess());
        Draw("access-project-open", on => Access(on, "keypaste-services"));
        Draw("access-kind-open", on =>
        {
            Access(on, "logins", "host");
            Scroll(on, double.MaxValue);
        });
        Draw("access-opener-focus", on =>
        {
            Access(on, "keypaste-services");
            on.ButtonsOf("keypaste-services")[0].Focus(NavigationMethod.Tab);
        });
        Draw("access-long", on =>
        {
            on.Projects = [AgentPartsSample.LongProject];
            on.Items = [AgentPartsSample.LongName];
            Access(on, AgentPartsSample.LongProject, "logins", "host");
        });
        Draw("access-long-end", on =>
        {
            on.Projects = [AgentPartsSample.LongProject];
            on.Items = [AgentPartsSample.LongName];
            Access(on, AgentPartsSample.LongProject, "logins", "host");
            Scroll(on, double.MaxValue);
        });
        Menu("menu", null, "prod included", 1);
        Menu("menu-many", null, "prod included", 9);
        Menu("menu-chosen-projects", [new Word("The 2 projects ticked in Scope now, prod included. One you tick later asks")], "prod included", 0);
        Menu("menu-long", [new Word(AgentPartsSample.LongProject, IsName: true), new Word(" in commands, and keys you add to it later")], string.Empty, 4);

        void Menu(string name, IReadOnlyList<Word>? covers, string strong, int asking) => Save(name, on =>
        {
            var row = on.Everything(covers, strong, asking);
            on.Refresh();
            on.Draw(AgentPartsSample.Section("What happens when it uses something", new SettingRowsView { DataContext = new[] { row } }), AgentPartsSample.Section(string.Empty, new SettingRowsView { DataContext = on.Rows }));
            var (_, menu) = Menus.Open(on.View<SettingRowView>(row).GetVisualDescendants().OfType<Button>().Single(button => button.IsEffectivelyVisible));
            Menus.WaitOutTheEntrance();
            return menu == on.App.Window ? [] : [menu];
        });

        void Draw(string name, Action<AgentPartsSample> draw) => Save(name, on =>
        {
            draw(on);
            return [];
        });

        void Save(string name, Func<AgentPartsSample, IReadOnlyList<TopLevel>> draw)
        {
            using AgentPartsSample on = new(width, height);

            try
            {
                InterfaceZoom.Set(zoom);
                on.App.Window.SetRenderScaling(2);
                ScreenDrawing.Save(on.App.Window, output!, $"{name}-{width}-{zoom}", sheet: true, over: draw(on));
            }
            finally
            {
                InterfaceZoom.Set(100);
            }
        }
    });

    private static void Scope(AgentPartsSample on, bool isOpen)
    {
        var projects = AgentPartsSample.ProjectSwitch();
        projects.IsOpen = isOpen;
        on.DrawScope(
            [
                projects,
                AgentPartsSample.Switch("globe", "Logins", "Searched by name", false),
                AgentPartsSample.Switch("file-text", "Notes", "Searched by name", true),
                AgentPartsSample.Switch("key", "Other items", "API keys, databases, servers, identities and Wi-Fi. Searched by name", false),
            ],
            AgentPartsSample.Picked("folder", "Host", "Folder, 8 items"),
            AgentPartsSample.Picked("globe", "northwind.dev", "Login"));
    }

    private static void Access(AgentPartsSample on, params string[] open)
    {
        on.Open.UnionWith(open);
        on.DrawAccess();
    }

    private static void Scroll(AgentPartsSample on, double to)
    {
        var scroll = on.App.Window.GetVisualDescendants().OfType<AgentPageView>().Single().FindAncestorOfType<ScrollViewer>()!;
        scroll.Offset = new Avalonia.Vector(0, Math.Min(to, scroll.Extent.Height));
        RenderedShell.Drain();
    }
}
