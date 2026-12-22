using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Markup.Xaml;
using Keypaste.Desktop.ViewModels.Sheets;

namespace Keypaste.Desktop.Views.Sheets;

/// <summary>The migration summary: shown once after the unlock that moved a vault's 1.0.0 folder links, with Open Projects and Done.</summary>
internal sealed partial class MigrationSummaryWindow : SheetWindow
{
    /// <summary>For the XAML loader alone; the app shows the window with its summary.</summary>
    public MigrationSummaryWindow()
        : this(new MigrationSummaryViewModel(string.Empty, Core.Projects.ProjectsJsonMigrationResult.None), null)
    {
    }

    /// <param name="summary">What the migration did.</param>
    /// <param name="openProjects">Opens Projects in the main window, or null where there is none.</param>
    internal MigrationSummaryWindow(MigrationSummaryViewModel summary, Action? openProjects)
    {
        AvaloniaXamlLoader.Load(this);
        DataContext = summary;
        FrameSheet();

        var done = this.FindControl<Button>("MigrationDone")!;
        done.Click += (_, _) => Close();
        Opened += (_, _) => done.Focus(NavigationMethod.Tab);

        var open = this.FindControl<Button>("MigrationOpenProjects")!;
        open.IsVisible = openProjects is not null;
        open.Click += (_, _) =>
        {
            Close();
            openProjects?.Invoke();
        };
    }
}
