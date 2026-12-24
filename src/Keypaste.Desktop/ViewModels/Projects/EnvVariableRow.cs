using Keypaste.Core;
using Keypaste.Desktop.Clipboard;
using Keypaste.Desktop.Presentation;

namespace Keypaste.Desktop.ViewModels.Projects;

/// <summary>
/// One row of a project's variable table: a name, a mask, and a way to see the value briefly; while it is edited in place, the
/// input its new value is typed in.
/// </summary>
/// <remarks>
/// <b>A hidden value is not a property of this object</b>; only one whose <see cref="Type"/> shows it is, as <see cref="ShownValue"/>. <see cref="Reveal"/> reads it out of the open
/// vault at the moment of the press and hands it to the control that draws it, which keeps it in a
/// private field until the finger comes up. A row that carried its value would put every variable's
/// value in memory, in a view model, for as long as the screen is open — the thing
/// <c>SecretHygieneTests</c> exists to catch.
/// </remarks>
internal sealed partial class EnvVariableRow : ObservableObject, IRevealSource, ICountsCopies
{
    private readonly EnvProjectViewModel _owner;
    private int _maskedLength;
    private bool _isConfirmingRemove;
    private bool _isEditing;

    internal EnvVariableRow(EnvProjectViewModel owner, EnvSource source, int length, string stage, string? id = null)
    {
        ArgumentNullException.ThrowIfNull(owner);
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(stage);

        _owner = owner;
        Source = source;
        Stage = stage;
        _maskedLength = length;
        Reference = KpReferences.WithId(KpReferences.For(owner.Name, stage, source.Key), id);

        CopyValueCommand = new AsyncRelayCommand(CopyAsync);
        CopyReferenceCommand = new AsyncRelayCommand(CopyReferenceAsync);
        RemoveCommand = new RelayCommand(() => _owner.BeginRemove(this));
        ReplaceCommand = new RelayCommand(() => _owner.BeginReplace(this));
    }

    /// <summary>The variable's name, as the vault holds it.</summary>
    internal string Key => Source.Key;

    /// <summary>The entry and field holding the value, which a copy, reveal, replace or removal addresses.</summary>
    internal EnvSource Source { get; }

    /// <summary>The value, as the table shows it, where its <see cref="Type"/> lets it show; null for every other.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsHidden))]
    internal partial string? ShownValue { get; private set; }

    /// <summary>What the table says of its type.</summary>
    [ObservableProperty]
    internal partial VariableType Type { get; private set; } = VariableType.Unread;

    /// <summary>Whether the row draws dots, which its eye shows the value behind.</summary>
    internal bool IsHidden => ShownValue is null;

    /// <summary>Whether an agent received the value lately, which the row's agent mark says.</summary>
    [ObservableProperty]
    internal partial bool HasAgentMark { get; private set; }

    /// <summary>Where a Reference leads, or why nowhere; null for a value of its own.</summary>
    internal FollowedReference? Followed { get; init; }

    /// <summary>Whether it is a link that gives no value, so its row has nothing to show or copy.</summary>
    internal bool IsBroken { get; init; }

    /// <summary>The deleted item its link needs back, while Trash holds it.</summary>
    internal RecycledEntry? Deleted { get; init; }

    /// <summary>The icon of the item its value comes from.</summary>
    internal string ItemIcon { get; init; } = string.Empty;

    /// <summary>The name as the table draws it.</summary>
    internal string DisplayKey => EntryNameSanitizer.Sanitize(Key).Text;

    /// <summary>How long its value is, for the mask.</summary>
    public int MaskedLength => _maskedLength;

    /// <summary>Copies the value, with the auto-clearing countdown.</summary>
    internal AsyncRelayCommand CopyValueCommand { get; }

    /// <summary>The stage the row lists the variable in.</summary>
    internal string Stage { get; }

