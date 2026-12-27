extern alias KeePass;

using KeePass::KeePassLib;

using Keypaste.Core.Web;

namespace Keypaste.Core.Internal;

internal sealed partial class KeePassInterop
{
    /// <summary>KeePassXC's custom data keeping an entry, or a group's entries, from its browser extension.</summary>
    private const string _browserHideEntry = "BrowserHideEntry";

    /// <summary>KeePassXC's custom data offering an entry, or a group's entries, only to HTTP authentication.</summary>
    private const string _browserOnlyHttpAuthentication = "BrowserOnlyHttpAuth";

    /// <summary>KeePassXC's group custom data offering its entries to one browser connection alone.</summary>
    private const string _browserRestrictKey = "BrowserRestrictKey";

    /// <summary>KeePassXC's entry custom data holding the hosts its access dialog allowed and denied.</summary>
    private const string _keePassXcBrowserSettings = "KeePassXC-Browser Settings";

    /// <summary>keypaste's custom data listing an entry on any page of its registrable domain, which KeePassXC keeps and ignores.</summary>
    private const string _anyPageOnDomain = "keypaste.browser-any-page";

    /// <summary>keypaste's custom data marking a draft login a browser's sign-up kept, which KeePassXC keeps and ignores.</summary>
    private const string _browserDraft = "keypaste.browser-draft";

    /// <summary>Strongbox's entry custom data keeping an entry out of its AutoFill suggestions, set when it reads as true.</summary>
    private const string _strongboxNoAutoFill = "KPEX_DoNotSuggestForAutoFill";

