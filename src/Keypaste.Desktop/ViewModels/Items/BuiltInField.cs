using System.Windows.Input;
using Keypaste.Core;
using Keypaste.Desktop.Presentation;
using Keypaste.Desktop.Resources;

namespace Keypaste.Desktop.ViewModels.Items;

/// <summary>A fixed field of the item. Its value and its actions stay with the item, including placeholder expansion on copy.</summary>
internal sealed partial class BuiltInField : ItemField
{
    internal BuiltInField(EntryDetailViewModel owner, NewItemField part)
        : base(owner)
    {
        Part = part;
        StoredName = part switch
        {
            NewItemField.Username => "UserName",
            NewItemField.Password => "Password",
            NewItemField.Url => "URL",
            NewItemField.Notes => "Notes",
            NewItemField.OneTimeCode => null,
            _ => throw new ArgumentOutOfRangeException(nameof(part)),
        };
        Type = StoredName is null ? FieldType.OneTimeCode
            : FieldTypes.OfStandard(StoredName) ?? throw new ArgumentOutOfRangeException(nameof(part));

        TypeAndRulesCommand = part == NewItemField.Notes ? new RelayCommand(() => Owner.OpenTypeAndRules(this), () => ShowsValue) : null;
        RemoveCommand = part is NewItemField.Username or NewItemField.Url or NewItemField.Notes ? Owner.Changes.Command(() => Owner.BeginRemoveField(this), () => ShowsValue) : null;
        Refresh();
    }

    internal NewItemField Part { get; }

    internal override string? StoredName { get; }

    /// <summary>Why the last save of this field was refused, until the next one.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSaveProblem))]
    internal partial string? SaveProblem { get; set; }

    internal override bool HasSaveProblem => SaveProblem is not null;

    internal override string? FieldToCheck => ShowsPlaceholder ? StoredName : null;

    internal override FieldType Type { get; }

    internal override string DisplayName => Part switch
    {
        NewItemField.Username => Owner.UsernameLabel,
        NewItemField.Password => Strings.Password,
        NewItemField.Url => Strings.URL,
        NewItemField.Notes => Strings.Notes,
        _ => Strings.TOTP,
    };

    internal override string ValueName => Part == NewItemField.Password ? Strings.ThePassword : DisplayName;

    internal override string DisplayValue => Part switch
    {
        NewItemField.Username => Owner.DisplayUsername,
        NewItemField.Url => Owner.DisplayUrl,
        NewItemField.Notes when !StartsHidden => Owner.DisplayNotes,
        _ => string.Empty,
    };

    internal override bool IsEditing => Part != NewItemField.OneTimeCode && Owner.IsEditing;

    internal override bool HideKeptByNewer => IsMultiline && Owner.NotesHideKeptByNewer;

    internal override bool StartsHidden => IsMultiline ? Owner.NotesStartHidden : FieldTypes.Of(Type).StartsHidden;

    private bool HasValue => Part switch
    {
        NewItemField.Username => Owner.HasUsername,
        NewItemField.Password => Owner.HasPassword,
        NewItemField.Url => Owner.HasUrl,
        NewItemField.Notes => Owner.ShowsNotes,
        _ => HasCode,
    };

    internal override bool ShowsValue => HasValue && !IsEditing;

    internal bool ShowsPlaceholder => !HasValue && !IsEditing;

    internal string? Placeholder => Part switch
    {
        NewItemField.Username => Strings.UsernameOrEmail,
        NewItemField.Password => Strings.TypeOrGenerateOne,
        NewItemField.Url => Strings.WebAddressStart,
        NewItemField.Notes => Strings.AddANote,
        _ => null,
    };

    internal override IRevealSource? RevealSource => Part switch
    {
        NewItemField.Password when ShowsValue => Owner,
        NewItemField.Notes when ShowsValue && StartsHidden => Owner.NotesShown,
        _ => null,
    };

    internal override IAsyncRelayCommand? CopyValueCommand => Part switch
    {
        NewItemField.Username when ShowsValue => Owner.CopyUsernameCommand,
        NewItemField.Password when ShowsValue => Owner.CopyPasswordCommand,
        NewItemField.Url when ShowsValue => Owner.CopyUrlCommand,
        NewItemField.Notes when ShowsValue => Owner.CopyNotesCommand,
        _ => null,
    };

    internal override string? CopyTip => Part switch
    {
        NewItemField.Username => Platform.ShortcutText.CopyUsername,
        NewItemField.Password => Strings.CopyThePassword,
        _ => null,
    };

    internal override ICommand? ClickCommand => Part == NewItemField.Url && ShowsValue ? Owner.OpenUrlCommand : null;

    internal override RelayCommand? TypeAndRulesCommand { get; }

    internal override RelayCommand? RemoveCommand { get; }

    internal override IReadOnlyList<string> ReadNames => Part switch
    {
        NewItemField.Username => ["username", "UserName"],
        NewItemField.Password => ["password", "Password"],
        NewItemField.Url => ["url", "URL"],
        NewItemField.Notes => ["notes", "Notes"],
        _ => [],
    };

    /// <summary>KeePass keeps its standard fields on every entry, so removing one empties it.</summary>
    internal override bool RemoveFrom(Vault vault, EntryName item)
    {
        ArgumentNullException.ThrowIfNull(vault);

        ItemEdit? emptied = Part switch
        {
            NewItemField.Username => new() { Username = string.Empty },
            NewItemField.Url => new() { Url = string.Empty },
            NewItemField.Notes => new() { Notes = string.Empty },
            _ => null,
        };

        return emptied is not null && vault.EditItem(item, emptied).Outcome == ItemEditOutcome.Edited;
    }

    internal override EntryTotpRow? Code => Part == NewItemField.OneTimeCode ? Owner.Totp : null;

    internal override string? CodeProblem => Part == NewItemField.OneTimeCode ? Owner.TotpProblem : null;

    internal override string? AgentsGet => Code?.AgentsGet;

    /// <summary>The item keeps the same row across edits and merges, so focus stays in the row it came from.</summary>
    internal void Refresh()
    {
        HasAgentMark = Part switch
        {
            NewItemField.Username => Owner.UsernameHasAgentMark,
            NewItemField.Password => Owner.PasswordHasAgentMark,
            NewItemField.Url => Owner.UrlHasAgentMark,
            NewItemField.Notes => Owner.NotesHasAgentMark,
            _ => false,
        };

        OnPropertyChanged(string.Empty);
    }
}
