namespace Keypaste.Core.Requests;

/// <summary>What became of a browser's request at the vault's owner.</summary>
public enum BrowserOutcome
{
    /// <summary>Done as asked.</summary>
    Done = 0,

    /// <summary>Nothing holds the vault unlocked for this connection: it is locked, or the request belongs to an unlock that has ended.</summary>
    Locked = 1,

    /// <summary>Refused, by the owner or by the person it asked.</summary>
    Refused = 2,

    /// <summary>The pairing named is not one this browser holds.</summary>
    NotPaired = 3,
}

/// <summary>Asks the vault's owner to pair the browser attached on this connection.</summary>
/// <param name="IdentificationKey">The public identification key the extension made for the pairing, in base64.</param>
/// <remarks>The extension presents that key again to prove the pairing, so it is a bearer key and is not printed.</remarks>
public sealed record BrowserPairRequest(string IdentificationKey)
{
    /// <summary>The vault this connection attached to.</summary>
    public string Vault { get; init; } = string.Empty;

    /// <summary>The session this connection attached to.</summary>
    public string Session { get; init; } = string.Empty;

    /// <summary>A description with the key left out.</summary>
    /// <returns>The vault and session.</returns>
    public override string ToString() => $"BrowserPairRequest {{ Vault = {Vault}, Session = {Session} }}";
}

/// <summary>Asks the vault's owner whether a pairing the extension holds is this browser's.</summary>
/// <param name="Pairing">The pairing's id, as the extension keeps it.</param>
/// <param name="IdentificationKey">The pairing's identification key, in base64.</param>
public sealed record BrowserCheckRequest(string Pairing, string IdentificationKey)
{
    /// <summary>
    /// The extension's own version as it reported it, such as <c>1.0.3</c>, which Settings shows; empty when the extension sent none,
    /// as an extension older than <c>ExtensionVersions.FirstReporting</c> does; null through a relay that forwards no
    /// version, as one older than this owner or one whose owner does not decide <see cref="BrowserFeatures.Version"/>, so nothing is known.
    /// </summary>
    public string? ExtensionVersion { get; init; }

    /// <summary>The vault this connection attached to.</summary>
    public string Vault { get; init; } = string.Empty;

    /// <summary>The session this connection attached to.</summary>
    public string Session { get; init; } = string.Empty;

    /// <summary>A description with the key left out.</summary>
    /// <returns>The pairing, vault and session.</returns>
    public override string ToString() => $"BrowserCheckRequest {{ Pairing = {Pairing}, ExtensionVersion = {ExtensionVersion}, Vault = {Vault}, Session = {Session} }}";
}

/// <summary>
/// Asks the vault's owner for the names of a page's logins in every open vault, under the one pairing the relay checked: never a
/// password, which only a <see cref="BrowserReleaseRequest"/> for one picked login can release.
/// </summary>
/// <param name="Pairing">The pairing's id.</param>
/// <param name="IdentificationKey">The pairing's identification key, in base64.</param>
/// <param name="Url">The address of the page the logins are for, as the browser reports it to the extension: the tab's, or a frame's own.</param>
public sealed record BrowserListRequest(string Pairing, string IdentificationKey, string Url)
{
    /// <summary>The URL the page's form posts to, as the extension reports it, or null when it named none.</summary>
    public string? SubmitUrl { get; init; }

    /// <summary>The tab's URL as the browser reports it, when <see cref="Url"/> is a frame's of another origin; otherwise null.</summary>
    public string? TopUrl { get; init; }

    /// <summary>
    /// Whether keypaste may ask the person to trust a sign-in frame of another site it neither knows nor was told to trust; false
    /// when the extension's fill shortcut reached into the frame, which the person never pointed at, so such a frame is refused.
    /// </summary>
    public bool AsksTrust { get; init; } = true;

    /// <summary>The vault this connection attached to.</summary>
    public string Vault { get; init; } = string.Empty;

    /// <summary>The session this connection attached to.</summary>
    public string Session { get; init; } = string.Empty;

