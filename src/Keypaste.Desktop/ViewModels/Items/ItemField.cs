using System.Windows.Input;
using Keypaste.Core;
using Keypaste.Desktop.Clipboard;
using Keypaste.Desktop.Presentation;
using Keypaste.Desktop.Resources;

namespace Keypaste.Desktop.ViewModels.Items;

/// <summary>The part of an item's field that a row can show, whether the field is built in or named in the vault.</summary>
internal abstract partial class ItemField(EntryDetailViewModel owner) : ObservableObject, ICountsCopies
{
    internal EntryDetailViewModel Owner { get; } = owner ?? throw new ArgumentNullException(nameof(owner));

    internal abstract FieldType Type { get; }

    internal abstract string DisplayName { get; }

    internal virtual string ValueName => DisplayName;

    internal virtual bool IsMachineName => false;

    internal virtual bool HasLinesUnder => HasAgentsGet || HasCodeProblem || Folds;

    /// <summary>Whether its value shows its first lines and folds the rest, so its label sits level with the first.</summary>
    private bool Folds => Type is FieldType.Text or FieldType.Url or FieldType.Email or FieldType.Date or FieldType.Note or FieldType.Secret;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(AgentMarkWords))]
    internal partial bool HasAgentMark { get; set; }

    internal string? AgentMarkWords => HasAgentMark ? Strings.AnAgentUsedItRecently : null;

    internal virtual bool IsEditing => false;

    /// <summary>Whether the row says why its save was refused; a named field's editor says it itself.</summary>
    internal virtual bool HasSaveProblem => false;

    internal virtual bool IsShown => true;

    internal virtual bool ShowsValue => true;

    /// <summary>Only text the row shows in the clear. A hidden value goes straight from its source to the drawing control.</summary>
    internal abstract string DisplayValue { get; }

    /// <summary>Whether its value is hidden until the person shows it, as its type says, and for a Note as the person chose.</summary>
    internal abstract bool StartsHidden { get; }

    /// <summary>Whether a later version of keypaste keeps that it is hidden in a form this one can't change.</summary>
    internal virtual bool HideKeptByNewer => false;

    /// <summary>Whether its cell draws its value, as dots until shown, rather than holding it as text.</summary>
    internal bool IsMasked => Type == FieldType.Secret || (IsMultiline && StartsHidden);

    /// <summary>Whether its stored value is text on the row that a person can select and copy a part of.</summary>
    internal bool ShowsText => IsMultiline ? !StartsHidden : FieldTypes.Of(Type).Group == FieldMenuGroup.CanBeShown;

    internal bool IsMultiline => Type == FieldType.Note;

    internal abstract IRevealSource? RevealSource { get; }

    internal abstract IAsyncRelayCommand? CopyValueCommand { get; }

    internal virtual string? CopyTip => Strings.CopyTheValueTheClipboardClearsItself;

    internal abstract ICommand? ClickCommand { get; }

    private AsyncRelayCommand? _copyName;

    /// <summary>Copies the field's name as its row shows it, which is no secret: the clipboard keeps it.</summary>
    internal AsyncRelayCommand CopyNameCommand => _copyName ??= new AsyncRelayCommand(() => Owner.Clipboard.CopyPlainAsync(DisplayName, Strings.FieldName));

    /// <summary>Opens Type and rules for the field, or null where nothing in it is the person's to choose.</summary>
    internal virtual RelayCommand? TypeAndRulesCommand => null;

    /// <summary>Asks before removing the field, or null where nothing of it can be removed.</summary>
    internal virtual RelayCommand? RemoveCommand => null;

    /// <summary>What another value calls the field to read it: as a link names it, and as a placeholder does where that differs.</summary>
    internal abstract IReadOnlyList<string> ReadNames { get; }

    /// <summary>The field's name as the vault holds it, or null for one that stands for several.</summary>
    internal abstract string? StoredName { get; }

    /// <summary>Whether a stage its item is in reads the field itself, as a variable.</summary>
    internal virtual bool IsVariable => false;

    /// <summary>Takes the field's value out of the item, as one revision.</summary>
    /// <returns>Whether the item changed.</returns>
    internal virtual bool RemoveFrom(Vault vault, EntryName item) => false;

    internal string ClickIcon => Type switch
    {
        FieldType.Email => "mail",
        _ => "external-link",
    };

    internal string? ClickVerb => Type == FieldType.Email ? Strings.Write : null;

    internal abstract EntryTotpRow? Code { get; }

    internal bool HasCode => Code is not null;

    private RelayCommand? _offerEdit;

    /// <summary>The key of an editable value that might be empty. Only the vault can answer for hidden values.</summary>
    internal abstract string? FieldToCheck { get; }

    internal ICommand? RowCommand => Code is { } code ? code.CopyCommand
        : FieldToCheck is null ? null
        : _offerEdit ??= Owner.OfferEditFor(this);

    internal abstract string? CodeProblem { get; }

    internal bool HasCodeProblem => CodeProblem is not null;

    internal abstract string? AgentsGet { get; }

    internal bool HasAgentsGet => AgentsGet is not null;

    /// <inheritdoc/>
    public CopySource CopySource { get; internal set; } = new();

    /// <inheritdoc/>
    public Task CopyCountedAsync(ClipboardCountdown clipboard, Func<Task> copy) => Owner.CopyCountedAsync(clipboard, copy);
}