    /// <summary>Every live entry outside keypaste's own groups that a page's request for logins may match, with no password, by the traversal <see cref="Collect"/> uses.</summary>
    internal IReadOnlyList<Browser.BrowserItem> ReadBrowserItems()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        List<Browser.BrowserItem> items = [];
        CollectBrowserItems(_database.RootGroup, string.Empty, items, Bin(), BrowserGroupSettings.Of(_database.RootGroup, BrowserGroupSettings.Unset));
        return items;
    }

    private static void CollectBrowserItems(PwGroup group, string groupPath, List<Browser.BrowserItem> items, PwGroup? bin, BrowserGroupSettings settings)
    {
        if (ReservedGroups.IsReserved(groupPath))
        {
            return;
        }

        foreach (PwEntry entry in group.Entries)
        {
            var narrowing = Browser.BrowserNarrowing.None;

            // Stricter than KeePassXC 2.7, which lets a group's false override the entry's own true: either one hides it here.
            if (settings.Hide == true || entry.CustomData.Get(_browserHideEntry) == "true")
            {
                narrowing |= Browser.BrowserNarrowing.Hidden;
            }

            // Strongbox reads the value as KeePass's XML reads a boolean: true in any case, or 1.
            if (entry.CustomData.Get(_strongboxNoAutoFill) is { } noAutoFill
                && (noAutoFill.Equals("true", StringComparison.OrdinalIgnoreCase) || noAutoFill == "1"))
            {
                narrowing |= Browser.BrowserNarrowing.NotSuggestedByStrongbox;
            }

            if (settings.OnlyHttpAuthentication == true || entry.CustomData.Get(_browserOnlyHttpAuthentication) == "true")
            {
                narrowing |= Browser.BrowserNarrowing.OnlyHttpAuthentication;
            }

            if (settings.RestrictKey is { Length: > 0 })
            {
                narrowing |= Browser.BrowserNarrowing.RestrictedToKey;
            }

            var read = Read(entry, groupPath);

            items.Add(new Browser.BrowserItem(
                new EntryName(groupPath, read.Title) { Uuid = read.Uuid },
                read.Username,
                read.Url,
                read.Expires)
            {
                Addresses =
                [
                    .. entry.Strings
                        .Where(field => Browser.LoginLookup.IsMoreAddressField(field.Key))
                        .Select(field => new KeyValuePair<string, string>(field.Key, field.Value.ReadString())),
                ],
                Emails = [.. entry.Strings.Where(field => IsEmailField(field.Key)).Select(field => field.Value.ReadString())],
                Narrowing = narrowing,
                DeniedHosts = DeniedHostsOf(entry.CustomData.Get(_keePassXcBrowserSettings)),
                AnyPageOnDomain = entry.CustomData.Get(_anyPageOnDomain) == "true",
                MayHoldCode = MayHoldTotp(entry) || StoredLayout(entry).Exists(field => field.Type == FieldType.OneTimeCode && entry.Strings.Get(field.Name) is { IsEmpty: false }),
                IsDraft = entry.CustomData.Get(_browserDraft) == "true",
            });
        }

        foreach (PwGroup child in group.Groups)
        {
            if (!ReferenceEquals(child, bin))
            {
                CollectBrowserItems(child, ChildPath(groupPath, child.Name), items, bin, BrowserGroupSettings.Of(child, settings));
            }
        }
    }

    /// <summary>
    /// Adds a login a browser's page held, or a draft of one, to a group the vault has, under the title asked or, when an item
    /// there has it, the first of <c>title (2)</c>, <c>title (3)</c> and on that none has; no history item.
    /// </summary>
    /// <param name="entry">Its group, title, username, password and website, as a login.</param>
    /// <param name="draft">Whether it is a draft a sign-up kept.</param>
    /// <param name="email">The email kept in its Email field, or null for none.</param>
    /// <returns>The new entry's title and UUID, as hex.</returns>
    /// <exception cref="VaultException">The group is missing. Nothing is changed.</exception>
    internal (string Title, string Uuid) AddBrowserLogin(VaultEntry entry, bool draft, string? email)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        var destination = LocateGroup(entry.GroupPath)?.Group
            ?? throw new VaultException($"There is no folder '{entry.GroupPath}'. Choose one the vault has.");

        var existing = Projected(null, null, null, null);
        var title = entry.Title;

        for (var count = 2; RefuseCollision([.. existing, (entry.GroupPath, title, true)]) is not null; count++)
        {
            title = string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{entry.Title} ({count})");
        }

        PwEntry pwEntry = NewEntry();
        SetField(pwEntry, PwDefs.TitleField, title);
        SetField(pwEntry, PwDefs.UserNameField, entry.Username);
        SetField(pwEntry, PwDefs.PasswordField, entry.Password);
        SetField(pwEntry, PwDefs.UrlField, entry.Url);
        KeepKind(pwEntry, ItemKind.Login);

        if (draft)
        {
            pwEntry.CustomData.Set(_browserDraft, "true");
        }

        if (email is not null)
        {
            ApplyWrites(pwEntry, [EmailField(email)], ownRevision: false);
        }

        RefuseUnstorable(pwEntry);
        destination.AddEntry(pwEntry, true);
        return (title, pwEntry.Uuid.ToHexString());
    }

    /// <summary>Adds an Email field to an entry that has none, stamped as an edit but with no history revision, so it goes back with the write before it.</summary>
    /// <returns>Whether it was added; never when the entry has a field of that name in any case, whose value is left alone.</returns>
    /// <exception cref="VaultException">More than one entry answers to that name.</exception>
    internal bool AddEmailToLastEdit(EntryName name, string email)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        if (Locate(name) is not { } found || found.Entry.Strings.Any(field => IsEmailField(field.Key)))
        {
            return false;
        }

        ApplyWrites(found.Entry, [EmailField(email)], ownRevision: false);
        MarkEdited(found.Entry);
        return true;
    }

    /// <summary>What an entry's Email fields hold, less any whose type lets no value leave as stored.</summary>
    private static IReadOnlyList<string> ReleasableEmailsOf(PwEntry entry)
    {
        List<LayoutField> layout = StoredLayout(entry);

        return
        [
            .. entry.Strings
                .Where(field => IsEmailField(field.Key)
                    && !layout.Exists(kept => string.Equals(kept.Name, field.Key, StringComparison.Ordinal) && kept.Type is { } type && FieldTypes.Of(type).Release != ReleaseForm.Value))
                .Select(field => field.Value.ReadString()),
        ];
    }

    private static bool IsEmailField(string name) => string.Equals(name, KindFieldNames.Email, StringComparison.OrdinalIgnoreCase);

    private static FieldWrite EmailField(string email) => new(KindFieldNames.Email, email, Protect: false, FieldType.Email);

    /// <summary>Whether an entry's switch lists it on any page of its registrable domain.</summary>
    /// <exception cref="VaultException">More than one entry answers to that name.</exception>
    internal bool? ReadAnyPageOnDomain(EntryName name)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        return Locate(name) is { } found ? found.Entry.CustomData.Get(_anyPageOnDomain) == "true" : null;
    }

    /// <summary>Turns an entry's switch listing it on any page of its registrable domain on or off, kept in its history and stamped as an edit.</summary>
    /// <returns>Whether anything changed.</returns>
    /// <exception cref="VaultException">More than one entry answers to that name.</exception>
    internal bool WriteAnyPageOnDomain(EntryName name, bool on) => WriteFlag(name, _anyPageOnDomain, on, keepRevision: true);

    /// <summary>Marks an entry as a browser's draft login, or no longer one, stamped as an edit.</summary>
    /// <param name="name">The entry.</param>
    /// <param name="on">Whether it is a draft.</param>
    /// <param name="keepRevision">Whether to keep the entry as it was in its history first; false only right after a write to it that kept one.</param>
    /// <returns>Whether anything changed.</returns>
    /// <exception cref="VaultException">More than one entry answers to that name.</exception>
    internal bool WriteBrowserDraft(EntryName name, bool on, bool keepRevision) => WriteFlag(name, _browserDraft, on, keepRevision);

    private bool WriteFlag(EntryName name, string key, bool on, bool keepRevision)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        if (Locate(name) is not { } found || (found.Entry.CustomData.Get(key) == "true") == on)
        {
            return false;
        }

        if (keepRevision)
        {
            KeepRevision(found.Entry);
        }

        if (on)
        {
            found.Entry.CustomData.Set(key, "true");
        }
        else
        {
            found.Entry.CustomData.Remove(key);
        }

        MarkEdited(found.Entry);
        return true;
    }

    /// <summary>The hosts a <c>KeePassXC-Browser Settings</c> value's <c>Deny</c> list names; none when it is absent or not that JSON.</summary>
    private static string[] DeniedHostsOf(string? settings)
    {
        if (string.IsNullOrEmpty(settings))
        {
            return [];
        }

        try
        {
            using var document = System.Text.Json.JsonDocument.Parse(settings);

            return document.RootElement.ValueKind == System.Text.Json.JsonValueKind.Object
                && document.RootElement.TryGetProperty("Deny", out var deny)
                && deny.ValueKind == System.Text.Json.JsonValueKind.Array
                ? [.. deny.EnumerateArray().Where(host => host.ValueKind == System.Text.Json.JsonValueKind.String).Select(host => host.GetString()!.ToLowerInvariant())]
                : [];
        }
        catch (System.Text.Json.JsonException)
        {
            return [];
        }
    }

    /// <summary>A group's KeePassXC browser settings as KeePassXC resolves them: its own where it has one, else its parent's.</summary>
    /// <param name="Hide"><c>BrowserHideEntry</c>: true or false where a group up the tree sets it, null where none does; an entry's own true hides it whatever this says.</param>
    /// <param name="OnlyHttpAuthentication"><c>BrowserOnlyHttpAuth</c>, likewise.</param>
    /// <param name="RestrictKey"><c>BrowserRestrictKey</c>, likewise.</param>
    private readonly record struct BrowserGroupSettings(bool? Hide, bool? OnlyHttpAuthentication, string? RestrictKey)
    {
        internal static BrowserGroupSettings Unset => default;

        internal static BrowserGroupSettings Of(PwGroup group, BrowserGroupSettings parent) => new(
            group.CustomData.Get(_browserHideEntry) is { } hide ? hide == "true" : parent.Hide,
            group.CustomData.Get(_browserOnlyHttpAuthentication) is { } only ? only == "true" : parent.OnlyHttpAuthentication,
            group.CustomData.Get(_browserRestrictKey) ?? parent.RestrictKey);
    }

    private static WebOrigin? OriginOf(string value) => WebOrigin.TryReadItem(value.Trim(), out var origin) ? origin : null;
}