    /// <summary>A description with the key left out.</summary>
    /// <returns>The pairing and the page.</returns>
    public override string ToString() => $"BrowserListRequest {{ Pairing = {Pairing}, Url = {Url}, SubmitUrl = {SubmitUrl}, TopUrl = {TopUrl}, AsksTrust = {AsksTrust} }}";
}

/// <summary>One login a page's list shows: its names, and nothing that fills.</summary>
/// <param name="Uuid">The item's UUID, which a pick names.</param>
/// <param name="Title">Its title, sanitized.</param>
/// <param name="Username">Its username as stored, sanitized, or empty.</param>
public sealed record BrowserLoginName(string Uuid, string Title, string Username)
{
    /// <summary>The vault holding it, named while several vaults are open; otherwise empty.</summary>
    public string Vault { get; init; } = string.Empty;

    /// <summary>Whether it may have a one-time code, of which nothing else is said; false is certain from an owner that decides <see cref="BrowserFeatures.Codes"/>.</summary>
    public bool HasCode { get; init; }
}

/// <summary>The owner's answer to a list: the matching logins' names in every unlocked vault, and the open vaults that are locked.</summary>
/// <param name="Outcome">What became of the request.</param>
/// <param name="Reason">keypaste's own words for a refusal, or empty.</param>
public sealed record BrowserListReply(BrowserOutcome Outcome, string Reason)
{
    /// <summary>The page's site, which the list names, or empty when its URL gets no logins.</summary>
    public string Site { get; init; } = string.Empty;

    /// <summary>The matching logins, each vault's in its order; none unless <see cref="Outcome"/> is <see cref="BrowserOutcome.Done"/>.</summary>
    public IReadOnlyList<BrowserLoginName> Names { get; init; } = [];

    /// <summary>The names of the vaults open here and locked, whose logins are not listed.</summary>
    public IReadOnlyList<string> LockedVaults { get; init; } = [];

    /// <summary>What the list warns of before a pick, such as the page's connection not being secure, in words it shows, or empty.</summary>
    public string Warning { get; init; } = string.Empty;
}

/// <summary>Which of a login's parts a page shows, and so which leave keypaste for it.</summary>
public enum BrowserFill
{
    /// <summary>The username and the password, as every fill was before an extension said which a page shows.</summary>
    Both = 0,

    /// <summary>The username alone: the page shows no password field.</summary>
    Username = 1,

    /// <summary>The password alone: the page shows no username field.</summary>
    Password = 2,
}

/// <summary>What the vault's owner tells a browser's attachment it decides beyond what keypaste 1.0.0 did, so a relay forwards only those.</summary>
public static class BrowserFeatures
{
    /// <summary>A fill names the parts the page shows (<see cref="BrowserReleaseRequest.Fill"/>).</summary>
    public const string Fill = "fill";

    /// <summary>A login's or a one-time code's fill may continue the last one (<see cref="BrowserReleaseRequest.Continued"/>, <see cref="BrowserCodeRequest.Continued"/>).</summary>
    public const string Continued = "continued";

    /// <summary>A list, a login's fill or a one-time code's may be for a frame of another origin than its tab (<see cref="BrowserListRequest.TopUrl"/>).</summary>
    public const string Frames = "frames";

    /// <summary>
    /// A pairing's check names the extension's version, and its answer may ask the extension to check its store for an update
    /// (<see cref="BrowserCheckRequest.ExtensionVersion"/>, <see cref="BrowserReply.CheckForUpdate"/>).
    /// </summary>
    public const string Version = "version";

    /// <summary>
    /// A request for a new password may say what the person chose, whose answer is held in memory until a second one says it is used
    /// (<see cref="BrowserGenerateRequest.Settings"/>, <see cref="BrowserGenerateRequest.Used"/>).
    /// </summary>
    public const string Generator = "generator";

