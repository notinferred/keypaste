using Keypaste.App.ViewModels;
using Xunit;

namespace Keypaste.App.Tests.ViewModels;

/// <summary>Types a line into a project's paste row as MaskedInput hands it keystrokes, and saves what its preview shows.</summary>
internal static class EnvPasting
{
    /// <summary>Types <paramref name="line"/> and presses Return, which shows the preview.</summary>
    internal static async Task PreviewAsync(EnvProjectViewModel project, string line)
    {
        foreach (var c in line)
        {
            project.Paste.Type(c);
        }

        await project.Paste.Submit();
        Assert.True(project.Paste.IsPreviewing, "Return showed no preview");
    }

    /// <summary>Types <paramref name="line"/>, presses Return and saves.</summary>
    internal static async Task SaveAsync(EnvProjectViewModel project, string line)
    {
        await PreviewAsync(project, line);
        Assert.True(project.Paste.ConfirmCommand.CanExecute(null), string.Join("; ", project.Paste.Rows.Select(row => $"{row.Key} {row.Change}")));
        project.Paste.ConfirmCommand.Execute(null);
        Assert.False(project.Paste.IsPreviewing, "the save left its preview up");
    }
}
