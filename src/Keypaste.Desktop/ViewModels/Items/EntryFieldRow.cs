using System.Globalization;
using Keypaste.Core;
using Keypaste.Desktop.Clipboard;
using Keypaste.Desktop.Presentation;
using Keypaste.Desktop.Resources;
using Keypaste.Desktop.ViewModels.Projects;

namespace Keypaste.Desktop.ViewModels.Items;

/// <summary>
/// One custom field in the entry pane, drawn as its type says: a value it can show in the clear, a mask revealed by its
/// eye, a one-time code's current code, what identifies a private key or a certificate, a passkey's site and account, or where a reference
/// leads; each with only the actions its type can give, and for a Special type one line saying what agents get.
/// </summary>
/// <remarks>
/// <para>
/// <b>A hidden value is not a property of this object.</b> <see cref="Reveal"/> reads it out of the open vault at the moment it is revealed,
/// as <see cref="EnvVariableRow"/> does, and the mask is a fixed width so nothing is read to draw it. Only a field whose type shows it in the
/// clear holds its value in <see cref="Value"/>. A private key or a certificate is read once, to say what identifies it, and only that is kept.
/// </para>
/// <para>
/// A field keypaste does not write (<see cref="EntryField.IsReadOnly"/>), such as KeePassXC's <c>otp</c>, is revealed and copied like any
/// other and offers nothing that changes it.
/// </para>
/// </remarks>
internal sealed partial class EntryFieldRow : ObservableObject, IRevealSource, ICountsCopies, IDisposable
{
    /// <summary>How many dots every field's mask draws, whatever its length.</summary>
    internal const int MaskWidth = 12;

    /// <summary>The row's editor while the item is in Edit, or null while it shows its value.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsEdited), nameof(IsShown))]
    internal partial EditedFieldRow? Editor { get; set; }

