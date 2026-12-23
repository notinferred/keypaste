using Avalonia;
using Avalonia.Controls;
using Avalonia.Markup.Xaml;

namespace Keypaste.Desktop.Views.Projects;

/// <summary>A project's new name, typed in its sidebar row or, with <c>in-title</c>, in the title over the rail.</summary>
internal sealed partial class ProjectNameEdit : UserControl
{
    internal static readonly StyledProperty<string?> CountProperty = AvaloniaProperty.Register<ProjectNameEdit, string?>(nameof(Count));

    public ProjectNameEdit() => AvaloniaXamlLoader.Load(this);

    /// <summary>What the row counts at its end, which stays while the name is typed.</summary>
    internal string? Count
    {
        get => GetValue(CountProperty);
        set => SetValue(CountProperty, value);
    }
}
