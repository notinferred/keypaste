using Keypaste.Messages.Requests;

namespace Keypaste.Core.Editing;

/// <summary>
/// Checks and makes a terminal's edit on an open vault: the one place the CLI's saving verbs and the
/// vault's holder decide what an edit does, so the two cannot disagree.
/// </summary>
/// <remarks>
/// Nothing here saves: the caller saves, or the holder saves under its claim. A refusal carries
/// keypaste's words without the verb, and a preview names items, fields, variables and the KeePass
/// placeholders a value plants, never a secret value. A username or website a <c>set</c> writes is shown,
/// old and new, since neither is a secret and the website decides where browser fill offers the login.
/// </remarks>
public static partial class TerminalEdits
{
    private const int _proseLength = 1024;

    /// <summary>What the terminal is told when the edit would no longer make the change the card showed, to the items it showed.</summary>
    internal const string ChangedWhileAsked = "an item is gone, was renamed or was replaced, or the change is no longer the one the card showed; nothing was written";

    /// <summary>The edit with every recipe it carries generated from, so it can be checked and made.</summary>
    /// <param name="edit">The edit.</param>
    /// <returns>The same edit, its secrets now values.</returns>
    /// <exception cref="ArgumentException">A recipe is invalid.</exception>
    public static TerminalEdit Generate(TerminalEdit edit)
    {
        ArgumentNullException.ThrowIfNull(edit);

        return edit switch
        {
            AddItem { Password: { } secret } add => add with { Password = Generate(secret) },
            SetPassword { Password: { } secret } set => set with { Password = Generate(secret) },
            SetDetails { Password: { } secret } details => details with { Password = Generate(secret) },
            EnvSetKey { Value: { } secret } env => env with { Value = Generate(secret) },
            _ => edit,
        };
    }

    /// <summary>This secret with its value generated, when it is a recipe not yet generated from.</summary>
    /// <exception cref="ArgumentException">The recipe is invalid.</exception>
    private static NewSecret Generate(NewSecret secret)
    {
        if (secret.Text is not null)
        {
            return secret;
        }

        using var generated = new SecretBuffer();
        var recipe = secret.Recipe!.Value;
        PasswordGenerator.Append(recipe, generated);
        return NewSecret.Generated(recipe, new string(generated.Value));
    }

    /// <summary>Decides what <paramref name="edit"/> would do to <paramref name="vault"/>, changing nothing.</summary>
    /// <param name="vault">The open vault.</param>
    /// <param name="edit">The edit, validated; its values may still be missing, except an <c>project set</c>'s, which its plan needs.</param>
    /// <param name="scene">This computer's settings and the time.</param>
    /// <returns>A refusal, a preview, or what the vault already holds.</returns>
    /// <exception cref="VaultException">More than one item answers to a path the edit names.</exception>
    public static EditCheck Check(Vault vault, TerminalEdit edit, EditScene scene)
    {
        ArgumentNullException.ThrowIfNull(vault);
        ArgumentNullException.ThrowIfNull(edit);
        ArgumentNullException.ThrowIfNull(scene);

        var check = edit switch
        {
            AddItem add => CheckAdd(vault, add),
            SetPassword set => CheckSet(vault, set),
            SetFields fields => CheckFields(vault, fields),
            SetDetails details => CheckDetails(vault, details),
            RemoveItem remove => CheckRemove(vault, remove),
            RotatePassword rotate => CheckRotate(vault, rotate),
            RemoveField field => CheckRemoveField(vault, field),
            EnvSetKey env => CheckEnvSet(vault, env),
            EnvRemoveKey env => CheckEnvRemove(vault, env),
            EnvPullFile pull => CheckPull(vault, pull),
            TagItem tag => CheckTag(vault, tag, scene),
            AttachFile attach => CheckAttach(vault, attach),
            RemoveAttachment remove => CheckRemoveAttachment(vault, remove),
            AddSharedItem add => CheckAddShared(vault, add),
            RevokeShare revoke => CheckRevokeShare(vault, revoke),
            ForgetExpiredShares => CheckForgetExpired(vault, scene),
            CreateShare create => CheckCreateShare(vault, create, scene),
            _ => throw new ArgumentException($"{edit} is not an edit keypaste makes", nameof(edit)),
        };

        return check.Preview is { } preview
            ? check with { Preview = preview with { Items = [.. preview.Items, .. Named(vault, edit, preview).Select(vault.EntryUuid).OfType<string>()] } }
            : check;
    }

    /// <summary>Whether <paramref name="edit"/> would still make the change a person was shown, to the very items it was shown for.</summary>
    /// <param name="vault">The open vault.</param>
    /// <param name="edit">The edit.</param>
    /// <param name="scene">The scene it was shown under.</param>
    /// <param name="shown">The preview the person allowed.</param>
    /// <returns>False once an item it names is gone, was renamed or moved, or another has its path.</returns>
    internal static bool IsAsShown(Vault vault, TerminalEdit edit, EditScene scene, EditPreview shown)
    {
        try
        {
            return Check(vault, edit, scene).Preview is { } now && shown.Shows(now);
        }
        catch (VaultException)
        {
            // A second item took the path meanwhile.
            return false;
        }
    }

