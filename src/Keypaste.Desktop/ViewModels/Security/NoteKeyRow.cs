using Keypaste.Core.Recommendations;

namespace Keypaste.Desktop.ViewModels.Security;

/// <summary>One key of an item's notes, ticked to move with the rest.</summary>
internal sealed partial class NoteKeyRow : ObservableObject
{
    private readonly RecommendationRow _owner;

    internal NoteKeyRow(RecommendationRow owner, NoteKeyFinding finding)
    {
        _owner = owner;
        Finding = finding;
    }

    internal NoteKeyFinding Finding { get; }

    /// <summary>The field the value would become.</summary>
    internal string Key => Finding.Field;

    /// <summary>The token kind for a token found on a line of its own, or null for a <c>KEY=value</c> line.</summary>
    internal string? TokenKind => Finding.TokenKind;

    internal bool IsToken => Finding.Kind == NoteKeyKind.Token;

    [ObservableProperty]
    internal partial bool IsIncluded { get; set; } = true;

    partial void OnIsIncludedChanged(bool value) => _owner.IncludedChanged();
}
