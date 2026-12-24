using Keypaste.Core;
using Keypaste.Desktop.Globalization;
using Keypaste.Desktop.Presentation;
using Keypaste.Desktop.ViewModels.Projects;

namespace Keypaste.Desktop.ViewModels.Items;

/// <summary>
/// One earlier state of an entry, as the detail pane lists it: when it was current, what it held,
/// and a way to see or copy its password.
/// </summary>
/// <remarks>
/// <para>
/// <b>The password is not a property of this object</b>, for the reason
/// <see cref="EnvVariableRow"/> gives: a row that carried its value would put every superseded
/// password of the selected entry in a view model for as long as the list is open, which is what
/// <c>SecretHygieneTests</c> exists to catch. <see cref="Reveal"/> reads it out of the open vault at
/// the moment of the press.
/// </para>
/// <para>
/// <b>It holds no <see cref="EntryRevision"/> either.</b> <see cref="VaultEntry"/> is a record, so
/// its generated <c>ToString</c> prints <see cref="VaultEntry.Password"/>, and a retained revision
/// would hand the characters to any sweep that stringifies what it finds.
/// </para>
/// <para>
/// <see cref="Index"/> is an ordinal within the reading that built this row and not an identifier.
/// <see cref="EntryHistoryViewModel"/> re-reads before using one, and
/// <see cref="ModifiedUtc"/>, <see cref="Title"/> and <see cref="MaskedLength"/> are what it checks
/// the reading against.
/// </para>
/// </remarks>
internal sealed partial class EntryRevisionRow : ObservableObject, IRevealSource
{
    private readonly EntryHistoryViewModel _owner;
    private readonly string _username;
    private readonly string _url;
    private readonly string _notes;
    private readonly bool _notesHidden;
    private readonly IReadOnlyList<(string Name, bool IsProtected)> _fields;
    private readonly IReadOnlyList<string> _tags;

    /// <param name="owner">The history it is listed in.</param>
    /// <param name="revision">What it held.</param>
    /// <param name="passwordDiffers">Whether its password is not the item's now; a bool, so the row holds neither.</param>
    internal EntryRevisionRow(EntryHistoryViewModel owner, EntryRevision revision, bool passwordDiffers)
    {
        ArgumentNullException.ThrowIfNull(owner);
        ArgumentNullException.ThrowIfNull(revision);

        _owner = owner;
        Index = revision.Index;
        ModifiedUtc = revision.ModifiedUtc;
        Title = revision.Fields.Title;
        MaskedLength = revision.Fields.Password.Length;
        PasswordDiffers = passwordDiffers;
        _username = revision.Fields.Username;
        _url = revision.Fields.Url;
        _notes = revision.Fields.Notes;
        _notesHidden = FieldTypes.StartsHidden(revision.Notes, ItemKind.None);
        NotesShown = new NotesReveal(() => DrawnNotes);
        _fields = [.. revision.CustomFields.Select(field => (field.Name, field.IsProtected))];
        _tags = [.. revision.Tags];
        FieldsSummary = Describe(_fields);
        TagsSummary = Describe(_tags);

        CopyNotesCommand = new AsyncRelayCommand(() => _owner.CopyNotes(this, _notes), () => _notes.Length > 0);
        CopyPasswordCommand = new AsyncRelayCommand(() => _owner.Copy(this), () => MaskedLength > 0);
    }

    /// <summary>This revision's position in the reading that built the list, newest first.</summary>
    internal int Index { get; }

    /// <summary>When this revision was last modified, as the vault recorded it.</summary>
    internal DateTime ModifiedUtc { get; }

    /// <summary>The title this revision carried. A name, and part of its fingerprint.</summary>
    /// <remarks>
    /// Not an address: KeePassXC can rename an entry, and the revisions either side of that rename
    /// answer to different paths while remaining one entry (<see cref="EntryRevision"/>'s remarks).
    /// It matters here because restoring one of them renames the entry back.
    /// </remarks>
    internal string Title { get; }

    /// <summary>When this revision was current, in local time as the Activity, Trash and Backups screens show a time.</summary>
    /// <remarks>The kind is set because a reader may hand back an unspecified one, which <see cref="DateTime.ToLocalTime"/> would take as local.</remarks>
    internal string When =>
        PersonTime.MomentWithSeconds(new DateTimeOffset(DateTime.SpecifyKind(ModifiedUtc, DateTimeKind.Utc)).ToLocalTime());

    /// <summary>The title as the list draws it.</summary>
    internal string DisplayTitle => EntryNameSanitizer.Sanitize(Title).Text;

    /// <summary>The row's name for a screen reader, which reads a list item by its content's text.</summary>
    /// <returns>When it was current and its scrubbed title, as the row draws them.</returns>
    public override string ToString() => $"{When}, {DisplayTitle}";