    /// <summary>Makes <paramref name="edit"/> in <paramref name="vault"/>, checking it again first. Does not save.</summary>
    /// <param name="vault">The open vault.</param>
    /// <param name="edit">The edit, with every value present.</param>
    /// <param name="scene">This computer's settings and the time.</param>
    /// <param name="shown">The preview a person allowed, or null when nobody was shown one; a different change now is refused.</param>
    /// <returns>What was changed, or why nothing was.</returns>
    /// <exception cref="VaultException">The vault refused the write, or more than one item answers to a path.</exception>
    public static EditResult Apply(Vault vault, TerminalEdit edit, EditScene scene, EditPreview? shown)
    {
        ArgumentNullException.ThrowIfNull(vault);
        ArgumentNullException.ThrowIfNull(edit);

        if (!edit.IsComplete)
        {
            throw new ArgumentException($"{edit} is missing a value", nameof(edit));
        }

        if (shown is not null && !IsAsShown(vault, edit, scene, shown))
        {
            return Refuse(EditRefusalKind.Conflict, ChangedWhileAsked);
        }

        var check = Check(vault, edit, scene);

        if (check.Refusal is { } refusal)
        {
            return new EditResult { Refusal = refusal };
        }

        if (check.Unchanged is { } unchanged)
        {
            return new EditResult { Done = unchanged };
        }

        var preview = check.Preview!;
        var replaced = ReplacedVersions.Of(vault, Changed(vault, edit, preview));
        var result = edit switch
        {
            AddItem add => ApplyAdd(vault, add, preview),
            SetPassword set => ApplySet(vault, set, preview),
            SetFields fields => ApplyFields(vault, fields),
            SetDetails details => ApplyDetails(vault, details, preview),
            RemoveItem remove => ApplyRemove(vault, remove),
            RotatePassword rotate => ApplyRotate(vault, rotate),
            RemoveField field => ApplyRemoveField(vault, field),
            EnvSetKey env => ApplyEnvSet(vault, env, preview),
            EnvRemoveKey env => ApplyEnvRemove(vault, env, preview),
            EnvPullFile pull => ApplyPull(vault, pull, preview),
            TagItem tag => ApplyTag(vault, tag, preview),
            AttachFile attach => ApplyAttach(vault, attach),
            RemoveAttachment remove => ApplyRemoveAttachment(vault, remove),
            AddSharedItem add => ApplyAddShared(vault, add, preview),
            ForgetExpiredShares => ApplyForgetExpired(vault, scene),
            _ => throw new ArgumentException($"{edit} is not an edit keypaste makes", nameof(edit)),
        };

        if (result.Done is { Outcome: not EditOutcome.Unchanged } && GeneratedPassword(edit) is ({ } item, { } secret))
        {
            KeepGenerated(vault, item, secret);
        }

        result = result with { Replaced = replaced };
        return result with { Done = result.DoneIn(vault) };
    }

    /// <summary>The items an edit changes and speaks of.</summary>
    private static IEnumerable<EntryName> Changed(Vault vault, TerminalEdit edit, EditPreview preview) => edit switch
    {
        SetPassword set => [set.Name],
        SetFields set => [set.Name],
        SetDetails set => [set.Name],
        RotatePassword rotate => [rotate.Name],
        RemoveField remove => [EntryName.Of(vault.Find(remove.Item)!)],
        EnvRemoveKey => [preview.Entry!],
        EnvSetKey or EnvPullFile => preview.Plan!.Keys.Where(key => key.Change != EnvWriteChange.Unchanged).Select(key => key.Entry).Distinct(),
        AttachFile attach => [attach.Name],
        RemoveAttachment remove => [EntryName.Of(vault.Find(remove.Item)!)],
        TagItem => [preview.Entry!],
        _ => [],
    };

    /// <summary>The items already in the vault that a card about the edit shows, which are the only ones it may then write.</summary>
    private static IEnumerable<EntryName> Named(Vault vault, TerminalEdit edit, EditPreview preview) => edit switch
    {
        SetPassword or SetDetails or AttachFile when preview.Creates => [],
        EnvSetKey or EnvPullFile => (preview.Plan?.Keys ?? []).Where(key => !key.CreatesItem).Select(key => key.Entry).Distinct(),
        RemoveItem remove => [EntryName.Of(vault.Find(remove.Item)!)],
        CreateShare => [preview.Entry!],
        _ => Changed(vault, edit, preview),
    };

    /// <summary>The item and its password, when the edit sets a password it generated.</summary>
    private static (EntryName? Item, NewSecret? Secret) GeneratedPassword(TerminalEdit edit) => edit switch
    {
        AddItem { Password: { Recipe: not null } secret } add => (add.Name, secret),
        SetPassword { Password: { Recipe: not null } secret } set => (set.Name, secret),
        SetDetails { Password: { Recipe: not null } secret } details => (details.Name, secret),
        _ => (null, null),
    };

    /// <summary>
    /// Keeps a generated password in the generator history for its item, and the recipe on the item as the settings last used,
    /// in the edit's own unsaved change; the write just made kept the item's revision, so remembering keeps none of its own.
    /// </summary>
    private static void KeepGenerated(Vault vault, EntryName item, NewSecret secret)
    {
        using (var value = new SecretBuffer())
        {
            value.Append(secret.Text!);
            vault.KeepGenerated(value, vault.EntryUuid(item));
        }

        vault.RememberGeneratorSettings(item, secret.Recipe!.Value, keepRevision: false);
    }

    private static EditCheck CheckAdd(Vault vault, AddItem add)
    {
        var path = TerminalEdit.PathOf(add.Name);

        // An entry is its group and its title, so it is looked up by both: a title `b/c` in `a`
        // is not the entry `c` in `a/b`.
        if (vault.Find(add.Name) is not null)
        {
            return Refused(EditRefusalKind.Invalid, $"'{path}' already exists");
        }

        // Throws when the path already names two: a third would deepen a collision `get` already
        // refuses, and nothing keypaste writes gets to make that worse.
        var sharesPath = vault.Find(path) is not null;

        List<string> given = [];
        if (add.Username.Length > 0)
        {
            given.Add("username");
        }

        if (add.Url.Length > 0)
        {
            given.Add("URL");
        }

        if (add.Notes.Length > 0)
        {
            given.Add("notes");
        }

        var alsoSent = given.Count == 0 ? string.Empty : $", and the {Joined(given)} the terminal sent";
        var password = add.Password?.Describe("password") ?? "a password";

        List<string> changes =
        [
            $"Creates {Shown(path)} with {password}{alsoSent}.",
            .. Planting(
                [
                    new("Its new password", add.Password?.Text, "Password"),
                    new("Its new username", add.Username, "UserName"),
                    new("Its new URL", add.Url, "URL"),
                    new("Its new notes", add.Notes, "Notes") { Plural = true },
                ],
                () => []),
        ];

        if (sharesPath)
        {
            changes.Add($"{Shown(path)} then names two items, and keypaste get refuses that path until one is renamed.");
        }

        return Ready(new EditPreview(EditAction.Add, Shown(path), changes) { SharesPath = sharesPath });
    }

