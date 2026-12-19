using Keypaste.Core;

namespace Keypaste.Desktop.ViewModels.Projects;

/// <summary>One environment of the open project and the entries its tag puts in it, as the Entries section lists them.</summary>
/// <param name="Name">The environment.</param>
/// <param name="IsProtected">Whether every release of it is asked live.</param>
/// <param name="Members">Its entries, in ordinal order of path.</param>
/// <param name="AddEntry">Opens the form that tags another entry into it.</param>
internal sealed record EnvEnvironmentEntries(string Name, bool IsProtected, IReadOnlyList<EnvMemberRow> Members, RelayCommand AddEntry)
{
    internal string DisplayName => EntryNameSanitizer.Sanitize(Name).Text;

    /// <summary>The section's heading, in capitals as the design writes table headers.</summary>
    internal string Heading => DisplayName.ToUpperInvariant();

    internal bool HasMembers => Members.Count > 0;

    internal string AddName => $"Add an item to {DisplayName}";

    internal string EmptyNote => $"No item is tagged into {DisplayName} yet.";
}