    /// <summary>
    /// A new login may be saved with no answer of the person's (<see cref="BrowserWrite.Automatic"/>), and a page may ask keypaste to
    /// show one of its logins (<see cref="BrowserShow.Login"/>).
    /// </summary>
    public const string Saves = "saves";

    /// <summary>A new login may come with the email its form held beside the username (<see cref="BrowserSaveRequest.Email"/>).</summary>
    public const string Email = "email";

    /// <summary>A list says which logins have a one-time code (<see cref="BrowserLoginName.HasCode"/>).</summary>
    public const string Codes = "codes";

    /// <summary>The extension may ask whether any login of a page has a one-time code (<see cref="BrowserHasCodeRequest"/>).</summary>
    public const string HasCode = "has-code";

    /// <summary>
    /// A pairing's check names the list of sites where keypaste never offers to save, and the extension may read it and add to it
    /// (<see cref="BrowserReply.NeverSites"/>, <see cref="BrowserNeverSitesRequest"/>).
    /// </summary>
    public const string NeverSites = "never-sites";

    /// <summary>A pick's fill may say that the page's name box asks only for an email (<see cref="BrowserReleaseRequest.EmailOnly"/>).</summary>
    public const string FillEmail = "fill-email";

    /// <summary>Every feature this owner decides.</summary>
    public static IReadOnlyList<string> All { get; } = [Fill, Continued, Frames, Version, Generator, Saves, Email, Codes, HasCode, NeverSites, FillEmail];
}

/// <summary>Asks the vault's owner to fill the one login the person picked in a page's list, under the one pairing the relay checked.</summary>
/// <param name="Pairing">The pairing's id.</param>
/// <param name="IdentificationKey">The pairing's identification key, in base64.</param>
/// <param name="Url">The address of the page the login is for, as the browser reports it to the extension: the tab's, or a frame's own.</param>
/// <param name="Uuid">The picked item's UUID, or for a continued fill the item of the fill it continues.</param>
public sealed record BrowserReleaseRequest(string Pairing, string IdentificationKey, string Url, string Uuid)
{
    /// <summary>The URL the page's form posts to, as the extension reports it, or null when it named none.</summary>
    public string? SubmitUrl { get; init; }

    /// <summary>The tab's URL as the browser reports it, when <see cref="Url"/> is a frame's of another origin; otherwise null.</summary>
    public string? TopUrl { get; init; }

    /// <summary>Which of the login's parts the page shows, so only those leave keypaste.</summary>
    public BrowserFill Fill { get; init; }

    /// <summary>Whether this fill continues the last one, as the extension kept it for its tab, with no list and no pick of its own.</summary>
    public bool Continued { get; init; }

    /// <summary>Whether the page's name box asks only for an email, so the login's saved email may go there in its username's place; only with a pick (<see cref="MayBeEmailOnly"/>).</summary>
    public bool EmailOnly { get; init; }

    /// <summary>The vault this connection attached to.</summary>
    public string Vault { get; init; } = string.Empty;

    /// <summary>The session this connection attached to.</summary>
    public string Session { get; init; } = string.Empty;

    /// <summary>Whether a fill may ask for an email: the person's own pick, on a page that shows a name box.</summary>
    /// <param name="fill">The parts the page shows.</param>
    /// <param name="continued">Whether it continues the last fill, with no pick of its own.</param>
    /// <returns><see langword="true"/> when <see cref="EmailOnly"/> may be asked.</returns>
    public static bool MayBeEmailOnly(BrowserFill fill, bool continued) => !continued && fill != BrowserFill.Password;

    /// <summary>A description with the key left out.</summary>
    /// <returns>The pairing, the page and the item.</returns>
    public override string ToString() =>
        $"BrowserReleaseRequest {{ Pairing = {Pairing}, Url = {Url}, SubmitUrl = {SubmitUrl}, TopUrl = {TopUrl}, Uuid = {Uuid}, Fill = {Fill}, Continued = {Continued}, EmailOnly = {EmailOnly} }}";
}

/// <summary>What a person asked keypaste to show from a page's list.</summary>
public enum BrowserShow
{
    /// <summary>keypaste's window.</summary>
    Open = 0,