    /// <summary>Whether the field is open in Edit.</summary>
    internal bool IsEdited => Editor is not null;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsShown))]
    internal partial bool RemovedInEdit { get; set; }

    /// <summary>Whether the row shows its stored value.</summary>
    internal bool IsShown => Editor is null && !RemovedInEdit;

    private readonly EntryDetailViewModel _owner;

    /// <param name="owner">The pane.</param>
    /// <param name="field">The field.</param>
    /// <param name="preset">The item's template's own field of that name, or null for one the person added.</param>
    internal EntryFieldRow(EntryDetailViewModel owner, EntryField field, PresetField? preset = null)
    {
        ArgumentNullException.ThrowIfNull(owner);
        ArgumentNullException.ThrowIfNull(field);

        _owner = owner;
        Name = field.Name;
        IsProtected = field.IsProtected;
        IsReadOnly = field.IsReadOnly;
        StoredType = field.Type;
        IsTypeGuessed = field.IsTypeGuessed;
        var shownAs = field.Name.StartsWith(CredentialFields.PasskeyPrefix, StringComparison.Ordinal) ? FieldType.Passkey : FieldTypes.ShownAs(field, owner.Layout.Kind);
        Type = shownAs == FieldType.Text && preset is { IsMultiline: true } ? FieldType.Note : shownAs;
        ShowsInClear = FieldTypes.Of(Type).Group == FieldMenuGroup.CanBeShown && Type != FieldType.Checkbox;
        Value = ShowsInClear || Type == FieldType.Checkbox ? owner.ReadField(field.Name) ?? string.Empty : null;

        switch (Type)
        {
            case FieldType.PrivateKey:
                Key = FieldFacts.TryReadPrivateKey(owner.ReadField(field.Name), out var key) ? key : null;
                break;
            case FieldType.Certificate:
                Certificate = FieldFacts.TryReadCertificate(owner.ReadField(field.Name), out var certificate) ? certificate : null;
                break;
            case FieldType.Reference:
                Reference = owner.FollowField(field.Name);
                break;
            case FieldType.OneTimeCode:
                (Code, CodeProblem) = owner.CodeRowFor(this);
                break;
            default:
                break;
        }

        HeldAs = owner.HeldTypeOf(field.Name) is { } held && FieldTypes.Strictness(held) > FieldTypes.Strictness(Type) ? held : null;
        AgentsGet = owner.AgentsGetLine(Type, Reference?.Shown);

        CopyValueCommand = new AsyncRelayCommand(CopyAsync, () => Copies);
        OpenCommand = new AsyncRelayCommand(() => _owner.OpenFieldAsync(this), () => Type == FieldType.Url);
        WriteCommand = new AsyncRelayCommand(() => _owner.WriteToFieldAsync(this), () => Type == FieldType.Email);
        OpenNoteCommand = new RelayCommand(() => _owner.OpenNote(this), () => Type == FieldType.Note);
        SaveCopyCommand = new AsyncRelayCommand(() => _owner.SaveCertificateCopyAsync(this), () => HasCertificateFacts);
        GoToSourceCommand = new RelayCommand(() => _owner.GoTo(Reference!.Source!), () => Reference?.Source is not null);
        ToggleCommand = new AsyncRelayCommand(() => _owner.ToggleCheckboxAsync(this), () => Type == FieldType.Checkbox && !IsReadOnly);
        ConfirmTypeCommand = new AsyncRelayCommand(() => _owner.ConfirmFieldTypeAsync(this), () => HeldAs is not null && !IsReadOnly);
        GenerateCommand = new RelayCommand(() => _owner.GenerateField(this), () => !IsReadOnly && IsProtected);
        RemoveCommand = new RelayCommand(() => _owner.BeginRemoveField(this), () => !IsReadOnly);
        TypeAndRulesCommand = new RelayCommand(() => _owner.OpenTypeAndRules(this));
    }

    /// <summary>The field's name, as the vault holds it. Addresses the field on every act.</summary>
    internal string Name { get; }

    /// <summary>The name as the pane draws it.</summary>
    /// <remarks>A passkey's row is named for what it is, since KeePassXC's attribute names are its own.</remarks>
    internal string DisplayName => Type == FieldType.Passkey ? Strings.FieldTypePasskey : EntryNameSanitizer.Sanitize(Name).Text;

    /// <summary>Whether an agent was released this field within the recent window, which its row marks.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(AgentMarkWords))]
    internal partial bool HasAgentMark { get; set; }

    /// <summary>What the mark says, "An agent used it: recently", or null with no mark.</summary>
    internal string? AgentMarkWords => HasAgentMark ? Strings.AnAgentUsedItRecently : null;

    /// <summary>Whether the field's name is a machine name, such as a variable's, which its row draws in the monospace with its value.</summary>
    internal bool IsMachineName => Items.EntryRow.IsMachineTitle(DisplayName);

    /// <summary>Whether lines sit under its value, which puts its label level with the value's first line.</summary>
    internal bool HasLinesUnder => IsMultiline || HasAgentsGet || IsHeld || HasCertificateFacts || HasCodeProblem;

    internal bool IsProtected { get; }

    /// <summary>The type keypaste keeps for the field, or null when it has none.</summary>
    internal FieldType? StoredType { get; }

    /// <summary>Whether keypaste guessed the type and the person has not confirmed it.</summary>
    internal bool IsTypeGuessed { get; }

    /// <summary>How the field shows: its stored type, or what its protection and name say when it has none.</summary>
    internal FieldType Type { get; }

    /// <summary>The type's name, as Type and rules shows it.</summary>
    internal string TypeName => FieldTypeWords.Name(Type);

    /// <summary>Whether its value shows in the clear as text: Text, URL, Email and Date.</summary>
    internal bool ShowsInClear { get; }

    /// <summary>Whether it shows a mask, revealed only by its eye: a Secret or a Note, which starts hidden.</summary>
    internal bool IsMasked => Type is FieldType.Secret or FieldType.Note;

    /// <summary>The value of a field that shows in the clear or a checkbox, as the vault holds it; null for every other field, whose value is read only at a reveal or a copy.</summary>
    internal string? Value { get; }

    /// <summary>Whether its value takes lines once shown: a Note.</summary>
    internal bool IsMultiline => Type == FieldType.Note;

    /// <summary>Whether a ⌘-click on its value opens it: a web address.</summary>
    internal bool IsLink => Type == FieldType.Url;

    /// <summary>The value as the row draws it: a date in the person's own way of writing one.</summary>
    internal string DisplayValue => Value switch
    {
        null => string.Empty,
        _ when Type == FieldType.Date && FieldTypes.TryReadDate(Value, out var date) => date.ToString("d MMM yyyy", CultureInfo.CurrentCulture),
        _ => DisplayTextSanitizer.Sanitize(Value, DisplayTextSanitizer.MaximumLength).Text,
    };

    /// <summary>Whether it is a checkbox, which a click toggles and which has no editing state.</summary>
    internal bool IsCheckbox => Type == FieldType.Checkbox;

    /// <summary>Whether a checkbox is checked.</summary>
    internal bool IsChecked => Type == FieldType.Checkbox && FieldTypes.IsChecked(Value ?? string.Empty);

    /// <summary>A checkbox's words beside its box.</summary>
    internal string CheckedText => IsChecked ? Strings.Yes : Strings.No;

    /// <summary>A one-time code's current code and its countdown; null for every other type.</summary>
    internal EntryTotpRow? Code { get; }

    internal bool HasCode => Code is not null;

    internal IAsyncRelayCommand? CopyCodeCommand => Code?.CopyCommand;

    internal string? CodeProblem { get; }

    internal bool HasCodeProblem => CodeProblem is not null;

    /// <summary>A private key's kind and fingerprint, or null when it is not one or can't be read without its passphrase.</summary>
    internal PrivateKeyFacts? Key { get; }

    internal bool IsPrivateKey => Type == FieldType.PrivateKey;

    /// <summary>What the private key's row says in place of the key: its fingerprint, or that it can't be read.</summary>
    internal string KeyText => Key is { Fingerprint: var fingerprint } ? Shortened(fingerprint) : Strings.NotAKeyKeypasteCanRead;

    /// <summary>A certificate's facts, or null when it is not one keypaste can read.</summary>
    internal CertificateFacts? Certificate { get; }

    internal bool IsCertificate => Type == FieldType.Certificate;

    internal bool HasCertificateFacts => Certificate is not null;

    /// <summary>What the certificate row says at rest: the name it is for.</summary>
    internal string CertificateName => Certificate is { } facts ? CommonName(facts.Subject) : Strings.NotACertificateKeypasteCanRead;

    internal string CertificateSubject => Certificate?.Subject ?? string.Empty;

    internal string CertificateIssuer => Certificate?.Issuer ?? string.Empty;

    internal string CertificateNames => Certificate is { } facts ? string.Join(", ", facts.Names) : string.Empty;

    /// <summary>When the certificate expires and how far off that is, such as "2 Jan 2027 · in 20 days".</summary>
    internal string CertificateExpires => Certificate is { } facts
        ? UseText.ExpiresOn(facts.Expires.ToLocalTime().ToString("d MMM yyyy", CultureInfo.CurrentCulture), UseText.InDays(DaysLeft))
        : string.Empty;

    /// <summary>Days until the certificate expires; negative once it has.</summary>
    internal int DaysLeft => Certificate is { } facts ? FieldFacts.DaysLeft(facts, _owner.Now) : int.MaxValue;

    /// <summary>Whether the certificate expires inside the warning window, which turns its expiry the warning colour.</summary>
    internal bool ExpiresSoon => Certificate is not null && _owner.CertificateWarnDays > 0 && DaysLeft <= _owner.CertificateWarnDays;

    /// <summary>The window's words beside a soon expiry, such as "warns at 30 days".</summary>
    internal string WarnWindow => UseText.WarnsAt(_owner.CertificateWarnDays);

    internal bool IsPasskey => Type == FieldType.Passkey;

    /// <summary>A passkey's account and site, as the item holds them beside it; its key is never read.</summary>
    internal string PasskeyAccount => _owner.PasskeyAccount;

    internal string PasskeySite => _owner.PasskeySite;

    /// <summary>Where a Reference leads, or null for any other type.</summary>
    internal FollowedReference? Reference { get; }

    internal bool IsReference => Type == FieldType.Reference;

    /// <summary>Its source as "Item › Field", or why it leads nowhere.</summary>
    internal string ReferenceText => Reference is { Refusal: { } refusal } ? refusal : Reference?.Shown ?? Strings.ItsSourceIsGone;

    /// <summary>Whether its source is gone, which draws it in the warning tone.</summary>
    internal bool ReferenceMissing => IsReference && Reference?.Source is null;

    /// <summary>The one line under a Special type's row saying what agents get, or null for every other type.</summary>
    internal string? AgentsGet { get; }

    internal bool HasAgentsGet => AgentsGet is not null;

    /// <summary>
    /// The stricter type this computer's app recorded for the field, when its type was since loosened elsewhere: agents keep getting it as
    /// that until the person confirms the new type here.
    /// </summary>
    internal FieldType? HeldAs { get; }

    internal bool IsHeld => HeldAs is not null;

    /// <summary>What the row says while its looser type waits for the person.</summary>
    internal string HeldText => HeldAs is { } held
        ? UseText.TypedElsewhere(FieldTypeWords.Name(Type), FieldTypeWords.Name(held))
        : string.Empty;

    /// <summary>The confirming button's words, naming the type it confirms.</summary>
    internal string ConfirmTypeText => UseText.ConfirmType(FieldTypeWords.Name(Type));

    /// <summary>A code field can copy only a computed code, never its setup value.</summary>
    internal bool Copies => Type == FieldType.OneTimeCode
        ? HasCode
        : Type is not (FieldType.PrivateKey or FieldType.Passkey or FieldType.Certificate or FieldType.Checkbox or FieldType.Reference);

    /// <summary>Whether its value is drawn in the shared copyable value; a one-time code's has a template of its own.</summary>
    internal bool CopiesAsText => Copies && !HasCode;

    /// <summary>Whether keypaste leaves the field to KeePassXC.</summary>
    internal bool IsReadOnly { get; }

    /// <summary>Whether the field can be changed from here.</summary>
    internal bool IsWritable => !IsReadOnly;

    /// <summary>Whether Generate is offered: on a protected field keypaste may write.</summary>
    internal bool CanGenerate => !IsReadOnly && IsProtected && Type == FieldType.Secret;

    /// <summary>What the row says about the field beside its name.</summary>
    internal string Kind => IsReadOnly ? "KeePassXC" : IsProtected ? "protected" : "plain";

    /// <inheritdoc/>
    public int MaskedLength => MaskWidth;

    internal AsyncRelayCommand CopyValueCommand { get; }

    /// <summary>What the value's own button does: opens a web address, writes to an email address; null for every other type.</summary>
    internal System.Windows.Input.ICommand? ClickCommand => Type switch
    {
        FieldType.Url => OpenCommand,
        FieldType.Email => WriteCommand,
        FieldType.Note => OpenNoteCommand,
        _ => null,
    };

    /// <summary>That button's icon.</summary>
    internal string ClickIcon => Type switch
    {
        FieldType.Email => "mail",
        FieldType.Note => "book-open",
        _ => "external-link",
    };

    /// <summary>That button's verb, before the field's name.</summary>
    internal string? ClickVerb => Type == FieldType.Email ? Strings.Write : null;

    /// <summary>Opens a web address in the browser, its placeholders filled in.</summary>
    internal AsyncRelayCommand OpenCommand { get; }

    /// <summary>Writes to an email address in the person's mail app.</summary>
    internal AsyncRelayCommand WriteCommand { get; }

    /// <summary>Opens a Note's lines to read.</summary>
    internal RelayCommand OpenNoteCommand { get; }

    /// <summary>Saves a copy of a certificate where the person chooses.</summary>
    internal AsyncRelayCommand SaveCopyCommand { get; }

    /// <summary>Opens the item a Reference leads to.</summary>
    internal RelayCommand GoToSourceCommand { get; }

    /// <summary>Toggles a checkbox and saves it.</summary>
    internal AsyncRelayCommand ToggleCommand { get; }

    /// <summary>Confirms on this computer the type set elsewhere, which agents then get it as.</summary>
    internal AsyncRelayCommand ConfirmTypeCommand { get; }

    /// <summary>Generate, on a protected field: Edit with a generated value for it.</summary>
    internal RelayCommand GenerateCommand { get; }

    internal RelayCommand RemoveCommand { get; }

    /// <summary>Opens Type and rules for the field.</summary>
    internal RelayCommand TypeAndRulesCommand { get; }

    /// <inheritdoc/>
    public string? Reveal() => Type switch
    {
        FieldType.OneTimeCode => _owner.ReadFieldCode(this),
        FieldType.Secret or FieldType.Note or FieldType.Certificate => _owner.ReadField(Name),

        // A private key, a passkey and a one-time code's setup key are never shown, here as anywhere.
        _ => null,
    };

    /// <inheritdoc/>
    /// <remarks>The value was only ever the control's; there is nothing here to give back.</remarks>
    public void Conceal()
    {
    }

    /// <summary>Stops a one-time code's countdown.</summary>
    public void Dispose() => Code?.Dispose();

    private async Task CopyAsync()
    {
        if (!Copies)
        {
            return;
        }

        if ((Type == FieldType.OneTimeCode ? _owner.ReadFieldCode(this) : _owner.ReadFilledField(this)) is { } value)
        {
            await _owner.CopyCountedAsync(() => _owner.Clipboard.CopyAsync(value, DisplayName)).ConfigureAwait(true);
        }
    }

    /// <inheritdoc/>
    public Task CopyCountedAsync(ClipboardCountdown clipboard, Func<Task> copy) => _owner.CopyCountedAsync(clipboard, copy);

    /// <summary>A fingerprint as a person compares one: its start and end, such as <c>SHA256:koeA…bJvY</c>.</summary>
    private static string Shortened(string fingerprint) =>
        fingerprint.IndexOf(':', StringComparison.Ordinal) is var colon and > 0 && fingerprint.Length - colon > 12
            ? string.Concat(fingerprint.AsSpan(0, colon + 5), "…", fingerprint.AsSpan(fingerprint.Length - 4))
            : fingerprint;

    private static string CommonName(string subject) =>
        subject.Split(',', StringSplitOptions.TrimEntries).FirstOrDefault(part => part.StartsWith("CN=", StringComparison.Ordinal)) is { } cn ? cn[3..] : subject;
}
