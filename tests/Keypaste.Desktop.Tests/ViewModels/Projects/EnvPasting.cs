using Keypaste.Desktop.ViewModels.Projects;
using Xunit;

namespace Keypaste.Desktop.Tests.ViewModels.Projects;

/// <summary>Enters a variable in a project's add row, the Name as the box gives it and the Value as MaskedInput hands it keystrokes, and saves it.</summary>
internal static class EnvPasting
{
    /// <summary>Fills Name and Value from <paramref name="line"/>, <c>NAME=value</c>, as they are typed.</summary>
    internal static void Fill(EnvProjectViewModel project, string line)
    {
        var equals = line.IndexOf('=', StringComparison.Ordinal);
        project.Paste.NewName = line[..equals];
        project.Paste.NewValue.Clear();

        foreach (var c in line[(equals + 1)..])
        {
            project.Paste.NewValue.Type(c);
        }
    }

    /// <summary>Fills the row and presses Save on a variable that is previewed first: one that replaces a value or changes another stage.</summary>
    internal static async Task PreviewAsync(EnvProjectViewModel project, string line)
    {
        Fill(project, line);
        Assert.True(project.Paste.SaveNewCommand.CanExecute(null), $"Save is off for {project.Paste.NewName}");
        await project.Paste.SaveNewCommand.ExecuteAsync(null);
        Assert.True(project.Paste.IsPreviewing, project.Paste.NewProblem ?? "Save showed no preview");
    }

    /// <summary>Fills the row and saves it, through its preview when it shows one.</summary>
    internal static async Task SaveAsync(EnvProjectViewModel project, string line)
    {
        Fill(project, line);
        Assert.True(project.Paste.SaveNewCommand.CanExecute(null), $"Save is off for {project.Paste.NewName}");
        await project.Paste.SaveNewCommand.ExecuteAsync(null);
        Assert.Null(project.Paste.NewProblem);

        if (project.Paste.IsPreviewing)
        {
            Assert.True(project.Paste.ConfirmCommand.CanExecute(null), string.Join("; ", project.Paste.Rows.Select(row => $"{row.Key} {row.Change}")));
            await project.Paste.ConfirmCommand.ExecuteAsync(null);
            Assert.False(project.Paste.IsPreviewing, "the save left its preview up");
        }

        Assert.False(project.Paste.HasDraft, "the save left the row filled");
    }
}