    /// <summary>A new login.</summary>
    NewLogin = 1,

    /// <summary>A locked vault's unlock.</summary>
    Unlock = 2,

    /// <summary>One of the page's logins, to edit it or copy from it.</summary>
    Login = 3,
}

/// <summary>Asks the vault's owner to bring keypaste forward for what the person pressed in a page's list; nothing is released.</summary>
/// <param name="What">What they pressed.</param>
public sealed record BrowserShowRequest(BrowserShow What)
{
    /// <summary>The locked vault to unlock, or the vault of the logins the list showed for a new login, as the list named it, or empty.</summary>
    public string VaultName { get; init; } = string.Empty;

    /// <summary>The page a new login is for, or the one the login to show matches, as the browser named it, or empty.</summary>
    public string Url { get; init; } = string.Empty;

    /// <summary>The login to show, or null for anything else.</summary>
    public string? Uuid { get; init; }

    /// <summary>The vault this connection attached to.</summary>
    public string Vault { get; init; } = string.Empty;

    /// <summary>The session this connection attached to.</summary>
    public string Session { get; init; } = string.Empty;
}

/// <summary>Asks the vault's owner to lock now, as <c>keypaste lock</c> does, for the browser attached on this connection.</summary>
public sealed record BrowserLockRequest
{
    /// <summary>The vault this connection attached to.</summary>
    public string Vault { get; init; } = string.Empty;

    /// <summary>The session this connection attached to.</summary>
    public string Session { get; init; } = string.Empty;
}

/// <summary>The owner's answer to a browser's pairing, pairing check, lock or show.</summary>
/// <param name="Outcome">What became of the request.</param>
/// <param name="Reason">keypaste's own words for a refusal, or empty.</param>
public sealed record BrowserReply(BrowserOutcome Outcome, string Reason)
{
    /// <summary>The pairing a pairing or a check answered for, or null.</summary>
    public string? Pairing { get; init; }

    /// <summary>Whether a check's answer asks the extension to check its browser's store for an update, as it is older than this owner expects.</summary>
    public bool CheckForUpdate { get; init; }

    /// <summary>The fingerprint of the sites where keypaste never offers to save in a check's answer, or null when the list can't be read.</summary>
    public string? NeverSites { get; init; }
}

/// <summary>
/// Asks the vault's owner for the sites where keypaste never offers to save, first adding the one the person chose when it names one.
/// Nothing a browser sends removes a site; only the person does, in keypaste.
/// </summary>
/// <param name="Pairing">The pairing's id.</param>
/// <param name="IdentificationKey">The pairing's identification key, in base64.</param>
public sealed record BrowserNeverSitesRequest(string Pairing, string IdentificationKey)
{
    /// <summary>The site to add, or null to read alone.</summary>
    public NeverSiteChoice? Add { get; init; }

    /// <summary>The vault this connection attached to.</summary>
    public string Vault { get; init; } = string.Empty;

    /// <summary>The session this connection attached to.</summary>
    public string Session { get; init; } = string.Empty;

    /// <summary>A description with the key and the site left out.</summary>
    /// <returns>The pairing, and whether a site is added.</returns>
    public override string ToString() => $"BrowserNeverSitesRequest {{ Pairing = {Pairing}, Adds = {Add is not null} }}";
}

/// <summary>A site the person chose Never for in the extension's bar.</summary>
/// <param name="Address">The scheme and host of the page the bar was on, as the browser reports the tab's.</param>
/// <param name="Added">When the person chose it.</param>
public sealed record NeverSiteChoice(string Address, DateTimeOffset Added)
{
    /// <summary>The latest time a message can carry, in milliseconds since 1970.</summary>
    public const long LatestMilliseconds = 253402300799999;

    /// <summary>A description with the site left out.</summary>
    /// <returns>The choice's type alone.</returns>
    public override string ToString() => nameof(NeverSiteChoice);
}

