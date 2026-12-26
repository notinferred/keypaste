using System.Collections.Frozen;

namespace Keypaste.Browser;

/// <summary>What KeePassXC-Browser's protocol names, as KeePassXC 2.8.0's <c>src/browser</c> answers it.</summary>
internal static class ExtensionProtocol
{
    /// <summary>
    /// The KeePassXC version the relay reports: the lowest KeePassXC-Browser accepts, so it offers no passkeys, which keypaste
    /// refuses; keypaste's extension asks for a generated password itself.
    /// </summary>
    internal const string ReportedVersion = "2.6.0";

    internal const string ChangePublicKeys = "change-public-keys";
    internal const string GetDatabaseHash = "get-databasehash";
    internal const string Associate = "associate";
    internal const string TestAssociate = "test-associate";
    internal const string GetLogins = "get-logins";

    /// <summary>keypaste's own action: the one login the person picked in a page's list, which <c>get-logins</c> names without a password.</summary>
    internal const string GetLogin = "get-login";

    /// <summary>keypaste's own action: bring keypaste forward for what the person pressed in a page's list.</summary>
    internal const string OpenKeypaste = "open-keypaste";
    internal const string LockDatabase = "lock-database";

    /// <summary>A new password at the person's click in a page's password field, preset by the field's rules.</summary>
    internal const string GeneratePassword = "generate-password";

    /// <summary>A login the page's form held, saved or updated as the person answered in keypaste's bar or window.</summary>
    internal const string SetLogin = "set-login";

    /// <summary>The one-time code of the login the person picked in a page's list.</summary>
    internal const string GetTotp = "get-totp";

    /// <summary>keypaste's own action: whether any login of a page has a one-time code, asked with no click of the person's.</summary>
    internal const string HasCode = "has-code";

    /// <summary>keypaste's own action: a password it generated was filled on a sign-up page, so keep a draft login until the person saves or cancels.</summary>
    internal const string KeepDraft = "keep-draft";

    /// <summary>keypaste's own action: the person cancelled the site's draft login.</summary>
    internal const string DiscardDraft = "discard-draft";

    /// <summary>keypaste's own action: the person pressed Undo after a save or an update.</summary>
    internal const string UndoLogin = "undo-login";

    /// <summary>keypaste's own action: read the sites where keypaste never offers to save, first adding the one the person chose when it names one.</summary>
    internal const string NeverSites = "never-sites";
    internal const string DatabaseLocked = "database-locked";
    internal const string DatabaseUnlocked = "database-unlocked";

    /// <summary>KeePassXC's word for true, which the protocol writes as a string.</summary>
    internal const string True = "true";

    /// <summary>KeePassXC's word for false, written as a string as <see cref="True"/> is.</summary>
    internal const string False = "false";

    /// <summary>
    /// Each action keypaste refuses, answered by the relay itself and never sent to the vault's owner, with the code KeePassXC
    /// answers its own refusal of that action with.
    /// </summary>
    internal static FrozenDictionary<string, ExtensionError> Refused { get; } = new Dictionary<string, ExtensionError>(StringComparer.Ordinal)
    {
        ["delete-entry"] = ExtensionError.ActionCancelledOrDenied,
        ["request-autotype"] = ExtensionError.ActionCancelledOrDenied,
        ["create-new-group"] = ExtensionError.CannotCreateNewGroup,
        ["get-database-groups"] = ExtensionError.NoGroupsFound,
        ["get-database-entries"] = ExtensionError.AccessToAllEntriesDenied,
        ["passkeys-get"] = ExtensionError.PasskeysRequestCanceled,
        ["passkeys-register"] = ExtensionError.PasskeysRequestCanceled,
    }.ToFrozenDictionary(StringComparer.Ordinal);

    /// <summary>KeePassXC's words for an error, which the extension shows as they are sent.</summary>
    internal static string Words(ExtensionError error) => error switch
    {
        ExtensionError.DatabaseNotOpened => "Database not opened",
        ExtensionError.DatabaseHashNotReceived => "Database hash not available",
        ExtensionError.ClientPublicKeyNotReceived => "Client public key not received",
        ExtensionError.CannotDecryptMessage => "Cannot decrypt message",
        ExtensionError.ActionCancelledOrDenied => "Action cancelled or denied",
        ExtensionError.CannotEncryptMessage => "Message encryption failed.",
        ExtensionError.AssociationFailed => "KeePassXC association failed, try again",
        ExtensionError.IncorrectAction => "Incorrect action",
        ExtensionError.EmptyMessageReceived => "Empty message received",
        ExtensionError.NoUrlProvided => "No URL provided",
        ExtensionError.NoLoginsFound => "No logins found",
        ExtensionError.NoGroupsFound => "No groups found",
        ExtensionError.CannotCreateNewGroup => "Cannot create new group",
        ExtensionError.AccessToAllEntriesDenied => "Access to all entries is denied",
        ExtensionError.PasskeysRequestCanceled => "Passkeys request canceled",
        _ => "Unknown error",
    };
}

/// <summary>The error codes of KeePassXC-Browser's protocol the relay answers with.</summary>
internal enum ExtensionError
{
    DatabaseNotOpened = 1,
    DatabaseHashNotReceived = 2,
    ClientPublicKeyNotReceived = 3,
    CannotDecryptMessage = 4,
    ActionCancelledOrDenied = 6,
    CannotEncryptMessage = 7,
    AssociationFailed = 8,
    KeyChangeFailed = 9,
    IncorrectAction = 12,
    EmptyMessageReceived = 13,
    NoUrlProvided = 14,
    NoLoginsFound = 15,
    NoGroupsFound = 16,
    CannotCreateNewGroup = 17,
    AccessToAllEntriesDenied = 19,
    PasskeysRequestCanceled = 22,
}
