using Keypaste.Core;
using Keypaste.Core.Home;

namespace Keypaste.Desktop.Presentation;

/// <summary>A path as a line shows it, the home folder as <c>~</c>.</summary>
internal static class ShownPath
{
    internal static string Of(string path) => DisplayTextSanitizer.Sanitize(HomeFolder.Shorten(path), 2048).Text;
}
