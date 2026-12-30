using System.Globalization;
using Keypaste.Core;
using Keypaste.Desktop.Presentation;
using Keypaste.Desktop.Resources;

namespace Keypaste.Desktop.ViewModels.Items;

/// <summary>
/// One custom field in the entry pane, drawn as its type says: a value it can show in the clear, a mask revealed by its
/// eye, a one-time code's current code, what identifies a private key or a certificate, a passkey's site and account, or where a reference
/// leads; each with only the actions its type can give, and for a Special type one line saying what agents get.
/// </summary>
/// <remarks>
/// <para>
/// <b>A hidden value is not a property of this object.</b> <see cref="Reveal"/> reads it out of the open vault at the moment it is revealed,
/// as <see cref="Projects.TableCell"/> does, and the mask is a fixed width so nothing is read to draw it. Only a field whose type shows it in the
/// clear holds its value in <see cref="Value"/>. A private key or a certificate is read once, to say what identifies it, and only that is kept.
/// </para>
/// <para>
/// A field keypaste does not write (<see cref="EntryField.IsReadOnly"/>), such as KeePassXC's <c>otp</c>, is revealed and copied like any
/// other and offers nothing that changes it.
/// </para>
/// </remarks>
internal sealed partial class EntryFieldRow : ItemField, IRevealSource, IDisposable
{
    /// <summary>How many dots every field's mask draws, whatever its length.</summary>
    internal const int MaskWidth = 12;

