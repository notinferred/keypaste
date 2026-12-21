using Keypaste.Desktop.Clipboard;

namespace Keypaste.Desktop.Presentation;

/// <summary>A view model of one item's value or values, through which a copy of a value counts as the person's use of that item (GL-098).</summary>
internal interface ICountsCopies
{
    /// <summary>Which item can confirm a copy of the field or its selected text, where the label alone is ambiguous.</summary>
    CopySource? CopySource => null;

    /// <summary>Copies as <paramref name="copy"/> does, and counts it as a use of the item once it reached <paramref name="clipboard"/>.</summary>
    /// <param name="clipboard">The countdown <paramref name="copy"/> copies through.</param>
    /// <param name="copy">The copy.</param>
    /// <returns>Completes once the copy was attempted and any use counted.</returns>
    Task CopyCountedAsync(ClipboardCountdown clipboard, Func<Task> copy);
}
