namespace Keypaste.Desktop.ViewModels.Items;

/// <summary>What Items' list is split into sections by, chosen from its header's menu: each section has a heading that folds its rows away.</summary>
internal enum ListGrouping
{
    /// <summary>One list with no sections.</summary>
    None = 0,

    /// <summary>The item's KeePass group, one section per path.</summary>
    Folder = 1,
}
