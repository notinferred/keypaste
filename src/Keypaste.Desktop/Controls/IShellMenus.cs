namespace Keypaste.Desktop.Controls;

/// <summary>What the window's shell asks of the app's menus: a row's context menu, and the sidebar's menu item kept in step.</summary>
internal interface IShellMenus
{
    /// <summary>Whether these are macOS's menus, where a Control-click opens a context menu as a right-click does.</summary>
    bool Mac { get; }

    /// <summary>Whether <paramref name="row"/> is a kind of row that has a context menu.</summary>
    bool HasContextMenu(object? row);

    /// <summary>The context menu of <paramref name="row"/>, made the menus' target first, or null for a row with no menu now.</summary>
    IReadOnlyList<AppMenuEntry>? ContextMenu(object row);

    /// <summary>Has the sidebar's menu item say what it would do now.</summary>
    void SidebarChanged();
}
