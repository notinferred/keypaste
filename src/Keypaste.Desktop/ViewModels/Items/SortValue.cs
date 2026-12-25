namespace Keypaste.Desktop.ViewModels.Items;

/// <summary>What a row holds in a sorted column: words, a time, or nothing, which sorts last in either direction.</summary>
internal readonly record struct SortValue(string? Text, long? Time = null)
{
    internal bool IsBlank => string.IsNullOrEmpty(Text) && Time is null;

    internal static SortValue At(long? time) => new(null, time);
}
