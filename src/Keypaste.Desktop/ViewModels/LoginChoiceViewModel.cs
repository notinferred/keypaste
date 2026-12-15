using System.Globalization;
using Keypaste.Core.Approval;
using Keypaste.Core.Browser;
using Keypaste.Desktop.Resources;

namespace Keypaste.Desktop.ViewModels;

/// <summary>One saved login keypaste's window offers to update: its names, its last change and its folder, never a password.</summary>
/// <param name="Uuid">The item's UUID, which the answer names.</param>
/// <param name="Title">Its title, sanitized.</param>
/// <param name="Username">Its username, sanitized.</param>
/// <param name="LastChanged">When it last changed, as a date, or empty.</param>
/// <param name="Folder">Its folder, or <c>top level</c>.</param>
internal sealed record LoginChoiceRow(string Uuid, string Title, string Username, string LastChanged, string Folder)
{
    /// <summary>What a screen reader says of the row.</summary>
    internal string Spoken => $"{Title}, {Username}, changed {LastChanged}, in {Folder}";
}

/// <summary>
/// A page's new password that several saved logins match, in keypaste's own window centered on the desktop: the person picks the
/// login to update, saves a new login instead, or cancels (THREATS.md T-68).
/// </summary>
/// <remarks>Nothing is picked for them, and Update can be pressed only once they pick and the prompt has armed. Return updates nothing.</remarks>
internal sealed partial class LoginChoiceViewModel : PromptViewModel
{
    private readonly LoginChoicePrompt _prompt;
    private string? _chosen;
    private bool _savesNew;

    internal LoginChoiceViewModel(LoginChoicePrompt prompt)
        : base(Extension(prompt?.Identity))
    {
        ArgumentNullException.ThrowIfNull(prompt);

        _prompt = prompt;
        Rows = [.. prompt.Logins.Select(login => new LoginChoiceRow(
            login.Uuid,
            login.Title,
            login.Username.Length > 0 ? login.Username : Resources.Strings.NoUsername,
            login.LastChanged?.ToLocalTime().ToString("d", CultureInfo.CurrentCulture) ?? string.Empty,
            login.Folder.Length > 0 ? login.Folder : Resources.Strings.TopLevelFolder))];
        Title = Resources.Strings.UpdateWhichLogin;
        Explained = UseText.SiteChangedAPassword(prompt.Site);
        SaveNewCommand = new RelayCommand(SaveNew, () => !IsAnswered);
    }

    /// <summary>The question.</summary>
    internal string Title { get; }

    /// <summary>What happened and what Update does.</summary>
    internal string Explained { get; }

    /// <summary>The matching logins, in the vaults' order.</summary>
    internal IReadOnlyList<LoginChoiceRow> Rows { get; }

    /// <summary>The row picked, or null until the person picks one.</summary>
    [ObservableProperty]
    internal partial LoginChoiceRow? Picked { get; set; }

    /// <summary>Saves a new login instead of updating one.</summary>
    internal RelayCommand SaveNewCommand { get; }

    /// <summary>What the person chose, read once the prompt is answered.</summary>
    internal LoginChoiceAnswer Chosen(ApprovalAnswer answer) => answer != ApprovalAnswer.ApprovedOnce
        ? new LoginChoiceAnswer(answer, LoginChoiceAction.None, null)
        : Volatile.Read(ref _savesNew)
            ? new LoginChoiceAnswer(answer, LoginChoiceAction.SaveNew, null)
            : new LoginChoiceAnswer(answer, LoginChoiceAction.Update, Volatile.Read(ref _chosen));

    partial void OnPickedChanged(LoginChoiceRow? value)
    {
        // Only before the answer, which is a latch: what was picked when the person answered is what is updated.
        if (!IsAnswered)
        {
            Volatile.Write(ref _chosen, value?.Uuid);
        }

        Refresh();
    }

    private void SaveNew()
    {
        if (!InFrontToAllow())
        {
            return;
        }

        Volatile.Write(ref _savesNew, true);
        AllowOnceCommand.Execute(null);
    }

    /// <inheritdoc/>
    internal override string RequesterExplained =>
        $"keypaste can't check that {_prompt.Identity.Browser} is asking: any program on this computer can name keypaste's extension.";

    /// <inheritdoc/>
    /// <remarks>Save as new login writes as Update does, so it waits for the card to arm too.</remarks>
    internal override bool IsAllow(System.Windows.Input.ICommand? command) => base.IsAllow(command) || (command is not null && command == SaveNewCommand);

    /// <inheritdoc/>
    protected override bool CanAllow => Picked is not null || Volatile.Read(ref _savesNew);

    /// <inheritdoc/>
    protected override string Asks => $"{_prompt.Identity.Browser} asks which login on {_prompt.Site} gets a new password; {Rows.Count} match";

    /// <inheritdoc/>
    protected override void OnAllowsChanged() => SaveNewCommand.NotifyCanExecuteChanged();

    private static RequesterIdentity? Extension(BrowserIdentity? identity) =>
        identity is null ? null : new(identity.Browser, "keypaste extension");

    /// <inheritdoc/>
    internal override string Wants => "wants to save a new password";

    /// <inheritdoc/>
    internal override string Headline => _prompt.Site;

    /// <inheritdoc/>
    internal override bool AsksFromBrowser => true;

    /// <inheritdoc/>
    internal override string Who => RequesterAgent.Length > 0 ? Agent : "A browser";
}