/// <summary>The owner's answer with the sites where keypaste never offers to save, or why it has none to give.</summary>
/// <param name="Outcome">What became of the request; done only when a site it named is listed.</param>
/// <param name="Reason">keypaste's own words for a refusal, naming no site, or empty.</param>
public sealed record BrowserNeverSitesReply(BrowserOutcome Outcome, string Reason)
{
    /// <summary>The list's fingerprint, as a check's answer names it, or empty unless done.</summary>
    public string Fingerprint { get; init; } = string.Empty;

    /// <summary>The sites, the last added first; none unless done.</summary>
    public IReadOnlyList<string> Sites { get; init; } = [];

    /// <summary>A description with the sites left out.</summary>
    /// <returns>The outcome and how many sites.</returns>
    public override string ToString() => $"BrowserNeverSitesReply {{ Outcome = {Outcome}, Count = {Sites.Count} }}";
}

/// <summary>One login released to a browser: of an item's username and password those the page shows, with its email in the username's place where the page asks only for one, its title and its UUID, and nothing else of it.</summary>
/// <param name="Login">The item's username, or its email in that one's place, or empty when the page shows no username field.</param>
/// <param name="Password">The item's password, or empty when the page shows no password field.</param>
/// <param name="Name">The item's title.</param>
/// <param name="Uuid">The item's UUID, as KeePassXC writes one.</param>
/// <remarks>A record prints every member, so the password and username are left out of its description.</remarks>
public sealed record BrowserLogin(string Login, string Password, string Name, string Uuid)
{
    /// <summary>A description with the username and password left out.</summary>
    /// <returns>The item's UUID.</returns>
    public override string ToString() => $"BrowserLogin {{ Uuid = {Uuid} }}";
}

/// <summary>The owner's answer to a browser's release: the one login released, or why none was.</summary>
/// <param name="Outcome">What became of the request.</param>
/// <param name="Reason">keypaste's own words for a refusal, or empty.</param>
public sealed record BrowserFillReply(BrowserOutcome Outcome, string Reason)
{
    /// <summary>The login released, at most one; none unless <see cref="Outcome"/> is <see cref="BrowserOutcome.Done"/>.</summary>
    public IReadOnlyList<BrowserLogin> Logins { get; init; } = [];

    /// <summary>The registrable domain on whose pages the next click on keypaste's key icon or fill shortcut may continue this fill, or empty when nothing is left to.</summary>
    public string ContinueSite { get; init; } = string.Empty;

    /// <summary>How many seconds it may, or 0 when nothing continues.</summary>
    public int ContinueSeconds { get; init; }

    /// <summary>What the login leaves through; the listener starts it as it writes this reply, and sends no login without one.</summary>
    internal IRelease? Release { get; init; }

    /// <summary>A description with the logins left out.</summary>
    /// <returns>The outcome and how many logins it carries.</returns>
    public override string ToString() => $"BrowserFillReply {{ Outcome = {Outcome}, Logins = {Logins.Count} }}";
}

/// <summary>
/// Asks the vault's owner for a new password at the person's click in a page's password field, under the one pairing the relay
/// checked, preset by the rules the page states and those the bundled library records for its site.
/// </summary>
/// <param name="Pairing">The pairing's id.</param>
/// <param name="IdentificationKey">The pairing's identification key, in base64.</param>
/// <param name="Url">The tab's URL as the browser reports it to the extension.</param>
public sealed record BrowserGenerateRequest(string Pairing, string IdentificationKey, string Url)
{
    /// <summary>The field's <c>passwordrules</c> attribute as the page wrote it, or empty.</summary>
    public string PasswordRules { get; init; } = string.Empty;

    /// <summary>The field's <c>minlength</c>, or null when it states none.</summary>
    public int? MinLength { get; init; }

    /// <summary>The field's <c>maxlength</c>, or null when it states none.</summary>
    public int? MaxLength { get; init; }

    /// <summary>The field's <c>pattern</c> as the page wrote it, or empty.</summary>
    public string Pattern { get; init; } = string.Empty;