    /// <summary>
    /// The <c>kp://</c> reference a run resolves to this variable's field in its stage, which holds no value, with the variable's ID
    /// once its project's record gives it one.
    /// </summary>
    internal string Reference { get; }

    /// <summary>Copies the reference plainly, since it holds no value, after giving the variable its ID where it has none.</summary>
    internal AsyncRelayCommand CopyReferenceCommand { get; }

    /// <summary>Asks to remove this variable.</summary>
    internal RelayCommand RemoveCommand { get; }

    /// <summary>Turns the row into its editor, which writes a new value over this one.</summary>
    internal RelayCommand ReplaceCommand { get; }

    /// <summary>Whether the row is its editor: a masked input for the new value, with Generate, Cancel and Save.</summary>
    internal bool IsEditing => _isEditing;

    /// <summary>Whether the row shows its value, neither edited nor asking to be removed.</summary>
    internal bool IsAtRest => !_isEditing && !_isConfirmingRemove;

    /// <summary>The new value typed in the row's editor; empty keeps the value it has.</summary>
    internal SecretField ReplacementValue => _owner.ReplacementValue;

    internal AsyncRelayCommand ConfirmReplaceCommand => _owner.ConfirmReplaceCommand;

    internal RelayCommand CancelReplaceCommand => _owner.CancelReplaceCommand;

    internal Func<string?> ReplaceDraft => _owner.ReplaceDraft;

    /// <summary>Whether the row asks, in place, to remove this variable.</summary>
    internal bool IsConfirmingRemove => _isConfirmingRemove;

    /// <summary>What the row asks before removing.</summary>
    internal string RemovePrompt => _owner.RemovePrompt;

    internal AsyncRelayCommand ConfirmRemoveCommand => _owner.ConfirmRemoveCommand;

    internal RelayCommand CancelRemoveCommand => _owner.CancelRemoveCommand;

    /// <inheritdoc/>
    public event EventHandler? Changed;

    /// <inheritdoc/>
    public string? Reveal() => _owner.Reveal(this);

    /// <inheritdoc/>
    public void Conceal() => _owner.Conceal(this);

    internal void ConfirmRemove(bool asking)
    {
        SetProperty(ref _isConfirmingRemove, asking, nameof(IsConfirmingRemove));
        OnPropertyChanged(nameof(RemovePrompt));
        OnPropertyChanged(nameof(IsAtRest));
    }

    internal void EditInPlace(bool editing)
    {
        SetProperty(ref _isEditing, editing, nameof(IsEditing));
        OnPropertyChanged(nameof(IsAtRest));
    }

    /// <summary>Takes the type Core gives the variable, and its value only where Core shows it, a value of several lines on the row's one line.</summary>
    internal void Describe(VariableType type, string value)
    {
        Type = type;
        ShownValue = type.ShowsValue ? DisplayTextSanitizer.SanitizeWhole(value).Replace('\n', ' ') : null;
    }

    internal void MarkAgentUse(bool lately) => HasAgentMark = lately;

    /// <summary>Picks up a new length after the value changed.</summary>
    internal void Resize(int length)
    {
        SetProperty(ref _maskedLength, length, nameof(MaskedLength));
        Changed?.Invoke(this, EventArgs.Empty);
    }

    private async Task CopyAsync()
    {
        if (_owner.ReadFilled(this) is { } value)
        {
            await CopyCountedAsync(_owner.Clipboard, () => _owner.Clipboard.CopyAsync(value, Key)).ConfigureAwait(true);
        }
    }

    private async Task CopyReferenceAsync() => await _owner.Clipboard.CopyPlainAsync(await _owner.ReferenceWithIdAsync(this).ConfigureAwait(true), Resources.Strings.Reference).ConfigureAwait(true);

    /// <inheritdoc/>
    public Task CopyCountedAsync(ClipboardCountdown clipboard, Func<Task> copy) => _owner.CopyCountedAsync(Source.HeldBy, clipboard, copy);
}
