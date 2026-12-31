using Keypaste.Messages.Requests;

namespace Keypaste.Core;

/// <summary>Names as a terminal's card shows them: sanitized as anywhere, whole, and ending in <c>…</c> where one is too long to show.</summary>
/// <remarks>A list may cut a name at <see cref="EntryNameSanitizer.MaximumLength"/>; a card a person answers may not, since two names can differ only at their ends.</remarks>
internal static class WholeNames
{
    private const int _nameLength = 1024;
    private const int _proseLength = 4096;

    /// <summary>An item's or a group's path.</summary>
    internal static string Path(string path) =>
        Marked(path, _nameLength, EntryNameSanitizer.SanitizePath(path, _nameLength, _nameLength).Text);

    /// <summary>One name, such as a field's or a variable's.</summary>
    internal static string Name(string name) => Marked(name, _nameLength, EntryNameSanitizer.Sanitize(name, _nameLength).Text);

    /// <summary>An item's folder and title, as <see cref="EntryName.Shown"/> gives them.</summary>
    internal static string Item(EntryName item) =>
        item.GroupPath.Length == 0 ? Name(item.Title) : $"{Path(item.GroupPath)}/{Name(item.Title)}";

    /// <summary>Why an edit is refused, as both the card and the terminal are given it, so the terminal hears nothing the card doesn't show.</summary>
    internal static EditRefusal Refusal(EditRefusal refusal) =>
        refusal with { Reason = Prose(refusal.Reason), Then = [.. refusal.Then.Select(Prose)] };

    private static string Prose(string text) => Marked(text, _proseLength, EntryNameSanitizer.SanitizeProse(text, _proseLength).Text);

    private static string Marked(string raw, int length, string shown) => raw.Length > length ? $"{shown}…" : shown;
}
