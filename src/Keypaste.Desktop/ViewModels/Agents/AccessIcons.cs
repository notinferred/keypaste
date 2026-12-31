using Keypaste.Access;

namespace Keypaste.Desktop.ViewModels.Agents;

/// <summary>The icons of what an agent can find and use, the same on both of its pages.</summary>
internal static class AccessIcons
{
    /// <summary>The icon of a kind of item outside projects.</summary>
    internal static string Of(OutsideKind kind) => kind switch
    {
        OutsideKind.Logins => "globe",
        OutsideKind.Notes => "file-text",
        OutsideKind.Cards => "credit-card",
        OutsideKind.PrivateKeys => "private-key",
        _ => "key",
    };

    /// <summary>The icon of a row about using something, or null for one its place already tells, such as an environment under its project.</summary>
    internal static string? Of(AccessNode row, Func<string, string?> iconOfItem) => row switch
    {
        { Actions: not AccessActions.Use } or { Kind: AccessNodeKind.PrivateKeys } => null,
        { Kind: AccessNodeKind.Everything } => "layers",
        { Kind: AccessNodeKind.Projects or AccessNodeKind.Project } => "box",
        { Kind: AccessNodeKind.Outside, Outside: { } kind } => Of(kind),
        { Kind: AccessNodeKind.Folder } or { Kind: AccessNodeKind.Other, Place.Folder: not null } => "folder",
        { Kind: AccessNodeKind.Item, Place.Item: { } item } => iconOfItem(item),
        _ => null,
    };
}
