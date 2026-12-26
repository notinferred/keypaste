using Keypaste.Core;
using Keypaste.Core.Projects;
using Keypaste.Desktop.Presentation;
using Keypaste.Desktop.Resources;
using Keypaste.Desktop.Session;

namespace Keypaste.Desktop.ViewModels.Projects;

/// <summary>One field of a login a value can come from.</summary>
internal sealed class LoginFieldRow
{
    internal LoginFieldRow(ProjectLogin login, ProjectLogin? used, VaultChanges changes, Action<ProjectLogin> use)
    {
        ArgumentNullException.ThrowIfNull(login);

        Name = login.Field switch
        {
            "password" => Strings.Password,
            "username" => Strings.Username,
            "url" => Strings.Website,
            _ => EntryNameSanitizer.Sanitize(login.Field).Text,
        };
        IsChosen = login.IsSameField(used);
        Use = changes.Command(() => use(login));
    }

    internal string Name { get; }

    /// <summary>Whether the cell's value comes from it now.</summary>
    internal bool IsChosen { get; }

    internal string Dots { get; } = Mask.Stored;

    internal RelayCommand Use { get; }
}