    private static EditCheck CheckSet(Vault vault, SetPassword set)
    {
        var path = TerminalEdit.PathOf(set.Name);

        if (!TryPlace(vault, set.Name, out var existing, out var sharesPath, out var refused))
        {
            return refused;
        }

        var password = set.Password?.Describe("password") ?? "a password";

        return Ready(new EditPreview(
            EditAction.Set,
            Shown(path),
            [
                existing is null
                    ? $"Creates {Shown(path)} with {password}."
                    : $"Replaces the password of {Shown(path)} with {password}; {Fate(vault, set.Name, "the old one stays in its history")}.",
                .. Planting([new("Its new password", set.Password?.Text, "Password")], () => Held(vault, set.Name, [])),
                .. SharedPath(path, sharesPath),
            ])
        {
            Creates = existing is null,
            SharesPath = sharesPath,
        });
    }

    private static EditCheck CheckDetails(Vault vault, SetDetails asked)
    {
        var path = TerminalEdit.PathOf(asked.Name);

        if (!TryPlace(vault, asked.Name, out var existing, out var sharesPath, out var refused))
        {
            return refused;
        }

        var set = asked.Settled(isNew: existing is null);

        // Never a new login without a password.
        if (existing is null && set.Password is null)
        {
            return Refused(EditRefusalKind.NotFound, $"no item '{Shown(path)}' yet; creating it needs its password, which --password asks for and --generate makes");
        }

        var password = set.Password?.Describe("password");
        List<string> changes = [];

        if (existing is null)
        {
            List<string> given = [];
            if (set.Username is { } username)
            {
                given.Add($"the username {Detail(username)}");
            }

            if (set.Url is { } url)
            {
                given.Add($"the website {Detail(url)}");
            }

            if (set.Notes is not null)
            {
                given.Add("the notes the terminal sent");
            }

            if (password is not null)
            {
                given.Add(password);
            }

            changes.Add($"Creates {Shown(path)} with {Joined(given)}.");
        }
        else
        {
            if (set.Username is { } username)
            {
                changes.Add($"Changes the username of {Shown(path)} from {Detail(existing.Username)} to {Detail(username)}.");
            }

            // The website decides which pages browser fill offers this login on, so a change to it moves the login.
            if (set.Url is { } url)
            {
                var moves = string.Equals(url, existing.Url, StringComparison.Ordinal)
                    ? string.Empty
                    : url.Length == 0
                        ? "; browser fill then offers its login on no website"
                        : "; browser fill then offers its login on the new website's pages";
                changes.Add($"Changes the website of {Shown(path)} from {Detail(existing.Url)} to {Detail(url)}{moves}.");
            }

            if (set.Notes is not null)
            {
                changes.Add($"Replaces the notes of {Shown(path)} with the notes the terminal sent.");
            }

            if (password is not null)
            {
                changes.Add($"Replaces its password with {password}.");
            }

            if (asked.PasswordIfNew is not null)
            {
                changes.Add("Leaves its password as it is; the one the terminal sent was for a new item.");
            }

            changes.Add(vault.KeepsNextRevision(set.Name) ? "The item's earlier state stays in its history." : HistoryWords.WontKeepSentence);
        }

        changes.AddRange(Planting(
            [
                new("Its new password", set.Password?.Text, "Password"),
                new("Its new username", set.Username, "UserName"),
                new("Its new URL", set.Url, "URL"),
                new("Its new notes", set.Notes, "Notes") { Plural = true },
            ],
            () => Held(vault, set.Name, [])));
        changes.AddRange(SharedPath(path, sharesPath));

        return Ready(new EditPreview(EditAction.SetDetails, Shown(path), changes)
        {
            Creates = existing is null,
            SharesPath = sharesPath,
        });
    }

    /// <summary>
    /// Finds the item a write names, or says it may be created; refuses a path two items answer to, and says when a new
    /// item's path is one another already answers to.
    /// </summary>
    /// <exception cref="VaultException">More than one item answers to the path, which a write would only deepen.</exception>
    private static bool TryPlace(Vault vault, EntryName name, out VaultEntry? existing, out bool sharesPath, out EditCheck refused)
    {
        existing = vault.Find(name);
        sharesPath = vault.Find(TerminalEdit.PathOf(name)) is not null && existing is null;
        refused = new EditCheck();

        if (existing is null && !Vault.IsCreatable(name, out var refusal))
        {
            refused = Refused(EditRefusalKind.Invalid, refusal);
            return false;
        }

        return true;
    }

    /// <summary>The sentence for a new item whose path another already answers to, or none.</summary>
    private static string[] SharedPath(string path, bool sharesPath) =>
        sharesPath ? [$"{Shown(path)} then names two items, and keypaste get refuses that path until one is renamed."] : [];

