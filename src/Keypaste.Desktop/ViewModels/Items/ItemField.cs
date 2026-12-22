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

    internal virtual bool HasLinesUnder => HasAgentsGet || HasCodeProblem;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(AgentMarkWords))]
    internal partial bool HasAgentMark { get; set; }

    internal string? AgentMarkWords => HasAgentMark ? Strings.AnAgentUsedItRecently : null;

    internal virtual bool IsEditing => false;

    internal virtual bool IsShown => true;

    internal virtual bool ShowsValue => true;

    /// <summary>Only text the type shows in the clear. A hidden value goes straight from its source to the drawing control.</summary>
    internal abstract string DisplayValue { get; }

    internal bool IsMasked => Type is FieldType.Secret or FieldType.Note or FieldType.File;

    internal bool IsMultiline => Type == FieldType.Note;

    internal abstract IRevealSource? RevealSource { get; }

    internal abstract IAsyncRelayCommand? CopyValueCommand { get; }

    internal virtual string? CopyTip => Strings.CopyTheValueTheClipboardClearsItself;

    internal abstract ICommand? ClickCommand { get; }

    internal string ClickIcon => Type switch
    {
        FieldType.Email => "mail",
        FieldType.Note => "book-open",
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
