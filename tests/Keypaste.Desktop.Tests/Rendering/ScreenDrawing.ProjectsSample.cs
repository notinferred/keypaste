using Avalonia.Controls;
using Avalonia.Headless;
using Keypaste.Core;
using Keypaste.Core.Tests;
using Keypaste.Desktop.Session;
using Keypaste.Desktop.Tests.Clipboard;
using Keypaste.Desktop.ViewModels.Projects;
using Keypaste.Desktop.ViewModels.Shell;
using Keypaste.Desktop.Views.Shell;
using Xunit;

namespace Keypaste.Desktop.Tests.Rendering;

/// <summary>New project's drawn states: the vault as any place's, the name typed and the folder being read.</summary>
internal static partial class ScreenDrawing
{
    // The pages that draw a project as a list of environments, which the table replaced; ProjectScreensExport draws the table.
    private static readonly HashSet<string> _projectPages = new(StringComparer.Ordinal)
    {
        "app-additions-2026-12-17/screens/A21-drop-targets.html",
        "app-additions-2026-12-17/screens/A70-project-variables.html",
        "app-additions-2026-12-17/screens/A71-add-paste-variables.html",
        "app-additions-2026-12-17/screens/A72-import-env.html",
        "app-additions-2026-12-17/screens/A73-stage-rename.html",
        "app-additions-2026-12-17/screens/A74-items-in-stage.html",
        "final-2026-12-13/screens/1113-reference.html",
        "final-2026-12-13/screens/1116b-type-rules-variable.html",
        "final-2026-12-13/screens/315-confirm-loosen.html",
        "final-2026-12-13/screens/404-empty-project.html",
        "final-2026-12-13/screens/421-stage-unset-missing.html",
        "final-2026-12-13/screens/422a-delete-project.html",
        "final-2026-12-13/screens/422b-remove-stage.html",
        "final-2026-12-13/screens/422c-rename-project.html",
    };

    // New project's page, whose states the seeder shows on the New project screen.
    private const string _newProjectPage = "app-additions-2026-12-19/screens/A83-new-project.html";

    /// <summary>New project while naming it.</summary>
    private static bool IsNewProject(string file, DrawnSample? sample) =>
        file == _newProjectPage && sample is { List: { } list, Item: { } item }
        && list.Title == Keypaste.Desktop.Resources.Strings.NewProject;

    /// <summary>Why the seeder can't show a state of New project's page, or null when it can.</summary>
    private static string? NewProjectUnseeded(string file, DrawnSample? sample) =>
        file != _newProjectPage || IsNewProject(file, sample) ? null
        : "New project needs its name field; what Blank opens is the project's table, which ProjectScreensExport draws";

    /// <summary>Whether a state draws a project chosen in the sidebar, on a page of the screens the table replaced.</summary>
    private static bool IsProjects(string file, DrawnSample? sample) => _projectPages.Contains(file) && ChoosesProject(sample);

    /// <summary>Whether a sample's sidebar has a project chosen, whose page has no items.</summary>
    private static bool ChoosesProject(DrawnSample? sample) => sample?.Sidebar?.FirstOrDefault(place => place.Selected) is { Section: "Projects" };

    /// <summary>
    /// A state of New project: the vault as any place's, New project opened as Projects' + opens it, the name the header draws typed in it
    /// (none where it draws the placeholder), and the folder the folder start draws being read.
    /// </summary>
    private static void DrawNewProjectSeeded(string id, DrawnSample sample, string output, int width, double scaling, Action<Window, string>? check)
    {
        var directory = Directory.CreateTempSubdirectory("keypaste-drawn-state-").FullName;
        // The page writes the home folder as ~, read from HOME, so the drawing's ~/code is this folder's.
        var userProfile = Environment.GetEnvironmentVariable("HOME");
        Environment.SetEnvironmentVariable("HOME", directory);

        try
        {
            var path = Path.Combine(directory, (sample.Vault ?? "Personal") + ".kdbx");
            FillFromSample(path, directory, sample with { List = sample.List! with { Rows = [] } });

            var clock = new ManualClock(_sampleNow);
#pragma warning disable CA2000 // The authority owns the session it serves and disposes it.
            using var authority = new AppAuthority(new AppVaultSession(CheapKeyDerivation.Policy, clock, home: directory), null, () => new HoldsEveryAsk());
#pragma warning restore CA2000
            var session = authority.Session;

            using (var master = TempVault.Secret(_master))
            {
                Assert.Equal(UnlockOutcome.Opened, session.TryUnlock(path, master.Value));
            }

            using var shell = new ShellViewModel(session, directory, authority, clipboard: new FakeClipboard(), clock: clock, picker: new FakeVaultFilePicker());
            string first;

            using (var read = session.Read())
            {
                first = EntryName.Shown(EntryName.Of(read.Vault!.ReadEntries()[0]));
            }

            using var waiting = RequestsWaiting(authority, path, Count(sample.Sidebar?.FirstOrDefault(place => place.Place == "Agents")?.Count) ?? 0, [], first);

            clock.Advance(TimeSpan.FromSeconds(1));
            var window = new MainWindow { Width = width, Height = _height };
            window.FindControl<ContentControl>("Root")!.Content = new ShellView { DataContext = shell };
            window.Show();

            if (scaling != 1)
            {
                window.SetRenderScaling(scaling);
            }

            shell.NewProjectCommand.Execute(null);
            var projects = Assert.IsType<EnvSetsViewModel>(shell.Content);
            WindowInput.Drain();

            // Typed into the name, which New project gives the keyboard, as a person types it.
            var name = sample.Item!.Title;
            if (name != Keypaste.Desktop.Resources.Strings.ProjectName)
            {
                WindowInput.Type(window, name);
                Assert.Equal(name, projects.NewProject);
            }

            // The folder start's line drawn as the reading words names the folder being read.
            var reading = Keypaste.Desktop.Resources.Strings.ReadingFolderValue.Split("{0}");
            if (sample.Tables?.Select(row => row.IndexOf(reading[0], StringComparison.Ordinal) is var at and >= 0 ? row[(at + reading[0].Length)..] : null)
                .FirstOrDefault(words => words?.EndsWith(reading[1], StringComparison.Ordinal) == true) is { } shown)
            {
                var folder = shown[..^reading[1].Length];
                SetDrawnState(projects, nameof(EnvSetsViewModel.ReadingFolder), folder.StartsWith("~/", StringComparison.Ordinal) ? Path.Combine(directory, folder[2..]) : folder);
            }

            WindowInput.Drain();
            ShowSampleCounts(window, shell, sample);
            Save(window, output, id);
            check?.Invoke(window, id);
            window.Close();
        }
        finally
        {
            Environment.SetEnvironmentVariable("HOME", userProfile);
            Directory.Delete(directory, recursive: true);
        }
    }
}
