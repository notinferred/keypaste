using Keypaste.Core;
using Keypaste.Core.Home;
using Keypaste.Desktop.Platform;
using Keypaste.Desktop.Resources;

namespace Keypaste.Desktop.Presentation;

/// <summary>A path as a line shows it, the home folder as <c>~</c>.</summary>
internal static class ShownPath
{
    internal static string Of(string path) => DisplayTextSanitizer.Sanitize(HomeFolder.Shorten(path), 2048).Text;

    /// <summary>The button that shows a file in its folder, in the words of the system the app runs on.</summary>
    internal static string InFolderLabel => DrawnSystem.Current switch
    {
        DesktopSystem.MacOS => Strings.ShowInFinder,
        DesktopSystem.Windows => Strings.ShowInFileExplorer,
        _ => Strings.ShowInFolder,
    };
}
