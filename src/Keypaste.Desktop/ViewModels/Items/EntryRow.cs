using System.ComponentModel;
using Keypaste.Core;
using Keypaste.Core.Activity;
using Keypaste.Core.Web;
using Keypaste.Desktop.Presentation;
using Keypaste.Desktop.Resources;

namespace Keypaste.Desktop.ViewModels.Items;

/// <summary>
/// One line of the entry list: a name, where it lives, its username and its web address, and nothing else.
/// </summary>
/// <param name="Title">The entry's title.</param>
/// <param name="GroupPath">Its group, or empty for No folder.</param>
/// <param name="Fields">
/// Which of the entry's fields the current query was found in, or
/// <see cref="MatchedFields.None"/> when there is no query.
/// </param>
/// <remarks>
/// <para>
/// <b>The list shows title, kind, group, agent use, username and URL, and never a password or a
/// custom field's value.</b> A username and a web address are what KeePassXC's table shows
/// too; the password, the notes and every custom field stay out of the row, so "the list holds no
/// secret" is a claim about the list rather than about which entry happens to be selected. An
/// implementation that read every password into every row would fail <c>SecretHygieneTests</c> on the
/// entry it never selected.
/// </para>
/// <para>
/// <b><see cref="Fields"/> and <see cref="Tags"/> are what came from a search, and neither is a
/// value.</b> The matching happens in <see cref="Core.Vault.SearchShown"/>: what comes back is a member of a
/// fixed enum and the entry's own tags the query was in, which are labels rather than values.
/// </para>
/// </remarks>
internal sealed record EntryRow(string Title, string GroupPath, MatchedFields Fields = MatchedFields.None) : INotifyPropertyChanged
{
    private EntryUseState _use;
    private string _lastUsedText = string.Empty;