    /// <summary>What the person chose in the browser's popup, as <see cref="BrowserGeneratorSettings"/> reads it, or null for a password kept at once.</summary>
    public string? Settings { get; init; }

    /// <summary>The id of a password this owner holds that the person applied or copied, which is then kept in the generator history; null asks for a new one.</summary>
    public string? Used { get; init; }

    /// <summary>The vault this connection attached to.</summary>
    public string Vault { get; init; } = string.Empty;

    /// <summary>The session this connection attached to.</summary>
    public string Session { get; init; } = string.Empty;

    /// <summary>A description with the key left out.</summary>
    /// <returns>The pairing and the page.</returns>
    public override string ToString() => $"BrowserGenerateRequest {{ Pairing = {Pairing}, Url = {Url} }}";
}

/// <summary>The owner's answer to a request for a new password: the password and the generator history's id for it, or why none.</summary>
/// <param name="Outcome">What became of the request.</param>
/// <param name="Reason">keypaste's own words for a refusal, or empty.</param>
public sealed record BrowserGenerateReply(BrowserOutcome Outcome, string Reason)
{
    /// <summary>The password, kept in the generator history before it left, or held in memory until used when settings came with the request; empty for one reported used and unless <see cref="Outcome"/> is <see cref="BrowserOutcome.Done"/>.</summary>
    public string Password { get; init; } = string.Empty;

    /// <summary>The generator history's id for it, which a later draft names instead of sending the password back; for one held in memory, the id that says it is used.</summary>
    public string Generated { get; init; } = string.Empty;

    /// <summary>The estimate of a held password's strength in bits, as the app's generator rates it, or null.</summary>
    public uint? Bits { get; init; }

    /// <summary>What the site takes, for a held password, as <see cref="PagePasswordRules"/> says it; null when it states nothing.</summary>
    public string? Limits { get; init; }

    /// <summary>What a password kept in the generator history leaves through; null for one held in memory until used, which no line records yet.</summary>
    internal IRelease? Release { get; init; }

    /// <summary>A description with the password left out.</summary>
    /// <returns>The outcome and the history's id.</returns>
    public override string ToString() => $"BrowserGenerateReply {{ Outcome = {Outcome}, Generated = {Generated} }}";
}

/// <summary>What the person answered, in keypaste's bar in the page or in keypaste's own window, to a login the page's form held.</summary>
public enum BrowserWrite
{
    /// <summary>Save: a new login for the tab's site, or the site's draft made a login.</summary>
    Save = 0,

    /// <summary>Update: the one login matching the page gets the form's password.</summary>
    Update = 1,

    /// <summary>Choose in keypaste: several logins match, so keypaste's own window asks which, or a new one.</summary>
    Choose = 2,

    /// <summary>A generated password was filled on a sign-up page: keep it as a draft login until the person saves or cancels.</summary>
    Draft = 3,

    /// <summary>Cancel: the draft this pairing made on the site is removed.</summary>
    Discard = 4,

    /// <summary>Undo: the last save or update this pairing made on the site is taken back.</summary>
    Undo = 5,

    /// <summary>A new login saved with no answer: the page showed that it worked. Never one that would stand beside a login of that username.</summary>
    Automatic = 6,
}

/// <summary>Asks the vault's owner to write a login a page's form held, as the person answered, under the one pairing the relay checked.</summary>
/// <param name="Pairing">The pairing's id.</param>
/// <param name="IdentificationKey">The pairing's identification key, in base64.</param>
/// <param name="Url">The tab's URL as the browser reports it to the extension, which alone names the site.</param>
/// <param name="Write">What the person answered.</param>
/// <remarks>A record prints every member, so the username, email and password are left out of its description.</remarks>
public sealed record BrowserSaveRequest(string Pairing, string IdentificationKey, string Url, BrowserWrite Write)
{
    /// <summary>The longest <see cref="Email"/> carried.</summary>
    public const int LongestEmail = 320;

