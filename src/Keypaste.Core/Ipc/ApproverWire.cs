using Keypaste.Core.Requests;
using Keypaste.Infrastructure;

namespace Keypaste.Core.Ipc;

/// <summary>What every approver frame and its reader agree on: the wire version, each message's kind name, the words values are sent as, and the size limits.</summary>
/// <remarks>Frames, messages and callers read these rather than <see cref="ApproverProtocol"/>, so the codec sits above what it encodes and nothing it encodes points back to it.</remarks>
public static class ApproverWire
{
    /// <summary>The wire version, so a later change to the shape is unambiguous.</summary>
    /// <remarks>
    /// Version 2 makes every request name its vault and session. Version 3 names each listed field as
    /// <c>{name, type, release}</c> and gives a terminal's new field a type in place of <c>plain</c>. An optional field does not
    /// bump this, because a bump fails every mixed-version pair at the framing layer; that failure
    /// is the point here, since a bridge that names no vault must not be answered by one.
    /// </remarks>
    public const int Version = 3;

    // The kind each message names, so its reader knows which message it is.
    internal const string NamesKind = "names";
    internal const string CredentialKind = "credential";
    internal const string AttachKind = "attach";
    internal const string EnvKind = "env";
    internal const string LockKind = "lock";
    internal const string RulesKind = "rules-change";
    internal const string EnvProfileKind = "env-profile";
    internal const string TokenEnvKind = "token-env";
    internal const string RunKind = "run";
    internal const string WithdrawKind = "withdraw";
    internal const string WaitingKind = "waiting";
    internal const string EditKind = "edit";
    internal const string ItemExistsKind = "item-exists";
    internal const string ProjectNamesKind = "project-names";
    internal const string LinkFolderKind = "link-folder";
    internal const string FindKind = "find";
    internal const string ShownKind = "shown";
    internal const string SetKind = "set";
    internal const string SaveKind = "save";
    internal const string ValueKind = "value";
    internal const string ItemChangeKind = "item_change";
    internal const string AttachmentPartKind = "attachment-part";
    internal const string ShareReceivedKind = "share-received";
    internal const string ShellLoadKind = "shell-load";
    internal const string ShellAliveKind = "shell-alive";
    internal const string BrowserPairKind = "browser-pair";
    internal const string BrowserCheckKind = "browser-check";
    internal const string BrowserListKind = "browser-list";
    internal const string BrowserReleaseKind = "browser-release";
    internal const string BrowserShowKind = "browser-show";
    internal const string BrowserLockKind = "browser-lock";
    internal const string BrowserGenerateKind = "browser-generate";
    internal const string BrowserSaveKind = "browser-save";
    internal const string BrowserCodeKind = "browser-code";

    /// <summary>The kind of the reply to a pairing, a pairing check, a lock and a show, which carry nothing of an item.</summary>
    internal const string BrowserReplyKind = "browser";

    /// <summary>The most bytes one part of a terminal's file carries: 32 KiB in base64, leaving the rest of a frame for its vault's path.</summary>
    public const int MaximumAttachmentPartBytes = 24 * 1024;

    /// <summary>The longest a page's password rules or pattern may be, which keypaste reads rather than carries.</summary>
    public const int LongestPageRule = 1024;

    /// <summary>The largest frame carrying an attachment to the bridge that asked for it, the one credential reply over <see cref="MessageFramer.MaximumFrameBytes"/>.</summary>
    /// <remarks>
    /// Only that bridge reads one, and every frame the owner reads stays at <see cref="MessageFramer.MaximumFrameBytes"/>. It carries
    /// <see cref="EntryAttachment.MaximumSize"/> bytes as base64, which adds a third, with room for the rest of the reply.
    /// </remarks>
    public const int MaximumAttachmentReplyFrameBytes = 8 * 1024 * 1024;

    /// <summary>The largest frame carrying a set to <c>keypaste run --session</c>, the one reply over <see cref="MessageFramer.MaximumFrameBytes"/>.</summary>
    /// <remarks>
    /// <para>
    /// Only the runner reads one, and every frame the owner reads stays at
    /// <see cref="MessageFramer.MaximumFrameBytes"/>, so what this costs the owner is the set it chose to
    /// release, never a peer's bytes.
    /// </para>
    /// <para>
    /// The smallest round bound that carries any set macOS can start a program with: <c>execve</c>
    /// takes at most 1 MiB of arguments and environment together, and the encoder writes no byte of a
    /// value in more than six (<c>\uXXXX</c>).
    /// </para>
    /// </remarks>
    public const int MaximumEnvReplyFrameBytes = 8 * 1024 * 1024;

    /// <summary>The largest payload an env reply's frame carries, once the delimiter is paid for.</summary>
    public const int MaximumEnvReplyPayloadBytes = MaximumEnvReplyFrameBytes - 1;

    /// <summary>The most keys or file lines one env request names.</summary>
    public const int MaximumEnvListLength = 1024;

    /// <summary>The longest file line one env request carries.</summary>
    public const int MaximumFileLineLength = 512;

    /// <summary>The largest folder's <c>.env.keypaste</c> a run or the hook sends the owner, so its request fits one ordinary frame.</summary>
    public const int MaximumSealedFileBytes = 32 * 1024;

    /// <summary>The most globs a run request carries.</summary>
    public const int MaximumExposureGlobs = 64;

    /// <summary>The word a rules change is sent as.</summary>
    internal static string ChangeWord(RulesChangeKind change) => change switch
    {
        RulesChangeKind.RunOn => "run-on",
        RulesChangeKind.RunOff => "run-off",
        RulesChangeKind.Set => "set",
        RulesChangeKind.Forget => "forget",
        RulesChangeKind.EveryRunOn => "every-run-on",
        RulesChangeKind.EveryRunOff => "every-run-off",
        _ => "remove",
    };

    /// <summary>Every terminal edit's wire word, which an owner that takes them all lists when a terminal attaches.</summary>
    internal static IReadOnlyList<string> EditWords { get; } = [.. Enum.GetValues<EditAction>().Select(ActionWord)];

    /// <summary>An edit's wire word, such as <c>share-add</c>, which an owner lists among the edits it takes.</summary>
    /// <param name="action">The edit.</param>
    /// <returns>Its word.</returns>
    public static string ActionWord(EditAction action) => action switch
    {
        EditAction.Add => "add",
        EditAction.Set => "set",
        EditAction.SetFields => "set-fields",
        EditAction.Remove => "rm",
        EditAction.Rotate => "rotate",
        EditAction.RemoveField => "field-rm",
        EditAction.EnvSet => "env-set",
        EditAction.EnvRemove => "env-rm",
        EditAction.EnvPull => "env-pull",
        EditAction.EnvTag => "env-tag",
        EditAction.EnvUntag => "env-untag",
        EditAction.SetDetails => "set-details",
        EditAction.Attach => "attach",
        EditAction.RemoveAttachment => "attachment-rm",
        EditAction.AddShared => "share-add",
        EditAction.RevokeShare => "share-revoke",
        EditAction.ForgetExpiredShares => "share-expired",
        EditAction.CreateShare => "share-create",
        _ => throw new ArgumentOutOfRangeException(nameof(action), action, null),
    };

    /// <summary>The word a refused edit's kind goes on the wire as.</summary>
    internal static string RefusalWord(EditRefusalKind kind) => kind switch
    {
        EditRefusalKind.NotFound => "not-found",
        EditRefusalKind.Conflict => "conflict",
        _ => "invalid",
    };
}