    private static EditCheck CheckFields(Vault vault, SetFields set)
    {
        var path = TerminalEdit.PathOf(set.Name);

        if (vault.Fields(set.Name) is not { } current)
        {
            return Refused(EditRefusalKind.NotFound, $"no item '{Shown(path)}'; --field writes to an item that already exists");
        }

        if (set.Fields.FirstOrDefault(field => field.Type is not null && !field.TypeGuessed && current.Any(existing => string.Equals(existing.Name, field.Name, StringComparison.Ordinal))) is { } kept)
        {
            return new EditCheck
            {
                Refusal = new EditRefusal(
                    EditRefusalKind.Invalid,
                    $"'{Shown(kept.Name)}' already exists and keeps its type; --type applies only to a new field")
                {
                    Then = ["Nothing was written."],
                },
            };
        }

        foreach (var field in set.Fields)
        {
            var held = current.FirstOrDefault(held => string.Equals(held.Name, field.Name, StringComparison.Ordinal));

            if (field.Value is { } value && (held is null ? field.Type : held.Type) is { } type && CutsLines(type, value))
            {
                var instead = held is null ? "--type note or --type secret keeps them" : "change its type in the app first";
                return Refused(EditRefusalKind.Invalid, $"'{Shown(field.Name)}' is typed {FieldTypes.Word(type)}, which keeps one line, and this value has several; {instead}; nothing was written");
            }
        }

        var added = set.Fields.Where(field => !current.Any(held => held.Name == field.Name)).ToList();
        var names = Joined(set.Fields.Select(field => Shown(field.Name)).ToList());
        List<string> changes =
        [
            $"Sets {names} on {Shown(path)} to values the terminal sent; {Fate(vault, set.Name, "the item's earlier state stays in its history")}.",
            .. Planting(
                [.. set.Fields.Select(field => new Written($"The new value of {Shown(field.Name)}", field.Value, field.Name))],
                () => [.. current, .. added.Select(field => new EntryField(field.Name, IsProtected: FieldWrite.ProtectsNew(field.Type), IsReadOnly: false) { Type = field.Type })]),
            .. added.Where(field => field.Type is not null).Select(field =>
                $"{Shown(field.Name)} is new and typed {FieldTypes.Word(field.Type!.Value)}{(field.TypeGuessed ? ", a guess the app asks you to confirm" : string.Empty)}."),
        ];

        return Ready(new EditPreview(EditAction.SetFields, Shown(path), changes));
    }

    private static EditCheck CheckRemove(Vault vault, RemoveItem remove)
    {
        if (vault.Find(remove.Item) is null)
        {
            var isGroup = vault.ReadGroupPaths(includeReserved: true).Contains(remove.Item, StringComparer.Ordinal);

            return Refused(
                EditRefusalKind.NotFound,
                isGroup ? $"'{remove.Item}' is a group; only items can be removed" : $"no item '{remove.Item}'");
        }

        var recycles = vault.RecyclesDeletedEntries;

        return Ready(new EditPreview(
            EditAction.Remove,
            Shown(remove.Item),
            [recycles
                ? $"Moves {Shown(remove.Item)} to the Trash, where it can be restored."
                : $"Removes {Shown(remove.Item)} for good: this vault has no Trash."])
        {
            Recycles = recycles,
        });
    }

    private static EditCheck CheckRotate(Vault vault, RotatePassword rotate)
    {
        var path = TerminalEdit.PathOf(rotate.Name);

        if (vault.Find(rotate.Name) is null)
        {
            return Refused(EditRefusalKind.NotFound, $"no item named {Shown(path)}");
        }

        return Ready(new EditPreview(
            EditAction.Rotate,
            Shown(path),
            [$"Replaces the password of {Shown(path)} with a generated {rotate.Recipe.Describe("password")}; {Fate(vault, rotate.Name, "the old one stays in its history")}."]));
    }

    private static EditCheck CheckRemoveField(Vault vault, RemoveField remove)
    {
        if (vault.Find(remove.Item) is not { } entry)
        {
            return Refused(EditRefusalKind.NotFound, $"no item '{remove.Item}'");
        }

        var fields = vault.Fields(EntryName.Of(entry)) ?? [];

        if (!fields.Any(field => string.Equals(field.Name, remove.Field, StringComparison.Ordinal)))
        {
            return Refused(EditRefusalKind.NotFound, $"'{Shown(entry.Path)}' has no field '{remove.Field}'");
        }

        return Ready(new EditPreview(
            EditAction.RemoveField,
            Shown(entry.Path),
            [$"Removes the field {Shown(remove.Field)} from {Shown(entry.Path)}; {Fate(vault, EntryName.Of(entry), "its value stays in history")}."]));
    }

    private static EditCheck CheckEnvSet(Vault vault, EnvSetKey set)
    {
        if (!TryEntry(vault, set.Entry, out var entry, out var missing))
        {
            return Refused(EditRefusalKind.NotFound, missing);
        }

        var where = $"{Shown(set.Project)}/{set.Environment}";

        if (set.Value?.Text is not { } value)
        {
            return Ready(new EditPreview(EditAction.EnvSet, where, []));
        }

        var types = set.Type is { } named ? new Dictionary<string, FieldType>(StringComparer.Ordinal) { [set.Key] = named } : null;
        var plan = new EnvStore(vault).Plan(set.Project, set.Environment, [new(set.Key, value)], entry, types);

        if (plan.Refusal is { } refusal)
        {
            return Refused(EditRefusalKind.Invalid, Prose(refusal));
        }

        var written = plan.Keys[0];

        if (ComposedRefusal(vault, set.Key, value, written) is { } composed)
        {
            return Refused(EditRefusalKind.Invalid, composed);
        }

        if (written.Change == EnvWriteChange.Unchanged)
        {
            return new EditCheck
            {
                Unchanged = new EditDone(EditAction.EnvSet, EditOutcome.Unchanged, TerminalEdit.PathOf(written.Entry))
                {
                    Names = [set.Key],
                    Keys = plan.Keys,
                    Entry = written.Entry,
                },
                AlreadySo = [$"{Name(set.Key)} already has this value on {On(written.Entry)}."],
            };
        }

        if ((set.Type ?? written.Type ?? written.HeldType) is { } keeps && CutsLines(keeps, value))
        {
            return Refused(EditRefusalKind.Invalid, $"{Name(set.Key)} is typed {FieldTypes.Word(keeps)}, which keeps one line, and this value has several; --type note or --type secret keeps them; nothing was written");
        }

        var on = On(written.Entry);
        var described = set.Value.Describe("value");
        List<string> changes =
        [
            written.Change == EnvWriteChange.New
                ? $"Adds {Name(set.Key)} to {where} on {on} with {described}."
                : $"Replaces {Name(set.Key)} on {on} with {described}; {Fate(vault, written.Entry, "the old value stays in the item's history")}.",
            .. Planting([new($"The new value of {Name(set.Key)}", value, written.Field)], () => Held(vault, written.Entry, [written.Field])),
        ];

        if (written.Type is { } type)
        {
            changes.Add($"Types {Name(set.Key)} {FieldTypes.Word(type)}{(written.TypeGuessed ? ", guessed from its name and value" : string.Empty)}.");
        }

        if (written.CreatesItem)
        {
            changes.Add($"Creates {on} and tags it {plan.Tag}.");
        }

        return Ready(new EditPreview(EditAction.EnvSet, on, changes) { Entry = written.Entry, Plan = plan });
    }