    /// <summary>The username this revision held, as the pane draws it.</summary>
    internal string DisplayUsername =>
        DisplayTextSanitizer.Sanitize(_username, DisplayTextSanitizer.MaximumLength).Text;

    /// <summary>The URL this revision held, as the pane draws it.</summary>
    internal string DisplayUrl =>
        DisplayTextSanitizer.Sanitize(_url, DisplayTextSanitizer.MaximumLength).Text;

    /// <summary>The notes this revision held, as the pane draws them, or empty while they are hidden.</summary>
    internal string DisplayNotes => NotesHidden ? string.Empty : DrawnNotes;

    /// <summary>Whether its notes are hidden: they were in this revision, or the item's are now, since a version KeePassXC keeps doesn't say.</summary>
    internal bool NotesHidden => _notes.Length > 0 && (_notesHidden || _owner.Current.NotesStartHidden);

    /// <summary>Whether its long fields show every line, all of them together.</summary>
    [ObservableProperty]
    internal partial bool ShowsAllLines { get; set; }

    internal bool NotesAreEmpty => _notes.Length == 0;

    /// <summary>What the eye of hidden notes shows.</summary>
    internal IRevealSource NotesShown { get; }

    private string DrawnNotes => DisplayTextSanitizer.SanitizeWhole(_notes);

    /// <summary>Whether its title is not the item's now; the list names it only then.</summary>
    internal bool TitleDiffers => !string.Equals(Title, _owner.Current.Title, StringComparison.Ordinal);

    internal bool PasswordDiffers { get; }

    internal bool HasPassword => MaskedLength > 0;

    // What is stored decides, not what is drawn: drawing cuts long text and takes out invisible characters.
    internal bool UsernameDiffers => !string.Equals(_username, _owner.Current.Username, StringComparison.Ordinal);

    internal bool UrlDiffers => !string.Equals(_url, _owner.Current.Url, StringComparison.Ordinal);

    internal bool NotesDiffer => !string.Equals(_notes, _owner.Current.Notes, StringComparison.Ordinal);

    internal bool FieldNamesDiffer => !_fields.SequenceEqual(_owner.Current.Fields.Select(row => (row.Name, row.IsProtected)));

    internal bool TagsDiffer => !_tags.SequenceEqual(_owner.Current.Tags.Select(chip => chip.Tag), StringComparer.Ordinal);

    /// <summary>What this revision holds that the item does not now, by field name, such as "Password, Notes"; custom field values are never read to compare them.</summary>
    internal string Changes => string.Join(", ", new (bool Differs, string Name)[]
    {
        (TitleDiffers, Resources.Strings.Title), (PasswordDiffers, Resources.Strings.Password), (UsernameDiffers, Resources.Strings.Username),
        (UrlDiffers, Resources.Strings.URL), (NotesDiffer, Resources.Strings.Notes), (FieldNamesDiffer, Resources.Strings.CustomFields), (TagsDiffer, Resources.Strings.Tags),
    }.Where(part => part.Differs).Select(part => part.Name));

    /// <summary>This revision's custom fields by name, each protected one saying so, and never a value.</summary>
    internal string FieldsSummary { get; }

    /// <summary>This revision's own tags.</summary>
    internal string TagsSummary { get; }

    /// <summary>Custom fields as the history's comparison names them: each name, scrubbed, with "(protected)" after a protected one.</summary>
    /// <param name="fields">The fields' names and protection.</param>
    /// <returns>The names, comma-separated, or empty for none.</returns>
    internal static string Describe(IEnumerable<(string Name, bool IsProtected)> fields) =>
        string.Join(", ", fields.Select(field => EntryNameSanitizer.Sanitize(field.Name).Text + (field.IsProtected ? " (protected)" : string.Empty)));

    /// <summary>Tags as the history's comparison names them, each scrubbed.</summary>
    /// <param name="tags">The tags.</param>
    /// <returns>The tags, comma-separated, or empty for none.</returns>
    internal static string Describe(IEnumerable<string> tags) =>
        string.Join(", ", tags.Select(tag => EntryNameSanitizer.Sanitize(tag).Text));

    /// <inheritdoc/>
    public int MaskedLength { get; }

    /// <summary>What a screen reader is told it reveals. Names the time, never the value.</summary>
    internal string Subject => $"the password from {When}";

    /// <summary>Copies this revision's password, with the auto-clearing countdown.</summary>
    internal AsyncRelayCommand CopyPasswordCommand { get; }

    internal AsyncRelayCommand CopyNotesCommand { get; }

    /// <inheritdoc/>
    public string? Reveal() => _owner.Reveal(this);

    /// <inheritdoc/>
    public void Conceal() => _owner.Conceal(this);
}