    /// <summary>The URL the page's form posts to, as the extension reports it, or null when it named none.</summary>
    public string? SubmitUrl { get; init; }

    /// <summary>The form's username, or empty.</summary>
    public string Username { get; init; } = string.Empty;

    /// <summary>The email a new login's form held beside its username, or null; only with an answer that may save a new login (<see cref="MayCarryEmail"/>).</summary>
    public string? Email { get; init; }

    /// <summary>The form's password, empty for a draft, a discard and an undo.</summary>
    public string Password { get; init; } = string.Empty;

    /// <summary>The login an update names, as the page's list named it, or empty.</summary>
    public string Uuid { get; init; } = string.Empty;

    /// <summary>The folder a new login goes in, as the vault names it, or empty for No folder.</summary>
    public string Folder { get; init; } = string.Empty;

    /// <summary>The generator history's id of the password a draft holds, as a generate answered it, or empty.</summary>
    public string Generated { get; init; } = string.Empty;

    /// <summary>The vault this connection attached to.</summary>
    public string Vault { get; init; } = string.Empty;

    /// <summary>The session this connection attached to.</summary>
    public string Session { get; init; } = string.Empty;

    /// <summary>Whether an answer may save a new login, and so carry its email.</summary>
    /// <param name="write">The answer.</param>
    /// <returns><see langword="true"/> for a save, one saved by itself, and a choice in keypaste's window.</returns>
    public static bool MayCarryEmail(BrowserWrite write) => write is BrowserWrite.Save or BrowserWrite.Automatic or BrowserWrite.Choose;

    /// <summary>A description with the key, the username, the email and the password left out.</summary>
    /// <returns>The pairing, the page, the answer and the item.</returns>
    public override string ToString() => $"BrowserSaveRequest {{ Pairing = {Pairing}, Url = {Url}, Write = {Write}, Uuid = {Uuid} }}";
}

/// <summary>What a browser's write came to.</summary>
public enum BrowserWritten
{
    /// <summary>Nothing was written.</summary>
    None = 0,

    /// <summary>A new login was saved, or a draft made one.</summary>
    Saved = 1,

    /// <summary>A login's password was updated, the old one kept where the history limits allow.</summary>
    Updated = 2,

    /// <summary>A draft login was kept.</summary>
    Drafted = 3,

    /// <summary>A draft login was removed.</summary>
    Discarded = 4,

    /// <summary>The last save or update was taken back.</summary>
    Undone = 5,
}

/// <summary>The owner's answer to a browser's write: what was written, and to which login.</summary>
/// <param name="Outcome">What became of the request.</param>
/// <param name="Reason">keypaste's own words for a refusal, or empty.</param>
public sealed record BrowserSaveReply(BrowserOutcome Outcome, string Reason)
{
    /// <summary>The refusal of a username or password that is a reference, or holds a placeholder or a command. The relay passes on only this and <see cref="NotStorable"/> in keypaste's words.</summary>
    public const string NotPlainText = "keypaste doesn't save this username or password from a page, because it could be read as a link to another value or as a command. If you typed it yourself, add it in keypaste.";

    /// <summary>The refusal of a username or password holding a character the vault's format can't keep.</summary>
    public const string NotStorable = "keypaste can't save this username or password, because it holds a character keypaste can't store. Choose one without that character on the site, then save it again.";

    /// <summary>The refusal of an email that isn't an address.</summary>
    internal const string NotAnEmail = "the email sent with the login isn't an email address";

    /// <summary>What was written.</summary>
    public BrowserWritten Written { get; init; }

    /// <summary>The login written, which an undo names, or empty.</summary>
    public string Uuid { get; init; } = string.Empty;
}

/// <summary>
/// Asks the vault's owner whether any login of a page may have a one-time code, with no click of the person's, so the extension draws
/// no icon in a code field where keypaste has none (THREATS.md T-59).
/// </summary>
/// <param name="Pairing">The pairing's id.</param>
/// <param name="IdentificationKey">The pairing's identification key, in base64.</param>
/// <param name="Url">The tab's address, as the browser reports it to the extension.</param>
public sealed record BrowserHasCodeRequest(string Pairing, string IdentificationKey, string Url)
{
    /// <summary>The vault this connection attached to.</summary>
    public string Vault { get; init; } = string.Empty;