    /// <summary>The row's editor while the item is in Edit, or null while it shows its value.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsShown))]
    internal partial EditedFieldRow? Editor { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsShown))]
    internal partial bool RemovedInEdit { get; set; }

    /// <summary>Whether the row shows its stored value.</summary>
    internal override bool IsShown => Editor is null && !RemovedInEdit;

    /// <param name="owner">The pane.</param>
    /// <param name="field">The field.</param>
    /// <param name="preset">The item's template's own field of that name, or null for one the person added.</param>
    internal EntryFieldRow(EntryDetailViewModel owner, EntryField field, PresetField? preset = null)
        : base(owner)
    {
        ArgumentNullException.ThrowIfNull(field);

        Name = field.Name;
        IsProtected = field.IsProtected;
        IsReadOnly = field.IsReadOnly;
        StoredType = field.Type;
        IsTypeGuessed = field.IsTypeGuessed;
        IsMarkedHidden = field.IsMarkedHidden;
        var shownAs = field.Name.StartsWith(CredentialFields.PasskeyPrefix, StringComparison.Ordinal) ? FieldType.Passkey : FieldDisplay.ShownAs(field, owner.Layout.Kind);
        Type = shownAs == FieldType.Text && preset is { IsMultiline: true } ? FieldType.Note : shownAs;
        StartsHidden = IsMultiline ? FieldDisplay.StartsHidden(field, owner.Layout.Kind) : FieldTypes.Of(Type).StartsHidden;
        HidesAsGuess = IsMultiline && field.IsTypeGuessed && FieldDisplay.StartsHidden(field with { IsMarkedHidden = false }, owner.Layout.Kind);
        HideKeptByNewer = IsMultiline && field.IsHideKeptByNewer;
        ShowsInClear = ShowsText && Type != FieldType.Checkbox;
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
        // A reference that leads nowhere gives agents nothing, and its own words say why.
        AgentsGet = Reference is { Source: null } ? null : owner.AgentsGetLine(Name, Type, Reference?.Shown);

        CopyValueCommand = new AsyncRelayCommand(CopyAsync, () => Copies);
        OpenCommand = new AsyncRelayCommand(() => Owner.OpenFieldAsync(this), () => Type == FieldType.Url);
        WriteCommand = new AsyncRelayCommand(() => Owner.WriteToFieldAsync(this), () => Type == FieldType.Email);
        SaveCopyCommand = new AsyncRelayCommand(() => Owner.SaveCertificateCopyAsync(this), () => HasCertificateFacts);
        GoToSourceCommand = new RelayCommand(() => Owner.GoTo(Reference!.Source!), () => Reference?.Source is not null);
        ToggleCommand = Owner.Changes.Command(() => Owner.ToggleCheckboxAsync(this), () => Type == FieldType.Checkbox && !IsReadOnly);
        ConfirmTypeCommand = Owner.Changes.Command(() => Owner.ConfirmFieldTypeAsync(this), () => HeldAs is not null && !IsReadOnly);
        GenerateCommand = Owner.Changes.Command(() => Owner.GenerateField(this), () => CanGenerate);
        RemoveCommand = Owner.Changes.Command(() => Owner.BeginRemoveField(this), () => !IsReadOnly);
        TypePopoverCommand = new RelayCommand(() => Owner.OpenTypePopover(this));

        if (Type == FieldType.PrivateKey)
        {
            PasteKeyCommand = Owner.Changes.Command(() => Owner.PasteKeyAsync(this), () => Owner.CanReplace(this));
            ImportKeyCommand = Owner.Changes.Command(() => Owner.ImportKeyAsync(this), () => Owner.CanReplace(this));
        }
    }

    /// <summary>The field's name, as the vault holds it. Addresses the field on every act.</summary>
    internal string Name { get; }

    /// <summary>The name as the pane draws it.</summary>
    /// <remarks>A passkey's row is named for what it is, since KeePassXC's attribute names are its own.</remarks>
    internal override string DisplayName => Type == FieldType.Passkey ? Strings.FieldTypePasskey : SaysSsl ? Strings.Ssl : EntryNameSanitizer.Sanitize(Name).Text;

    /// <summary>Whether the field's name is a machine name, such as a variable's, which its row draws in the monospace with its value.</summary>
    internal override bool IsMachineName => Items.EntryRow.IsMachineTitle(DisplayName);

    /// <summary>Whether lines sit under its value, which puts its label level with the value's first line.</summary>
    internal override bool HasLinesUnder => base.HasLinesUnder || IsHeld;

    internal bool IsProtected { get; }

    /// <summary>The type keypaste keeps for the field, or null when it has none.</summary>
    internal FieldType? StoredType { get; }

    /// <summary>Whether keypaste guessed the type and the person has not confirmed it.</summary>
    internal bool IsTypeGuessed { get; }

    /// <summary>Whether the person hid it.</summary>
    internal bool IsMarkedHidden { get; }

    /// <summary>How the field shows: its stored type, or what its protection and name say when it has none.</summary>
    internal override FieldType Type { get; }

    internal override bool StartsHidden { get; }

    /// <summary>Whether it is a note keypaste only guessed, which stays hidden until the person makes it a Note, whether or not they hid it too.</summary>
    internal bool HidesAsGuess { get; }

    internal override bool HideKeptByNewer { get; }

    /// <summary>Whether its value shows in the clear as text: Text, URL, Email and Date, and a Note nobody hid.</summary>
    internal bool ShowsInClear { get; }

    // A database's SSL mode is said in plain words, as its list says it.
    private bool SaysSsl => ShowsInClear && Name == DatabaseEngines.SslModeField && Owner.IsDatabase;

    /// <summary>The value of a field that shows in the clear or a checkbox, as the vault holds it; null for every other field, whose value is read only at a reveal or a copy.</summary>
    internal string? Value { get; }

    /// <summary>The value as the row draws it: a date in the person's own way of writing one.</summary>
    internal override string DisplayValue => Value switch
    {
        { Length: > 0 } when SaysSsl => Owner.SslText,
        null => string.Empty,
        _ when Type == FieldType.Date && FieldTypes.TryReadDate(Value, out var date) => date.ToString(FieldTypes.ShownDateFormat, CultureInfo.CurrentCulture),
        _ => DisplayTextSanitizer.SanitizeWhole(Value),
    };

    /// <summary>Whether a checkbox is checked.</summary>
    internal bool IsChecked => Type == FieldType.Checkbox && FieldTypes.IsChecked(Value ?? string.Empty);

    /// <summary>A checkbox's words beside its box.</summary>
    internal string CheckedText => IsChecked ? Strings.Yes : Strings.No;

    /// <summary>A one-time code's current code and its countdown; null for every other type.</summary>
    internal override EntryTotpRow? Code { get; }

    internal override string? CodeProblem { get; }

    /// <summary>A private key's kind and fingerprint, or null when it is not one or can't be read without its passphrase.</summary>
    internal PrivateKeyFacts? Key { get; }

    /// <summary>What the private key's row says in place of the key: its fingerprint, or that it can't be read.</summary>
    internal string KeyText => KeyWords(Key);

    /// <summary>A certificate's facts, or null when it is not one keypaste can read.</summary>
    internal CertificateFacts? Certificate { get; }

    internal bool HasCertificateFacts => Certificate is not null;

    /// <summary>What the certificate row says at rest: the name it is for.</summary>
    internal string CertificateName => CertificateWords(Certificate);

    internal string CertificateSubject => Certificate?.Subject ?? string.Empty;

    internal string CertificateIssuer => Certificate?.Issuer ?? string.Empty;

    internal string CertificateNames => Certificate is { } facts ? string.Join(", ", facts.Names) : string.Empty;

    /// <summary>When the certificate expires and how far off that is, such as "2 Jan 2027 · in 20 days".</summary>
    internal string CertificateExpires => Certificate is { } facts
        ? UseText.ExpiresOn(facts.Expires.ToLocalTime().ToString("d MMM yyyy", CultureInfo.CurrentCulture), UseText.InDays(DaysLeft))
        : string.Empty;

    /// <summary>Days until the certificate expires; negative once it has.</summary>
    internal int DaysLeft => Certificate is { } facts ? FieldFacts.DaysLeft(facts, Owner.CertificatesCountedAt) : int.MaxValue;

    /// <summary>Whether the certificate expires inside the warning window, which turns its expiry the warning colour.</summary>
    internal bool ExpiresSoon => Certificate is not null && Owner.CertificateWarnDays > 0 && DaysLeft <= Owner.CertificateWarnDays;

    /// <summary>Says anew what follows from <see cref="DaysLeft"/>.</summary>
    internal void CertificateDaysCounted()
    {
        if (HasCertificateFacts)
        {
            OnPropertyChanged(nameof(CertificateExpires));
            OnPropertyChanged(nameof(ExpiresSoon));
        }
    }

    /// <summary>The window's words beside a soon expiry, such as "warns at 30 days".</summary>
    internal string WarnWindow => UseText.WarnsAt(Owner.CertificateWarnDays);

    /// <summary>A passkey's account and site, as the item holds them beside it; its key is never read.</summary>
    internal string PasskeyAccount => Owner.PasskeyAccount;

    internal string PasskeySite => Owner.PasskeySite;

    /// <summary>Where a Reference leads, or null for any other type.</summary>
    internal FollowedReference? Reference { get; }

    internal bool IsReference => Type == FieldType.Reference;

    /// <summary>Its source as "Item › Field", or why it leads nowhere.</summary>
    internal string ReferenceText => SourceWords(Reference);

    /// <summary>Whether its source is gone, which draws it in the warning tone.</summary>
    internal bool ReferenceMissing => IsReference && Reference?.Source is null;

    /// <summary>The one line under a Special type's row saying what agents get, or null for every other type.</summary>
    internal override string? AgentsGet { get; }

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

    /// <summary>Whether keypaste leaves the field to KeePassXC.</summary>
    internal bool IsReadOnly { get; }

    /// <summary>Whether the field can be changed from here.</summary>
    internal bool IsWritable => !IsReadOnly;

    // Template rows have no date picker. A checkbox toggles directly, and Passkey has no editable value here.
    internal override string? FieldToCheck =>
        IsWritable && IsShown && Value is null or "" && Type is not (FieldType.Passkey or FieldType.Checkbox)
            && (Type != FieldType.Date || Owner.Layout.Place(Name) is null) ? Name : null;

    /// <summary>Whether Generate is offered: on a secret keypaste may write, since a password in place of a key or a certificate would break it.</summary>
    internal bool CanGenerate => !IsReadOnly && IsProtected && Type == FieldType.Secret;

    /// <summary>What the row says about the field beside its name.</summary>
    internal string Kind => IsReadOnly ? "KeePassXC" : IsProtected ? "protected" : "plain";

    /// <inheritdoc/>
    public int MaskedLength => MaskWidth;

    internal override IRevealSource? RevealSource => IsMasked ? this : null;

    internal override AsyncRelayCommand CopyValueCommand { get; }

    /// <summary>What the value's own button does: opens a web address, writes to an email address; null for every other type.</summary>
    internal override System.Windows.Input.ICommand? ClickCommand => Type switch
    {
        FieldType.Url => OpenCommand,
        FieldType.Email => WriteCommand,
        _ => null,
    };

    /// <summary>Opens a web address in the browser, its placeholders filled in.</summary>
    internal AsyncRelayCommand OpenCommand { get; }

    /// <summary>Writes to an email address in the person's mail app.</summary>
    internal AsyncRelayCommand WriteCommand { get; }

    /// <summary>Saves a copy of a certificate where the person chooses.</summary>
    internal AsyncRelayCommand SaveCopyCommand { get; }

    /// <summary>Opens the item a Reference leads to.</summary>
    internal RelayCommand GoToSourceCommand { get; }

    /// <summary>Toggles a checkbox and saves it.</summary>
    internal AsyncRelayCommand ToggleCommand { get; }

    /// <summary>Confirms on this computer the type set elsewhere, which agents then get it as.</summary>
    internal AsyncRelayCommand ConfirmTypeCommand { get; }

    /// <summary>Generate, on a secret: Edit with a generated value for it.</summary>
    internal RelayCommand GenerateCommand { get; }

    /// <summary>Puts the private key on the clipboard in place of this one, or null on a field that holds none.</summary>
    internal AsyncRelayCommand? PasteKeyCommand { get; }

    /// <summary>Puts the private key in a file the person chooses in place of this one, or null on a field that holds none.</summary>
    internal AsyncRelayCommand? ImportKeyCommand { get; }

    internal override RelayCommand? RemoveCommand { get; }

    internal override IReadOnlyList<string> ReadNames => [Name];

    internal override string StoredName => Name;

    internal override bool IsVariable => EnvConvention.IsVariableField(Name, Owner.Name.Title);

    internal override bool RemoveFrom(Vault vault, EntryName item) => vault.RemoveField(item, Name);

    internal override RelayCommand TypePopoverCommand { get; }

    /// <inheritdoc/>
    public string? Reveal() => Type switch
    {
        FieldType.OneTimeCode => Owner.ReadFieldCode(this),
        FieldType.Secret or FieldType.Note or FieldType.Certificate => Owner.ReadField(Name),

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

        if ((Type == FieldType.OneTimeCode ? Owner.ReadFieldCode(this) : Owner.ReadFilledField(this)) is { } value)
        {
            await Owner.CopyCountedAsync(() => Owner.Clipboard.CopyAsync(value, DisplayName, CopySource)).ConfigureAwait(true);
        }
    }

    /// <summary>What a reference's row says: its source as Item › Field, or why it leads nowhere.</summary>
    internal static string SourceWords(FollowedReference? followed) => followed is { Refusal: { } refusal } ? refusal : followed?.Shown ?? Strings.ItsSourceIsGone;

    /// <summary>What a private key's row says of it: its fingerprint, or that it can't be read.</summary>
    internal static string KeyWords(PrivateKeyFacts? key) => key is { Fingerprint: var fingerprint } ? Shortened(fingerprint) : Strings.NotAKeyKeypasteCanRead;

    /// <summary>What a certificate's row says of it: the name it is for, or that it can't be read.</summary>
    internal static string CertificateWords(CertificateFacts? certificate) => certificate is { } facts ? CommonName(facts.Subject) : Strings.NotACertificateKeypasteCanRead;

    /// <summary>A fingerprint as a person compares one: its start and end, such as <c>SHA256:koeA…bJvY</c>.</summary>
    private static string Shortened(string fingerprint) =>
        fingerprint.IndexOf(':', StringComparison.Ordinal) is var colon and > 0 && fingerprint.Length - colon > 12
            ? string.Concat(fingerprint.AsSpan(0, colon + 5), "…", fingerprint.AsSpan(fingerprint.Length - 4))
            : fingerprint;

    private static string CommonName(string subject) =>
        subject.Split(',', StringSplitOptions.TrimEntries).FirstOrDefault(part => part.StartsWith("CN=", StringComparison.Ordinal)) is { } cn ? cn[3..] : subject;
}
