using Keypaste.Desktop.Presentation;
using Keypaste.Desktop.Resources;

namespace Keypaste.Desktop.ViewModels.Projects;

/// <summary>An environment's name being typed: a new one's, or a new name for one there is.</summary>
internal sealed partial class EnvironmentNameViewModel : ObservableObject
{
    private readonly Func<string, string?> _refused;
    private readonly Func<string, Task<string?>> _confirm;
    private readonly string? _before;

    /// <param name="before">The name it has, or null for a new environment.</param>
    /// <param name="title">What the form is called.</param>
    /// <param name="hint">What is said while nothing is wrong.</param>
    /// <param name="action">What its button says.</param>
    /// <param name="refused">Why a name can't be used, or null.</param>
    /// <param name="confirm">Saves the name, and answers what went wrong.</param>
    /// <param name="close">Closes the form.</param>
    internal EnvironmentNameViewModel(string? before, string title, string hint, string action, Func<string, string?> refused, Func<string, Task<string?>> confirm, Action close)
    {
        _before = before;
        _refused = refused;
        _confirm = confirm;
        Title = title;
        Hint = hint;
        Action = action;
        Name = before ?? string.Empty;
        Problem = null;
        CancelCommand = SheetCancel.Of(close, ConfirmCommand);
    }

    internal bool IsNew => _before is null;

    internal string Title { get; }

    internal string Hint { get; }

    /// <summary>The name, in lower case with dashes as it is typed.</summary>
    internal string Name
    {
        get;
        set
        {
            if (SetProperty(ref field, EnvNameTyping.Stage(value ?? string.Empty)))
            {
                HasFailed = false;
                Problem = field.Length == 0 || field == _before ? null : _refused(field);
                ConfirmCommand.NotifyCanExecuteChanged();
            }
        }
    } = string.Empty;

    /// <summary>Why the name can't be used or wasn't saved, or null.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasProblem), nameof(HasNoProblem))]
    [NotifyCanExecuteChangedFor(nameof(ConfirmCommand))]
    internal partial string? Problem { get; private set; }

    internal bool HasProblem => Problem is not null;

    internal bool HasNoProblem => !HasProblem;

    /// <summary>Whether the last try to save it failed, so it can be tried again as it is.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ActionLabel))]
    [NotifyCanExecuteChangedFor(nameof(ConfirmCommand))]
    internal partial bool HasFailed { get; private set; }

    private string Action { get; }

    internal string ActionLabel => HasFailed ? Strings.TryAgain : Action;

    /// <summary>What leaving would lose, or null.</summary>
    internal string? Draft => Name.Length > 0 && Name != _before ? "this new name" : null;

    private bool CanConfirm => Name.Length > 0 && (HasNoProblem || HasFailed);

    internal IRelayCommand CancelCommand { get; }

    [RelayCommand(CanExecute = nameof(CanConfirm))]
    private async Task ConfirmAsync()
    {
        // Return on the name it has leaves it as it is.
        if (Name == _before)
        {
            CancelCommand.Execute(null);
            return;
        }

        var problem = await _confirm(Name).ConfigureAwait(true);
        HasFailed = problem is not null;
        Problem = problem;
    }
}
