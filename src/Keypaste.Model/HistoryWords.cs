namespace Keypaste.Model;

/// <summary>What keypaste says when a vault's history limits don't keep the version of an item an edit replaces, true whichever limit it is.</summary>
public static class HistoryWords
{
    /// <summary>Said once after an edit of one item, whose history may still hold a version another program's save put there.</summary>
    public const string NotKept = "The version this edit replaced wasn't kept: the item didn't fit this vault's history limits, which count attachments.";

    /// <summary>Said once after an edit of several items, where the version of one or more is gone.</summary>
    public const string SomeNotKept = "Some replaced versions weren't kept: they didn't fit this vault's history limits, which count attachments.";

    /// <summary>What an edit still to be made says of one item, as the end of a sentence.</summary>
    public const string WontKeep = "no " + _wontKeep;

    /// <summary><see cref="WontKeep"/> as a sentence of its own.</summary>
    public const string WontKeepSentence = "No " + _wontKeep + ".";

    private const string _wontKeep = "earlier version is kept, since the item doesn't fit this vault's history limits, which count attachments";

    /// <summary>What to say after an edit of this many items.</summary>
    /// <param name="items">How many items it edited.</param>
    /// <returns>The sentence.</returns>
    public static string NotKeptBy(int items) => items > 1 ? SomeNotKept : NotKept;
}
