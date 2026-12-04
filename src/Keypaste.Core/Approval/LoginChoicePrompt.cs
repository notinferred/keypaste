using Keypaste.Core.Browser;

namespace Keypaste.Core.Approval;

/// <summary>One login a <see cref="LoginChoicePrompt"/> offers to update.</summary>
/// <param name="Uuid">The item's UUID, which the answer names.</param>
/// <param name="Title">Its title, sanitized.</param>
/// <param name="Username">Its username as stored, sanitized, or empty.</param>
/// <param name="LastChanged">When it was last changed, or null when the vault doesn't say.</param>
/// <param name="Folder">Its folder, or empty for the vault's top, with the vault's name while several are open.</param>
public sealed record LoginChoice(string Uuid, string Title, string Username, DateTimeOffset? LastChanged, string Folder);

/// <summary>
/// What a person is shown in keypaste's own window, centered on the desktop, when a page changed a password and several saved
/// logins match its site: each login to update, or a new login to save, or neither (THREATS.md T-68).
/// </summary>
/// <remarks>The extension's bar never picks among accounts, so this window is the only place the choice is made. It has no member for a password.</remarks>
public sealed record LoginChoicePrompt
{
    /// <summary>The build the browser named.</summary>
    public required BrowserIdentity Identity { get; init; }

    /// <summary>The site from the browser's tab, such as <c>github.com</c>.</summary>
    public required string Site { get; init; }

    /// <summary>The username the page's form held, sanitized, or empty.</summary>
    public required string Username { get; init; }

    /// <summary>The logins that match the site, in the vaults' order.</summary>
    public required IReadOnlyList<LoginChoice> Logins { get; init; }
}

/// <summary>What the person chose in a <see cref="LoginChoicePrompt"/>.</summary>
public enum LoginChoiceAction
{
    /// <summary>Nothing: they cancelled, nobody answered, or nobody could be asked.</summary>
    None = 0,

    /// <summary>Update the login they picked.</summary>
    Update = 1,

    /// <summary>Save a new login instead.</summary>
    SaveNew = 2,
}

/// <summary>The person's answer to a <see cref="LoginChoicePrompt"/>.</summary>
/// <param name="Answer">What they said, or why they were not asked; only <see cref="ApprovalAnswer.ApprovedOnce"/> writes anything.</param>
/// <param name="Action">What they chose.</param>
/// <param name="Uuid">The login to update when they chose <see cref="LoginChoiceAction.Update"/>; otherwise null.</param>
public readonly record struct LoginChoiceAnswer(ApprovalAnswer Answer, LoginChoiceAction Action, string? Uuid)
{
    /// <summary>A prompt nobody could be shown.</summary>
    public static LoginChoiceAnswer NoChannel { get; } = new(ApprovalAnswer.NoChannel, LoginChoiceAction.None, null);
}