    /// <summary>Whether a type shown on one line is given a value of several, which the app's own fields don't take either.</summary>
    private static bool CutsLines(FieldType type, string value) => !FieldTypes.TakesLines(type) && FieldTypes.HasLines(value);

    /// <summary>
    /// Why a variable's value that mixes text with another item's field is refused, or null: it would be refused wherever it leaves,
    /// and deciding such a value by every item it draws on is not built yet, so it is refused where it is written, saying what works.
    /// </summary>
    private static string? ComposedRefusal(Vault vault, string key, string value, EnvKeyWrite written)
    {
        if (FieldReferences.IsReference(value) || !KeePassPlaceholders.Holds(value)
            || KeePassPlaceholders.Planted(value, Held(vault, written.Entry, [written.Field]), written.Field).Refused is not { } refused
            || !KeePassPlaceholders.ReachesAnotherItem(refused))
        {
            return null;
        }

        return $"{Name(key)} {refused.Reason}, and a value can't yet be built from another item's field; set {Name(key)} to the whole value, or to a whole reference to that field with --type reference";
    }

    private static EditCheck CheckEnvRemove(Vault vault, EnvRemoveKey remove)
    {
        if (!TryEntry(vault, remove.Entry, out var entry, out var missing))
        {
            return Refused(EditRefusalKind.NotFound, missing);
        }

        var listing = EnvResolution.List(vault, remove.Project, remove.Environment);

        if (listing.Outcome != EnvOutcome.Resolved)
        {
            return listing.Outcome == EnvOutcome.NoProject
                ? Refused(EditRefusalKind.NotFound, $"no project '{remove.Project}'")
                : RefusedIn(EditRefusalKind.NotFound, $"'{remove.Project}' has no '{remove.Environment}' stage");
        }

        var holding = listing.Sources
            .Where(source => string.Equals(source.Key, remove.Key, StringComparison.Ordinal) && (entry is null || source.Entry == entry))
            .ToList();

        if (holding.Count == 0)
        {
            return RefusedIn(EditRefusalKind.NotFound, string.Equals(remove.Environment, EnvProfileNames.Default, StringComparison.Ordinal)
                ? $"'{remove.Project}' has no variable '{remove.Key}'"
                : $"'{remove.Project}' has no variable '{remove.Key}' in its '{remove.Environment}' stage");
        }

        if (holding.Count > 1)
        {
            var entries = string.Join(", ", holding.Select(source => On(source.Entry)).Order(StringComparer.Ordinal));
            return RefusedIn(EditRefusalKind.Conflict, $"{remove.Key} is on more than one item ({entries}); name the one to remove from with --entry");
        }

        var on = On(holding[0].Entry);

        return Ready(new EditPreview(
            EditAction.EnvRemove,
            on,
            [$"Removes {Name(remove.Key)} from {on} in {Shown(remove.Project)}/{remove.Environment}; {Fate(vault, holding[0].Entry, "its value stays in the item's history")}, or it stays in Trash with the item when it holds nothing else and its stage keeps another item."])
        {
            Entry = holding[0].Entry,
        });
    }

    private static EditCheck CheckPull(Vault vault, EnvPullFile pull)
    {
        var text = pull.Text;
        EntryName? from = null;

        if (pull.FromItem is { } source)
        {
            if (!TryEntry(vault, source, out var item, out var absent))
            {
                return Refused(EditRefusalKind.NotFound, absent);
            }

            if (!EnvImport.TryTextOf(vault, item!, out var held, out _))
            {
                return Refused(EditRefusalKind.Invalid, $"{On(item!)} holds no .env text in its notes or a .env attachment; nothing was imported");
            }

            (text, from) = (held, item);
        }

        if (!DotEnv.TryParse(text, out var document))
        {
            return Refused(EditRefusalKind.Invalid, $"the file has {Count(document.Problems.Count, "problem")}; nothing was imported");
        }

        if (!TryEntry(vault, pull.Entry, out var entry, out var missing))
        {
            return Refused(EditRefusalKind.NotFound, missing);
        }

        var plan = EnvImport.Plan(new EnvStore(vault), pull.Project, pull.Environment, document, entry, pull.Link);

        if (plan.Refusal is { } refusal)
        {
            return Refused(EditRefusalKind.Invalid, Prose(refusal));
        }

        var where = $"{pull.Project}/{pull.Environment}";
        string[] origin = from is null ? [] : [$"Reads the variables from {On(from)}."];

        if (plan.Created.Count + plan.Updated.Count == 0)
        {
            return new EditCheck
            {
                Unchanged = new EditDone(EditAction.EnvPull, EditOutcome.Unchanged, where) { Keys = plan.Keys },
                AlreadySo = [.. origin, .. plan.Keys.Count == 0 ? ["The file holds no variables."] : AlreadyTheSame(plan)],
            };
        }

        List<string> changes =
        [
            Invariant($"Imports {Count(plan.Created.Count + plan.Updated.Count, "variable")} into {Shown(where)}: {plan.Created.Count} new, {plan.Updated.Count} updated, {plan.Unchanged} unchanged."),
            .. origin,
            .. plan.ToWrite.SelectMany(writes => Planting(
                [.. writes.Select(key => new Written($"On {On(writes.Key)}, {Name(key.Key)}", plan.Value(key.Key), key.Field) { Item = "that item" })],
                () => Held(vault, writes.Key, plan.FieldsOn(writes.Key)))),
        ];

        changes.AddRange(AlreadyTheSame(plan));

        foreach (var written in plan.ToWriteByChange)
        {
            var keys = Joined(written.Select(key => Name(key.Key)).ToList());
            changes.Add(written.Key.Change == EnvWriteChange.New
                ? $"New on {On(written.Key.Entry)}: {keys}."
                : $"Updated on {On(written.Key.Entry)}: {keys}; {Fate(vault, written.Key.Entry, "the previous values stay in the item's history")}.");
        }

        if (plan.CreatesItems)
        {
            changes.Add($"Gives each new variable an item of its own, titled with its name, and tags it into {Shown(where)}.");
        }

        var links = pull.Link ? EnvImport.LinkOffers(new EnvStore(vault), pull.Project, document) : new Dictionary<string, EntryReference>(StringComparer.Ordinal);
        var linked = links.Where(link => plan.For(link.Key) is { Type: FieldType.Reference }).OrderBy(link => link.Key, StringComparer.Ordinal).ToList();

        foreach (var (key, link) in linked)
        {
            changes.Add($"Links {Name(key)} to {On(link.Entry)} › {Shown(link.Field)} rather than copying its value.");
        }

        foreach (var typed in plan.Keys
            .Where(key => key.Type is { } type && !(type == FieldType.Reference && links.ContainsKey(key.Key)))
            .GroupBy(key => (Type: key.Type!.Value, key.TypeGuessed))
            .OrderBy(group => group.Key.Type))
        {
            changes.Add($"Types {Joined([.. typed.Select(key => Name(key.Key))])} {FieldTypes.Word(typed.Key.Type)}{(typed.Key.TypeGuessed ? ", guessed from the name and value" : string.Empty)}.");
        }

        return Ready(new EditPreview(EditAction.EnvPull, Shown(where), changes)
        {
            Plan = plan,
            Items =
            [
                .. new[] { from is null ? null : vault.EntryUuid(from) }.OfType<string>(),
                .. linked.Select(link => $"{link.Key}={link.Value.Entry.Uuid}#{link.Value.Field}"),
            ],
        });
    }

    /// <summary>A sentence for each item whose variables an import would leave as they are.</summary>
    private static List<string> AlreadyTheSame(EnvWritePlan plan) =>
    [
        .. plan.Keys.Where(key => key.Change == EnvWriteChange.Unchanged).GroupBy(key => key.Entry)
            .Select(same => $"Already the same on {On(same.Key)}: {Joined([.. same.Select(key => Name(key.Key))])}."),
    ];

    private static EditCheck CheckTag(Vault vault, TagItem change, EditScene scene)
    {
        if (vault.Find(change.Item) is not { } entry)
        {
            return Refused(EditRefusalKind.NotFound, $"no item '{change.Item}'");
        }

        var name = EntryName.Of(entry);

        if (ReservedGroups.IsReserved(name.GroupPath))
        {
            return Refused(EditRefusalKind.Invalid, $"{Shown(entry.Path)} is in keypaste's own group; it belongs to no project");
        }

        _ = ProjectTag.TryFor(change.Project, change.Environment, out var tag, out _);
        var matching = (vault.Tags(name) ?? [])
            .Where(held => ProjectTag.Read(held) is { Kind: ProjectTagKind.Member } read
                && string.Equals(read.Project, change.Project, StringComparison.Ordinal)
                && string.Equals(read.Environment, change.Environment, StringComparison.Ordinal))
            .ToList();

        if (change.Tagging ? matching.Count > 0 : matching.Count == 0)
        {
            return new EditCheck
            {
                Unchanged = new EditDone(change.Action, EditOutcome.Unchanged, entry.Path) { Entry = name },
                AlreadySo = [$"{Shown(entry.Path)} {(change.Tagging ? "already has" : "doesn't have")} the tag {Name(change.Tagging ? matching[0] : tag)}."],
            };
        }

        IReadOnlyList<string> changing = change.Tagging ? [tag] : matching;

        var preview = ProjectTagChange.Preview(vault, name, changing, change.Tagging)!;
        var sentences = preview.Describe();

        return Ready(new EditPreview(change.Action, Shown(entry.Path), sentences)
        {
            Entry = name,
            Tags = changing,
            TagSentences = sentences,
        });
    }

    private static EditResult ApplyAdd(Vault vault, AddItem add, EditPreview preview)
    {
        vault.CreateEntryAtPath(new VaultEntry
        {
            Title = add.Name.Title,
            Username = add.Username,
            Password = add.Password!.Text!,
            Url = add.Url,
            Notes = add.Notes,
            GroupPath = add.Name.GroupPath,
        });

        return Done(new EditDone(EditAction.Add, EditOutcome.Created, TerminalEdit.PathOf(add.Name))
        {
            SharesPath = preview.SharesPath,
        });
    }

    private static EditResult ApplySet(Vault vault, SetPassword set, EditPreview preview)
    {
        var value = set.Password!.Text!;

        if (preview.Creates)
        {
            vault.CreateEntryAtPath(new VaultEntry { GroupPath = set.Name.GroupPath, Title = set.Name.Title, Password = value });
        }
        else
        {
            vault.UpdateEntry(vault.Find(set.Name)! with { Password = value });
        }

        return Done(new EditDone(EditAction.Set, preview.Creates ? EditOutcome.Created : EditOutcome.Updated, TerminalEdit.PathOf(set.Name))
        {
            SharesPath = preview.SharesPath,
        });
    }

    private static EditResult ApplyDetails(Vault vault, SetDetails asked, EditPreview preview)
    {
        var set = asked.Settled(preview.Creates);
        var password = set.Password?.Text;

        if (preview.Creates)
        {
            vault.CreateEntryAtPath(new VaultEntry
            {
                GroupPath = set.Name.GroupPath,
                Title = set.Name.Title,
                Username = set.Username ?? string.Empty,
                Url = set.Url ?? string.Empty,
                Notes = set.Notes ?? string.Empty,
                Password = password ?? string.Empty,
            });
        }
        else
        {
            var existing = vault.Find(set.Name)!;
            vault.UpdateEntry(existing with
            {
                Username = set.Username ?? existing.Username,
                Url = set.Url ?? existing.Url,
                Notes = set.Notes ?? existing.Notes,
                Password = password ?? existing.Password,
            });
        }

        return Done(new EditDone(EditAction.SetDetails, preview.Creates ? EditOutcome.Created : EditOutcome.Updated, TerminalEdit.PathOf(set.Name))
        {
            Names = set.Written,
            SharesPath = preview.SharesPath,
        });
    }

    private static EditResult ApplyFields(Vault vault, SetFields set)
    {
        vault.SetFields(set.Name, set.Fields);

        return Done(new EditDone(EditAction.SetFields, EditOutcome.FieldsSet, TerminalEdit.PathOf(set.Name))
        {
            Names = [.. set.Fields.Select(field => field.Name)],
        });
    }

    private static EditResult ApplyRemove(Vault vault, RemoveItem remove)
    {
        // Nothing removed means another writer changed the file after the check, so this run says it removed nothing.
        return vault.RemoveEntry(remove.Item) switch
        {
            DeletionOutcome.NothingMatched => Refuse(EditRefusalKind.NotFound, $"'{remove.Item}' was not removed; the vault is unchanged"),
            DeletionOutcome.Recycled => Done(new EditDone(EditAction.Remove, EditOutcome.Recycled, remove.Item)),
            _ => Done(new EditDone(EditAction.Remove, EditOutcome.Deleted, remove.Item)),
        };
    }

    private static EditResult ApplyRotate(Vault vault, RotatePassword rotate)
    {
        var path = TerminalEdit.PathOf(rotate.Name);

        return EntryRotation.Rotate(vault, rotate.Name, rotate.Recipe) switch
        {
            RotateOutcome.NotFound => Refuse(EditRefusalKind.NotFound, $"no item named {Shown(path)}"),
            RotateOutcome.Reserved => Refuse(EditRefusalKind.Invalid, $"{Shown(path)} is keypaste's own group; it cannot be written here"),
            _ => Done(new EditDone(EditAction.Rotate, EditOutcome.Rotated, path)),
        };
    }

    private static EditResult ApplyRemoveField(Vault vault, RemoveField remove)
    {
        var entry = vault.Find(remove.Item)!;

        return vault.RemoveField(EntryName.Of(entry), remove.Field)
            ? Done(new EditDone(EditAction.RemoveField, EditOutcome.FieldRemoved, entry.Path) { Names = [remove.Field] })
            : Refuse(EditRefusalKind.NotFound, $"'{Shown(entry.Path)}' has no field '{remove.Field}'");
    }

    private static EditResult ApplyEnvSet(Vault vault, EnvSetKey set, EditPreview preview)
    {
        var plan = preview.Plan!;

        if (!new EnvStore(vault).TryApply(plan, out var rejection))
        {
            return Refuse(EditRefusalKind.Invalid, Prose(rejection));
        }

        return Done(new EditDone(EditAction.EnvSet, EditOutcome.KeySet, TerminalEdit.PathOf(preview.Entry!))
        {
            Names = [set.Key],
            Keys = plan.Keys,
            Entry = preview.Entry,
            CreatesItem = plan.CreatesItems,
        });
    }

    private static EditResult ApplyEnvRemove(Vault vault, EnvRemoveKey remove, EditPreview preview)
    {
        var removal = new EnvStore(vault).Remove(remove.Project, remove.Environment, remove.Key, preview.Entry);

        return removal.Outcome switch
        {
            EnvRemoveOutcome.NothingMatched => Refuse(EditRefusalKind.NotFound, $"'{remove.Key}' was not removed; the vault is unchanged"),
            EnvRemoveOutcome.Ambiguous or EnvRemoveOutcome.Refused => Refuse(EditRefusalKind.Conflict, Prose(removal.Refusal)),
            _ => Done(new EditDone(EditAction.EnvRemove, EditOutcome.KeyRemoved, TerminalEdit.PathOf(preview.Entry!))
            {
                Names = [remove.Key],
                Entry = preview.Entry,
            }),
        };
    }

    private static EditResult ApplyPull(Vault vault, EnvPullFile pull, EditPreview preview)
    {
        var plan = preview.Plan!;

        if (!new EnvStore(vault).TryApply(plan, out var rejection))
        {
            // Everything that could be refused was checked first, so reaching here means the check
            // and the writer disagree. Nothing has been saved, so the file on disk is untouched.
            return new EditResult
            {
                Refusal = new EditRefusal(EditRefusalKind.Conflict, rejection) { Then = ["Nothing was imported."] },
            };
        }

        return Done(new EditDone(EditAction.EnvPull, EditOutcome.Imported, $"{pull.Project}/{pull.Environment}")
        {
            Keys = plan.Keys,
            CreatesItem = plan.CreatesItems,
        });
    }

    private static EditResult ApplyTag(Vault vault, TagItem change, EditPreview preview)
    {
        var name = preview.Entry!;
        _ = change.Tagging ? vault.AddTag(name, preview.Tags[0]) : vault.RemoveTags(name, preview.Tags);

        return Done(new EditDone(change.Action, change.Tagging ? EditOutcome.Tagged : EditOutcome.Untagged, TerminalEdit.PathOf(name))
        {
            Names = preview.Tags,
            Entry = name,
        });
    }

    /// <summary>The item <c>--entry</c> names, resolved; null when the option was not given.</summary>
    private static bool TryEntry(Vault vault, string? path, out EntryName? entry, out string error)
    {
        entry = null;
        error = string.Empty;

        if (path is null)
        {
            return true;
        }

        if (vault.Find(path) is not { } found)
        {
            error = $"no item '{Shown(path)}'";
            return false;
        }

        entry = EntryName.Of(found);
        return true;
    }

    /// <summary>
    /// A sentence for each value written to one item that holds a KeePass placeholder: what it fills in where it
    /// leaves keypaste, or what refuses it there, by keyword and never by value.
    /// </summary>
    /// <param name="written">Each value the edit writes to the item; one not yet read plants nothing.</param>
    /// <param name="held">Reads each custom field the item has once the edit is written, with its protection; called only when a value holds a placeholder.</param>
    private static List<string> Planting(List<Written> written, Func<List<EntryField>> held)
    {
        List<string> sentences = [];
        List<EntryField>? names = null;

        foreach (var value in written)
        {
            if (value.Text is not { } text || !KeePassPlaceholders.Holds(text))
            {
                continue;
            }

            var planted = KeePassPlaceholders.Planted(text, names ??= held(), value.Field);

            if (planted.Refused is { } refused)
            {
                sentences.Add(value.RefusedBy(refused));
            }
            else if (planted.Fills.Count > 0)
            {
                sentences.Add(value.Fills([.. planted.Fills]));
            }
        }

        return sentences;
    }

    /// <summary>The name of each custom field an item has once an edit writes these to it.</summary>
    // A field the edit writes keeps the protection the item gives it; a new one is taken as protected, so it never fills in as a plain one.
    private static List<EntryField> Held(Vault vault, EntryName item, IEnumerable<string> written)
    {
        List<EntryField> held = [.. vault.Fields(item) ?? []];

        return [.. held, .. written.Where(name => !held.Any(field => field.Name == name)).Select(name => new EntryField(name, IsProtected: true, IsReadOnly: false))];
    }

    /// <summary>What an edit's preview says becomes of the item as it is: <paramref name="kept"/>, unless the vault's history limits won't keep it.</summary>
    private static string Fate(Vault vault, EntryName item, string kept) => vault.KeepsNextRevision(item) ? kept : HistoryWords.WontKeep;

    private static EditCheck Ready(EditPreview preview) => new() { Preview = preview };

    private static EditCheck Refused(EditRefusalKind kind, string reason) => new() { Refusal = new EditRefusal(kind, reason) };

    /// <summary>A refusal whose words say the project named is in the vault.</summary>
    private static EditCheck RefusedIn(EditRefusalKind kind, string reason) => new() { Refusal = new EditRefusal(kind, reason) { TellsProject = true } };

    private static EditResult Refuse(EditRefusalKind kind, string reason) => new() { Refusal = new EditRefusal(kind, reason) };

    private static EditResult Done(EditDone done) => new() { Done = done };

    private static string Shown(string path) => WholeNames.Path(path);

    private static string On(EntryName item) => WholeNames.Item(item);

    private static string Name(string name) => WholeNames.Name(name);

    private static string Prose(string text) => EntryNameSanitizer.SanitizeProse(text, _proseLength).Text;

    /// <summary>A username or website as a prompt shows it, quoted, or <c>none</c> when empty.</summary>
    /// <remarks>Each change is drawn on one line, so a line break or tab in a hostile value must not start another.</remarks>
    private static string Detail(string value) =>
        value.Length == 0 ? "none" : $"'{DisplayTextSanitizer.SanitizeLine(value)}'";

    private static string Joined(List<string> names) => names.Count switch
    {
        0 => string.Empty,
        1 => names[0],
        _ => $"{string.Join(", ", names.Take(names.Count - 1))} and {names[^1]}",
    };

    private static string Count(int n, string noun) => n == 1 ? $"1 {noun}" : Invariant($"{n} {noun}s");

    /// <summary>A value an edit writes to one item, and how a sentence about what it plants names it.</summary>
    /// <param name="Subject">How the sentence names the value, such as <c>Its new password</c>.</param>
    /// <param name="Text">The value, or null before it is read.</param>
    /// <param name="Field">The field it is written to, so a value naming that field leads back to itself.</param>
    private sealed record Written(string Subject, string? Text, string Field)
    {
        /// <summary>Whether the subject takes a plural verb, as <c>Its new notes</c> does.</summary>
        internal bool Plural { get; init; }

        /// <summary>How the sentence names the item, such as <c>this item</c> when the prompt's item is the one written.</summary>
        internal string Item { get; init; } = "this item";

        /// <summary>The sentence for a value that fills in these placeholders from its item where it leaves.</summary>
        internal string Fills(List<string> placeholders) =>
            Plural
                ? $"{Subject} fill in {Joined(placeholders)} from {Item} when they leave."
                : $"{Subject} fills in {Joined(placeholders)} from {Item} when it leaves.";

        /// <summary>The sentence for a value this placeholder refuses wherever it would leave.</summary>
        internal string RefusedBy(PlaceholderRefusal refusal) =>
            Plural
                ? $"{Subject} hold {refusal.Placeholder}, which {refusal.Ending}, so they are refused wherever they would leave."
                : $"{Subject} holds {refusal.Placeholder}, which {refusal.Ending}, so it is refused wherever it would leave.";

        /// <summary>The subject only, so a debugger never shows the value.</summary>
        /// <returns>The subject.</returns>
        public override string ToString() => Subject;
    }
}