    /// <summary>The session this connection attached to.</summary>
    public string Session { get; init; } = string.Empty;

    /// <summary>A description with the key left out.</summary>
    /// <returns>The pairing and the page.</returns>
    public override string ToString() => $"BrowserHasCodeRequest {{ Pairing = {Pairing}, Url = {Url} }}";
}

/// <summary>The owner's answer to whether a page's logins have a one-time code, and nothing of any login.</summary>
/// <param name="Outcome">What became of the request.</param>
/// <param name="Reason">keypaste's own words for a refusal, or empty.</param>
public sealed record BrowserHasCodeReply(BrowserOutcome Outcome, string Reason)
{
    /// <summary>
    /// Whether one may have a code; false is certain, for every open vault. Null when keypaste can't say, as while a vault is locked
    /// or the pairing has asked too often, which the answer never tells apart.
    /// </summary>
    public bool? HasCode { get; init; }
}

/// <summary>Asks the vault's owner to fill the one-time code of the login the person picked in a page's list, or of the login the last fill in the tab filled.</summary>
/// <param name="Pairing">The pairing's id.</param>
/// <param name="IdentificationKey">The pairing's identification key, in base64.</param>
/// <param name="Url">The address of the page the code is for, as the browser reports it to the extension: the tab's, or a frame's own.</param>
/// <param name="Uuid">The picked item's UUID, or for a continued fill the item of the fill it continues.</param>
public sealed record BrowserCodeRequest(string Pairing, string IdentificationKey, string Url, string Uuid)
{
    /// <summary>The URL the page's form posts to, as the extension reports it, or null when it named none.</summary>
    public string? SubmitUrl { get; init; }

    /// <summary>The tab's URL as the browser reports it, when <see cref="Url"/> is a frame's of another origin; otherwise null.</summary>
    public string? TopUrl { get; init; }

    /// <summary>Whether this fill continues the last one, as the extension kept it for its tab, with no list and no pick of its own.</summary>
    public bool Continued { get; init; }

    /// <summary>The vault this connection attached to.</summary>
    public string Vault { get; init; } = string.Empty;

    /// <summary>The session this connection attached to.</summary>
    public string Session { get; init; } = string.Empty;

    /// <summary>A description with the key left out.</summary>
    /// <returns>The pairing, the page and the item.</returns>
    public override string ToString() => $"BrowserCodeRequest {{ Pairing = {Pairing}, Url = {Url}, TopUrl = {TopUrl}, Uuid = {Uuid}, Continued = {Continued} }}";
}

/// <summary>The owner's answer to a code fill: the picked login's current one-time code and nothing else of it, or why none.</summary>
/// <param name="Outcome">What became of the request.</param>
/// <param name="Reason">keypaste's own words for a refusal, or empty.</param>
public sealed record BrowserCodeReply(BrowserOutcome Outcome, string Reason)
{
    /// <summary>The code; empty unless <see cref="Outcome"/> is <see cref="BrowserOutcome.Done"/>.</summary>
    public string Code { get; init; } = string.Empty;

    /// <summary>The registrable domain on whose pages the next click on keypaste's key icon or fill shortcut may continue this fill, or empty when nothing is left to.</summary>
    public string ContinueSite { get; init; } = string.Empty;

    /// <summary>How many seconds it may, or 0 when nothing continues.</summary>
    public int ContinueSeconds { get; init; }

    /// <summary>What the code leaves through; the listener starts it as it writes this reply, and sends no code without one.</summary>
    internal IRelease? Release { get; init; }

    /// <summary>A description with the code left out.</summary>
    /// <returns>The outcome.</returns>
    public override string ToString() => $"BrowserCodeReply {{ Outcome = {Outcome} }}";
}
