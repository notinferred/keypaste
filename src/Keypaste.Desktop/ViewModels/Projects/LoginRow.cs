using Keypaste.Core;
using Keypaste.Core.Projects;
using Keypaste.Desktop.Session;

namespace Keypaste.Desktop.ViewModels.Projects;

/// <summary>One login of the picker, with its fields once it is open.</summary>
internal sealed partial class LoginRow : ObservableObject
{
    internal LoginRow(LoginChoice choice, ProjectLogin? used, VaultChanges changes, Action<ProjectLogin> use)
    {
        ArgumentNullException.ThrowIfNull(choice);

        Title = EntryNameSanitizer.Sanitize(choice.Item.Title).Text;
        Fits = choice.Fits;
        Fields = [.. choice.Fields.OrderBy(Place).Select(field => new LoginFieldRow(new ProjectLogin(choice.Item, field), used, changes, use))];
    }

    // A login's own fields hold keys and tokens, which is what a project most often wants of it.
    private static int Place(string field) => field switch
    {
        "password" => 1,
        "username" => 2,
        "url" => 3,
        _ => 0,
    };

    internal string Title { get; }

    internal bool Fits { get; }

    internal IReadOnlyList<LoginFieldRow> Fields { get; }

    internal bool IsChosen => Fields.Any(row => row.IsChosen);

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Chevron))]
    internal partial bool IsOpen { get; set; }

    internal string Chevron => IsOpen ? "chevron-down" : "chevron-right";
}
