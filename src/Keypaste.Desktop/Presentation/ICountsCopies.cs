using Keypaste.Desktop.Clipboard;

namespace Keypaste.Desktop.Presentation;

/// <summary>A view model of one item's value or values, through which a copy of a value counts as the person's use of that item (GL-098).</summary>
internal interface ICountsCopies
{
    /// <summary>Which field can confirm a copy of its value or selected text, where the label alone is ambiguous.</summary>
    CopySource? CopySource => null;

    /// <summary>Counts a copy as a use of its item only when its own write reaches the clipboard.</summary>
    /// <param name="copy">The copy.</param>
    /// <returns>Whether the copy landed while the vault was still open.</returns>
    Task<bool> CopyCountedAsync(Func<Task<bool>> copy);
}
