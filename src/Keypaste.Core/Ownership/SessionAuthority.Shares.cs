using Keypaste.Core.Ipc;
using Keypaste.Core.Sharing;

namespace Keypaste.Core.Ownership;

// A terminal's share and share revoke: made and ended on the share service by the app holding the vault, with the record the vault keeps.
public sealed partial class SessionAuthority
{
    /// <summary>What a terminal's share revoke is told when this owner was given no share service.</summary>
    internal const string TakesNoShareRevokes = "this keypaste process does not make or end share links for a terminal";

    /// <summary>Makes the share service a terminal's share and share revoke go through, which saves through the save it is given; null when this owner ends none.</summary>
    public Func<Func<Action, string?>, ShareService>? Shares { get; init; }

    /// <summary>The terminal edits this owner takes, by wire word: none without an editor, and no link made or ended without <see cref="Shares"/>.</summary>
    private IReadOnlyList<string>? TakenEdits() => _editor is null
        ? []
        : [.. ApproverProtocol.EditWords.Where(word => Shares is not null || word is not ("share-create" or "share-revoke"))];
}
