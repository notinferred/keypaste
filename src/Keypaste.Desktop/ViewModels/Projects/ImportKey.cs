using Keypaste.Desktop.Presentation;

namespace Keypaste.Desktop.ViewModels.Projects;

/// <summary>One key read from a .env, with its value held until the check closes: as it was read, and whole where a comment was cut from it.</summary>
/// <param name="name">The key.</param>
/// <param name="read">The value as it was read.</param>
/// <param name="whole">The value with what follows the #, or null when nothing was cut.</param>
internal sealed class ImportKey(string name, ImportValue read, ImportValue? whole) : IDisposable
{
    internal string Name { get; } = name;

    internal bool IsCut => whole is not null;

    internal bool TakesWhole { get; set; }

    /// <summary>Asks for the keyboard at the button that was just pressed.</summary>
    internal FocusRequest? Focus { get; set; }

    internal ImportValue Taken => TakesWhole && whole is not null ? whole : read;

    public void Dispose()
    {
        read.Text.Dispose();
        whole?.Text.Dispose();
    }
}