    /// <inheritdoc/>
    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>In use while an agent's request waits on this entry, which the row's dot shows; else recent or idle by its last use, an agent's or the person's browser's.</summary>
    internal EntryUseState Use
    {
        get => _use;
        private set
        {
            if (_use != value)
            {
                _use = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Use)));
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsRecent)));
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsIdle)));
            }
        }
    }

    private EntryUseState _agentUse;

    /// <summary>An agent's own use alone, the person's browser fills left out (THREATS T-59): waiting on it, or released to one within the recent window.</summary>
    internal EntryUseState AgentUse
    {
        get => _agentUse;
        private set
        {
            if (_agentUse != value)
            {
                _agentUse = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(AgentUse)));
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(HasAgentMark)));
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(AgentMarkWords)));
            }
        }
    }

    /// <summary>Whether the row carries the agent mark (DESIGN, Agent mark): an agent acted on the item within the recent window or is asking for it now.</summary>
    internal bool HasAgentMark => _agentUse != EntryUseState.Idle;

    /// <summary>The mark's words, which a screen reader says and its tooltip shows (DESIGN, Agent mark: always paired with words).</summary>
    internal string AgentMarkWords => UseText.AgentUsedIt(LastUsedText);

    internal bool IsRecent => _use == EntryUseState.Recent;

    internal bool IsIdle => _use == EntryUseState.Idle;

    /// <summary>"in use", "4m ago", "3h ago", "2d ago" or "never"; empty until activity is read.</summary>
    internal string LastUsedText
    {
        get => _lastUsedText;
        private set
        {
            if (!string.Equals(_lastUsedText, value, StringComparison.Ordinal))
            {
                _lastUsedText = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(LastUsedText)));
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(AgentMarkWords)));
            }
        }
    }

    private bool _needsAttention;

    /// <summary>Whether Security's last check found a problem with the item's password that nobody dismissed, which the row's dot shows.</summary>
    internal bool NeedsAttention
    {
        get => _needsAttention;
        set
        {
            if (_needsAttention != value)
            {
                _needsAttention = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(NeedsAttention)));
            }
        }
    }

    /// <summary>When the person last copied one of its values in keypaste (GL-098), or null when never, which search ranks by.</summary>
    internal long? CopiedTicks { get; set; }

    /// <summary>The item's usage count while it counts as copied from, which ranks items copied from at the same time.</summary>
    internal ulong CopyCount { get; set; }

    /// <summary>When it was last used, for sorting: in use is the latest there is, and never answered has no time.</summary>
    internal long? LastUsedTicks { get; private set; }

    /// <summary>When it was last used, by an agent or by the person's copy, which the list's Recent sort reads; null when never.</summary>
    internal long? RecentTicks => new[] { LastUsedTicks, CopiedTicks }.Max();

    /// <summary>Takes this entry's use from the latest picture, without rebuilding the list.</summary>
    /// <param name="activity">The picture.</param>
    /// <param name="now">The time to measure from.</param>
    internal void Apply(EntryActivity activity, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(activity);

        // A path names both items of a pair, so of one of them only what names its UUID is its own.
        var use = activity.Use(Name, byItem: SharesItsName);
        Use = use.State;
        AgentUse = activity.Access(Name, byItem: SharesItsName).Use.State;
        LastUsedText = UseText.LastUsed(use, now);
        LastUsedTicks = use.State == EntryUseState.InUse ? long.MaxValue : use.LastUsed?.UtcTicks;
    }

    /// <summary>Rows are the same row when they are the same item of the same kind, show the same fields and are found for the same reason; their use is not identity.</summary>
    /// <param name="other">The other row.</param>
    /// <returns>Whether they are equal.</returns>
    public bool Equals(EntryRow? other) =>
        other is not null
        && ReferenceEquals(Vault, other.Vault)
        && string.Equals(Uuid, other.Uuid, StringComparison.Ordinal)
        && string.Equals(Title, other.Title, StringComparison.Ordinal)
        && string.Equals(GroupPath, other.GroupPath, StringComparison.Ordinal)
        && string.Equals(Username, other.Username, StringComparison.Ordinal)
        && string.Equals(Url, other.Url, StringComparison.Ordinal)
        && Kind == other.Kind
        && Certificate?.Expires == other.Certificate?.Expires
        && CertificateDaysLeft == other.CertificateDaysLeft
        && CertificateWarnDays == other.CertificateWarnDays
        && Certificate?.IsForTls == other.Certificate?.IsForTls
        && string.Equals(SharedNameTell, other.SharedNameTell, StringComparison.Ordinal)
        && string.Equals(Variable, other.Variable, StringComparison.Ordinal)
        && string.Equals(StageLine, other.StageLine, StringComparison.Ordinal)
        && Fields == other.Fields
        && SearchScore == other.SearchScore
        && Tags.SequenceEqual(other.Tags, StringComparer.Ordinal)
        && Marks.Count == other.Marks.Count
        && Marks.Zip(other.Marks).All(pair => pair.First.Field == pair.Second.Field && pair.First.Tag == pair.Second.Tag && pair.First.Label == pair.Second.Label && pair.First.Spans.SequenceEqual(pair.Second.Spans));

    /// <inheritdoc/>
    public override int GetHashCode() => HashCode.Combine(Title, GroupPath, Fields);

    /// <summary>The item's KDBX UUID, which tells this row from another of the same name.</summary>
    internal required string Uuid { get; init; }

    /// <summary>The vault the item is in, whose session reads and writes it, or null for the list's own vault.</summary>
    internal Session.AppVaultSession? Vault { get; init; }

    /// <summary>Whether <paramref name="other"/> is this item, in the same vault, however often its list was read again.</summary>
    internal bool IsSameItem(EntryRow other) => string.Equals(Uuid, other.Uuid, StringComparison.Ordinal) && ReferenceEquals(Vault, other.Vault) && Is(other.Name);

    /// <summary>The vault's title, muted on the row where the list holds several vaults' items; otherwise empty.</summary>
    internal string VaultName { get; init; } = string.Empty;

    /// <summary>Its vault, at the row's end where the list holds several vaults' items, a search's results included (A13); otherwise empty.</summary>
    internal string Trail => VaultName;

    internal bool HasTrail => Trail.Length > 0;

    /// <summary>What core reads and writes this item through.</summary>
    /// <remarks>
    /// Carries the title the vault holds and is never sanitized. <see cref="Path"/> is the two
    /// joined, and joining is lossy: a title containing a separator and a group of that name
    /// produce the same string, so a mutation addressed by path can reach the wrong entry.
    /// </remarks>
    internal EntryName Name => new(GroupPath, Title) { Uuid = Uuid };

    /// <summary>Whether another item holds this UUID too, which KeePass's format forbids and a damaged file can do.</summary>
    internal bool SharesItsUuid { get; init; }

    /// <summary>Whether <paramref name="item"/> reaches this row's item: its UUID, and its name too where the UUID alone cannot say.</summary>
    /// <param name="item">A name carrying a UUID, or null.</param>
    /// <returns>Whether it is this item.</returns>
    internal bool Is(EntryName? item) =>
        item is not null
        && string.Equals(item.Uuid, Uuid, StringComparison.Ordinal)
        && (!SharesItsUuid || item == Name);

    /// <summary>Whether another item in this group has this title.</summary>
    internal bool SharesItsName => SharedNameTell is not null;

    /// <summary>What tells this item from the others of its name, empty when nothing does, or null when no other has it.</summary>
    internal string? SharedNameTell { get; init; }

    /// <summary>What tells this item from another of its title in another folder, which the list shows beside it; null when no other has the title.</summary>
    internal string? SharedTitleTell { get; init; }

    /// <summary>The path as a sentence names this item, with its tell when another item has the path too.</summary>
    internal string DisplayPath => SameNameTells.WithTell(EntryNameSanitizer.SanitizePath(Path).Text, SharedNameTell);

    /// <summary>The title as a sentence names this item, with its tell when another item has the path too.</summary>
    internal string DisplayName => SameNameTells.WithTell(DisplayTitle, SharedNameTell);

    /// <summary>The item as a sentence away from its row names it: <see cref="DisplayName"/>, or a variable with its stages, such as "API_TOKEN (billing › prod)".</summary>
    internal string SentenceName => IsVariable ? SameNameTells.WithTell(DisplayTitle, StagesTelling) : DisplayName;

    /// <summary>The entry's full path, as a person reads and types it.</summary>
    /// <remarks>
    /// <b>A label and a lookup, not an identity</b> — see <see cref="Name"/>. It carries the title
    /// the vault holds and is never sanitized, because selection matching goes through it. What the
    /// screen shows is <see cref="DisplayTitle"/>.
    /// </remarks>
    internal string Path => GroupPath.Length == 0 ? Title : GroupPath + "/" + Title;

    /// <summary>The title as the list draws it, scrubbed of anything that misrepresents it; a variable's name, or an unnamed item's site, else its username.</summary>
    internal string DisplayTitle => Presentation.UnnamedItem.Shown(Variable ?? Title, Url, Username);

    /// <summary>Whether the item has no title, so its row shows its site or username in the title's place, muted.</summary>
    internal bool IsUnnamed => Presentation.UnnamedItem.IsUnnamed(Title);

    /// <summary>The row's name for a screen reader, which reads a list item by its content's text.</summary>
    /// <returns>The row's columns, as it draws them, which hold no secret.</returns>
    public override string ToString() =>
        string.Join(", ", new[] { DisplayTitle, StageLine, Why, FolderReason, DisplayUsername, DisplayUrl, KindLabel, ExpirySpoken, VaultName, ChangedText, HasAgentMark ? UseText.AgentUsedIt(LastUsedText) : LastUsedText, NeedsAttention ? Resources.Strings.NeedsReview : null }.Where(column => !string.IsNullOrEmpty(column)));

    /// <summary>The entry's username, as the vault holds it. Never drawn; see <see cref="DisplayUsername"/>.</summary>
    internal string Username { get; init; } = string.Empty;

    /// <summary>The entry's web address, as the vault holds it. Never drawn; see <see cref="DisplayUrl"/>.</summary>
    internal string Url { get; init; } = string.Empty;

    /// <summary>The username column, scrubbed as the item's preview scrubs it.</summary>
    internal string DisplayUsername => DisplayTextSanitizer.Sanitize(Username, DisplayTextSanitizer.MaximumLength).Text;

    /// <summary>The URL column, scrubbed as the item's preview scrubs it.</summary>
    internal string DisplayUrl => DisplayTextSanitizer.Sanitize(Url, DisplayTextSanitizer.MaximumLength).Text;

    /// <summary>The name of the project variable the item is of its own (<see cref="VariableItem"/>), or null for any other item.</summary>
    internal string? Variable { get; init; }

    /// <summary>Where a project variable of its own is, such as "billing › dev" or "3 stages in 2 projects", drawn under its name wherever it is listed; empty for any other item.</summary>
    internal string StageLine { get; init; } = string.Empty;

    /// <summary>Whether the item is a project variable of its own, which All items leaves to its project and to search.</summary>
    internal bool IsVariable => Variable is not null;

    /// <summary>
    /// The row's second line: why it is in a result, what tells it from another of its title, its username, or its kind, followed by its
    /// folder when only the folder matched, such as "maya@acme.dev · in Work"; never a password or a field's value.
    /// </summary>
    /// <summary>
    /// Whether the row's one line carries its detail after the title: only where it says why the row is here or tells it from another of its name,
    /// such as a search's match in the username or a folder, never a username on every row.
    /// </summary>
    internal bool ShowsDetail => Why.Length > 0 || FolderReason.Length > 0 || SharedNameTell is { Length: > 0 } || SharedTitleTell is { Length: > 0 } || (Fields & MatchedFields.Username) != 0;

    /// <summary>
    /// Whether a line under the name says why a search found the row (A13), what tells it from another of its title (A11) or which stages a variable is in.
    /// </summary>
    internal bool TellsBelow => IsVariable || ShowsDetail;

    /// <summary>The line under the name: a variable's stages and why a search found it beyond them, or any other item's detail.</summary>
    internal string BelowLine => !IsVariable ? SecondLine : StagesReason + Why;

    /// <summary>Where the search found its words in <see cref="BelowLine"/>; none in a variable's stages, which the search reads as tags.</summary>
    internal IReadOnlyList<TextSpan> BelowLineMarks => !IsVariable ? SecondLineMarks : [.. Moved(WhyFound.Marks, StagesReason.Length)];

    /// <summary>What a variable's line says before why a search found it.</summary>
    private string StagesReason => Why.Length > 0 ? StagesTelling + UseText.DetailSeparator : StagesTelling;

    /// <summary>A variable's stages, and its tell where another item has its path too.</summary>
    private string StagesTelling => SharedNameTell is { Length: > 0 } tell ? StageLine + UseText.DetailSeparator + tell : StageLine;

    /// <summary>
    /// Whether the title is a machine name, drawn in the monospace: one word with no space that holds a dot, a dash, an underscore or a slash, as
    /// <c>.env.newsletter</c>, <c>github-deploy</c> or <c>STRIPE_KEY</c> do; a web address such as <c>dashboard.example.com</c> reads as words, and a
    /// file such as <c>notes.md</c> does not, though its ending is also a web address's.
    /// </summary>
    internal bool IsMachineName => IsVariable || IsMachineTitle(DisplayTitle);

    // Files people keep in a vault. An ending that sites use more than files do, such as .sh, is left out.
    private static readonly HashSet<string> _fileEndings = new(
        [".txt", ".md", ".json", ".yml", ".yaml", ".toml", ".ini", ".conf", ".cfg", ".csv", ".log", ".xml", ".pdf", ".zip", ".key", ".pem", ".pub", ".ppk", ".crt", ".cer", ".p12", ".pfx", ".kdbx"],
        StringComparer.OrdinalIgnoreCase);

    internal static bool IsMachineTitle(string title)
    {
        if (title.Length == 0 || title.Any(char.IsWhiteSpace))
        {
            return false;
        }

        if (_fileEndings.Contains(System.IO.Path.GetExtension(title)))
        {
            return true;
        }

        if (title.Contains('.', StringComparison.Ordinal) && title[0] != '.' && Uri.CheckHostName(title) == UriHostNameType.Dns)
        {
            return false;
        }

        return title.IndexOfAny(['.', '-', '_', '/']) >= 0;
    }

    internal string SecondLine => Why.Length > 0 ? UsernameBeforeWhy + Why
        : FolderReason.Length > 0 ? TellBeforeFolder + FolderReason
        : Telling;

    /// <summary>What tells the item from another of its title, before the folder a search found it by.</summary>
    private string TellBeforeFolder => SharedNameTell is { Length: > 0 } || SharedTitleTell is { Length: > 0 } ? Telling + UseText.DetailSeparator : string.Empty;

    /// <summary>The username, before why a search found the item, when some of its words are in the username and the rest inside the item.</summary>
    private string UsernameBeforeWhy => UsernameFound.Text is { Length: > 0 } username ? username + UseText.DetailSeparator : string.Empty;

    /// <summary>The username a search found the item by, such as "username hostmaster"; nothing when it found none of its words there.</summary>
    private FoundReason UsernameFound => (Fields & MatchedFields.Username) != 0 && DisplayUsername.Length > 0
        ? FoundReason.Naming(names => UseText.MatchedUsername(names[0]), [(DisplayUsername, UsernameMarks)])
        : FoundReason.None;

    private string Telling =>
        SharedNameTell is { Length: > 0 } tell ? tell
        : SharedTitleTell is { Length: > 0 } titleTell ? titleTell
        : UsernameFound.Text.Length > 0 ? UsernameFound.Text
        : DisplayUsername.Length > 0 ? DisplayUsername
        : KindLabel;

    /// <summary>The folder a search found the item by when nothing else matched, such as "in Work / AWS"; empty otherwise.</summary>
    internal string FolderReason => Fields == MatchedFields.GroupPath && VaultFolders.IsFolder(GroupPath) ? UseText.InFolder(VaultFolders.NameOf(GroupPath)) : string.Empty;

    /// <summary>Where the search found its words in <see cref="FolderReason"/>; none where scrubbing changed a name the folder draws.</summary>
    internal IReadOnlyList<TextSpan> FolderReasonMarks
    {
        get
        {
            var name = VaultFolders.NameOf(GroupPath);

            if (FolderReason.Length == 0 || !string.Equals(name, GroupPath.Replace("/", VaultFolders.Separator, StringComparison.Ordinal), StringComparison.Ordinal))
            {
                return [];
            }

            // Each '/' of the path is drawn as " / ", so a mark moves on by the separator's extra width for every '/' before it.
            var at = FolderReason.LastIndexOf(name, StringComparison.Ordinal);
            int Drawn(int index) => at + index + ((VaultFolders.Separator.Length - 1) * GroupPath.AsSpan(0, index).Count('/'));
            return [.. SpansIn(MatchedFields.GroupPath).Select(span => new TextSpan(Drawn(span.Start), Drawn(span.Start + span.Length) - Drawn(span.Start)))];
        }
    }

    /// <summary>Whether the item carries the favorite tag, which lists it in Favorites.</summary>
    internal bool IsFavorite { get; init; }

    /// <summary>Whether the item carries the shared tag, which lists it in Shared with me.</summary>
    internal bool IsShared { get; init; }

    /// <summary>The project its stage tag puts it in, by name, or empty.</summary>
    internal string Project { get; init; } = string.Empty;

    /// <summary>The registrable domain of the item's website, scrubbed for drawing, which search suggests as a site; empty without a website.</summary>
    internal string Site => _site ??= WebOrigin.TryReadItem(Url.Trim(), out var origin)
        ? DisplayTextSanitizer.Sanitize(origin.Site ?? origin.Host, DisplayTextSanitizer.MaximumLength).Text
        : string.Empty;

    private string? _site;

    /// <summary>When the item last changed, as its file records it, or null when it was not read.</summary>
    internal DateTimeOffset? Modified { get; init; }

    /// <summary>When the item last changed, for sorting.</summary>
    internal long? ModifiedTicks => Modified?.UtcTicks;

    /// <summary>When the item last changed, "Changed" and the moment; empty when it was not read.</summary>
    internal string ChangedText { get; init; } = string.Empty;

    /// <summary>The row's tooltip, which carries the time the row does not draw.</summary>
    internal string? ChangedTip => ChangedText.Length > 0 ? ChangedText : null;

    /// <summary>Where the search found its words in each field that matched, as Core places them; none outside a search.</summary>
    internal IReadOnlyList<MatchMarks> Marks { get; init; } = [];

    /// <summary>Where the search found its words in the title the row draws; none where scrubbing changed what it draws.</summary>
    internal IReadOnlyList<TextSpan> TitleMarks =>
        string.Equals(DisplayTitle, Title, StringComparison.Ordinal) ? SpansIn(MatchedFields.Title)
        : IsVariable && Title.StartsWith(DisplayTitle, StringComparison.Ordinal) ? [.. SpansIn(MatchedFields.Title).Where(span => span.Start < DisplayTitle.Length).Select(span => span with { Length = Math.Min(span.Length, DisplayTitle.Length - span.Start) })]
        : [];

    /// <summary>Where the search found its words in the username the row draws; none where scrubbing changed what it draws.</summary>
    internal IReadOnlyList<TextSpan> UsernameMarks => string.Equals(DisplayUsername, Username, StringComparison.Ordinal) ? SpansIn(MatchedFields.Username) : [];

    /// <summary>Where the search found its words in the second line: its username, the tags, fields and attachments its reason names, or the folder it was found by.</summary>
    internal IReadOnlyList<TextSpan> SecondLineMarks =>
        Why.Length > 0 ? [.. UsernameFound.Marks, .. Moved(WhyFound.Marks, UsernameBeforeWhy.Length)]
        : FolderReason.Length > 0 ? [.. Moved(FolderReasonMarks, TellBeforeFolder.Length)]
        : string.Equals(SecondLine, UsernameFound.Text, StringComparison.Ordinal) ? UsernameFound.Marks
        : string.Equals(SecondLine, DisplayUsername, StringComparison.Ordinal) ? UsernameMarks
        : [];

    private static IEnumerable<TextSpan> Moved(IEnumerable<TextSpan> marks, int by) => marks.Select(mark => mark with { Start = mark.Start + by });

    /// <summary>The tags a search found the item by, such as "tag work", each marked where its words lie.</summary>
    /// <param name="tags">The tags to name, as the vault holds them.</param>
    internal FoundReason TagsFound(IEnumerable<string> tags) =>
        FoundReason.Naming(UseText.MatchedTags, [.. tags.Select(tag => Drawn(tag, Marks.FirstOrDefault(mark => string.Equals(mark.Tag, tag, StringComparison.Ordinal))))]);

    /// <summary>A label scrubbed as a name is, with its marks unless scrubbing changed it.</summary>
    private static (string Name, IReadOnlyList<TextSpan> Spans) Drawn(string label, MatchMarks? found) =>
        EntryNameSanitizer.Sanitize(label).Text is var name && string.Equals(name, label, StringComparison.Ordinal) ? (name, found?.Spans ?? []) : (name, []);

    private IReadOnlyList<TextSpan> SpansIn(MatchedFields field) => Marks.FirstOrDefault(mark => mark.Field == field)?.Spans ?? [];

    /// <summary>How well the current query matched, as Core scores it: higher ranks first; zero outside a search.</summary>
    internal int SearchScore { get; init; }

    /// <summary>The entry's own tags the current query was in, or none when there is no query or it matched no tag.</summary>
    internal IReadOnlyList<string> Tags { get; init; } = [];

    /// <summary>Whether the search asks for a tag by <c>tag:</c>, so the row names it even where the title or the username matched too.</summary>
    internal bool AsksForTag { get; init; }

    /// <summary>What sort of entry this is, read from which fields are filled in.</summary>
    internal EntryKind Kind { get; init; }

    /// <summary>The certificate the item is for, or null for any other item.</summary>
    internal CertificateFacts? Certificate { get; init; }

    /// <summary>The days before that certificate expires as <see cref="CountCertificateDays"/> last counted them, negative once it has.</summary>
    internal int? CertificateDaysLeft { get; private set; }

    /// <summary>Counts the days again, so the row says the same number as the open item (<see cref="EntriesViewModel"/> counts both at one time).</summary>
    internal void CountCertificateDays(DateTimeOffset now)
    {
        if (Certificate is { } facts && FieldFacts.DaysLeft(facts, now) is var days && days != CertificateDaysLeft)
        {
            CertificateDaysLeft = days;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(string.Empty));
        }
    }

    /// <summary>How many days before a certificate expires its row says so; 0 for never.</summary>
    internal int CertificateWarnDays { get; init; }

    /// <summary>Whether the item's certificate expires inside the warning window, which its row says at its end.</summary>
    internal bool ExpiresSoon => !IsVariable && CertificateDaysLeft is { } days && CertificateWarnDays > 0 && days <= CertificateWarnDays;

    /// <summary>The days left as the row draws them, such as "20 days", or "Expired".</summary>
    internal string ExpiryText => ExpiresSoon ? UseText.DaysLeft(CertificateDaysLeft!.Value) : string.Empty;

    /// <summary>The same in full, such as "expires in 20 days", for the row's tip and a screen reader.</summary>
    internal string ExpirySpoken => ExpiresSoon ? UseText.CertificateExpiresIn(CertificateDaysLeft!.Value) : string.Empty;

    /// <summary>The icon the row draws for its kind, or for its certificate.</summary>
    internal string Icon => EntryKinds.Icon(IsVariable ? EntryKind.Project : Kind, !IsVariable && Certificate is not null);

    /// <summary>The kind column: login, note and so on.</summary>
    internal string KindLabel => IsVariable ? Resources.Strings.Variable : EntryKinds.Label(Kind, Certificate?.IsForTls);

    /// <summary>Whether a word of the search was found only inside the item, in a field, an attachment's name or the notes.</summary>
    internal bool IsFoundInside => (Fields & (MatchedFields.FieldName | MatchedFields.FieldValue | MatchedFields.Notes | MatchedFields.Attachment)) != 0;

    /// <summary>
    /// What inside the item a search found, such as "field Region", "Region", "attachment lease.pdf" or "Notes"; never what the field or the notes
    /// say, and nothing for a project variable's own field, whose name the row already draws as its title.
    /// </summary>
    internal FoundReason FoundInside
    {
        get
        {
            if (!IsFoundInside)
            {
                return FoundReason.None;
            }

            List<(string Name, IReadOnlyList<TextSpan> Spans)> Named(MatchedFields what) =>
                [.. Marks.Where(mark => mark.Field == what && !string.Equals(mark.Label, Variable, StringComparison.Ordinal)).Select(mark => Drawn(mark.Label!, mark))];

            var fields = Named(MatchedFields.FieldName);

            return FoundReason.Joined(
            [
                FoundReason.Naming(UseText.MatchedFields, fields),
                .. Named(MatchedFields.FieldValue).Select(found => found.Name).Except(fields.Select(found => found.Name), StringComparer.Ordinal).Select(name => new FoundReason(name, [])),
                FoundReason.Naming(UseText.MatchedAttachments, Named(MatchedFields.Attachment)),
                Fields.HasFlag(MatchedFields.Notes) ? new FoundReason(Resources.Strings.Notes, []) : FoundReason.None,
            ]);
        }
    }

    /// <summary>What a match the row does not draw was found in, the website, tags by name or what is inside the item; empty when the title or the username shows it all, unless the search asked for a tag.</summary>
    /// <remarks>A tag, a field's name and an attachment's name are labels, scrubbed as a name is.</remarks>
    internal string Why => WhyFound.Text;

    private FoundReason WhyFound
    {
        get
        {
            // The line under a variable's name already says its projects' tags.
            var tags = Fields.HasFlag(MatchedFields.Tag) ? Tags.Where(tag => !IsVariable || ProjectTag.Read(tag).Kind != ProjectTagKind.Member) : [];

            if (Fields.HasFlag(MatchedFields.Title) || Fields.HasFlag(MatchedFields.Username))
            {
                return AsksForTag ? FoundReason.Joined([TagsFound(tags), FoundInside]) : FoundInside;
            }

            return FoundReason.Joined([Fields.HasFlag(MatchedFields.Url) ? new FoundReason(Resources.Strings.URL, []) : FoundReason.None, TagsFound(tags), FoundInside]);
        }
    }
}
