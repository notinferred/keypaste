namespace Keypaste.Desktop.ViewModels.Projects;

/// <summary>A heading among a project's list rows, Stages, which names the rows under it and is never chosen.</summary>
internal sealed class ProjectListHeading
{
    private readonly Func<string> _title;

    private ProjectListHeading(Func<string> title) => _title = title;

    internal static ProjectListHeading Stages { get; } = new(() => Resources.Strings.Stages);

    internal string Title => _title();

    public override string ToString() => Title;
}
