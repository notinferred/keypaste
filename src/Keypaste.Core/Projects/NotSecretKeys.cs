namespace Keypaste.Core.Projects;

/// <summary>
/// The keys of a project whose values the person says are not secret. Every value of a project is hidden, and protected in the file, unless
/// its key is one of these: nothing else decides it, not its name, its type or what it looks like.
/// </summary>
/// <remarks>Only the app marks a key. The command line has no way to, since an agent can run commands.</remarks>
public static class NotSecretKeys
{
    /// <summary>Marks a key "not secret", which shows its value in every environment of the project that holds one of its own. The caller saves.</summary>
    /// <param name="vault">The open vault.</param>
    /// <param name="project">The project.</param>
    /// <param name="key">The key.</param>
    /// <exception cref="VaultException">The project isn't in the vault.</exception>
    public static void Mark(Vault vault, string project, string key)
    {
        ArgumentNullException.ThrowIfNull(vault);
        ArgumentNullException.ThrowIfNull(project);
        ArgumentNullException.ThrowIfNull(key);

        if (ProjectRecords.Ensure(vault, project).Record is null)
        {
            throw new VaultException($"There is no project called {EntryNameSanitizer.Sanitize(project).Text}.");
        }

        ProjectRecords.Mark(vault, project, key, notSecret: true);

        foreach (var (entry, value) in OwnHolders(vault, project, key))
        {
            // The item may also be in a project where the key has no mark, and then stays hidden.
            if (!IsNeverShown(entry.TypeOf(key)) && TypeOf(key, value) is var type && !IsNeverShown(type) && vault.IsNotSecret(ItemOf(entry), key))
            {
                vault.EditItem(ItemOf(entry), new ItemEdit { Fields = [new FieldEdit(key, key, null, Protect: false, type, ShowsNote: true)] });
            }
        }
    }

    /// <summary>The values of marked keys that show, as this computer's agent rules record a field's type.</summary>
    /// <param name="vault">The open vault.</param>
    /// <param name="project">The project.</param>
    /// <param name="keys">The keys.</param>
    /// <returns>Each value's item, its field and its type.</returns>
    public static IReadOnlyList<(EntryName Item, string Field, FieldType Type)> Shown(Vault vault, string project, IReadOnlySet<string> keys)
    {
        ArgumentNullException.ThrowIfNull(vault);
        ArgumentNullException.ThrowIfNull(project);
        ArgumentNullException.ThrowIfNull(keys);

        return
        [
            .. from key in keys
               from held in OwnHolders(vault, project, key)
               where held.Entry.IsNotSecret(key)
               select (ItemOf(held.Entry), key, vault.Fields(ItemOf(held.Entry))?.FirstOrDefault(field => string.Equals(field.Name, key, StringComparison.Ordinal))?.Type ?? FieldType.Text),
        ];
    }

    /// <summary>Takes a key's mark off, which hides its value in every environment. The caller saves.</summary>
    /// <param name="vault">The open vault.</param>
    /// <param name="project">The project.</param>
    /// <param name="key">The key.</param>
    public static void MakeSecret(Vault vault, string project, string key)
    {
        ArgumentNullException.ThrowIfNull(vault);
        ArgumentNullException.ThrowIfNull(project);
        ArgumentNullException.ThrowIfNull(key);

        var showing = OwnHolders(vault, project, key).Where(held => held.Entry.IsNotSecret(key)).ToList();
        ProjectRecords.Mark(vault, project, key, notSecret: false);

        foreach (var (entry, value) in showing)
        {
            vault.EditItem(ItemOf(entry), new ItemEdit { Fields = [new FieldEdit(key, key, null, Protect: true, FieldTypes.KeepingLines(FieldType.Secret, value))] });
        }
    }

    /// <summary>Whether the person marked a key "not secret" in a project.</summary>
    /// <param name="vault">The open vault.</param>
    /// <param name="project">The project.</param>
    /// <param name="key">The key.</param>
    /// <returns><see langword="true"/> for a marked key.</returns>
    public static bool Has(Vault vault, string project, string key)
    {
        ArgumentNullException.ThrowIfNull(vault);

        return ProjectRecords.NotSecret(ProjectRecords.Read(vault), project).Contains(key);
    }

    /// <summary>The type a value is written with under a project's key: what it is when that is never shown, otherwise a Secret, or for a marked key one that shows.</summary>
    /// <param name="notSecret">Whether the key is marked.</param>
    /// <param name="key">The key.</param>
    /// <param name="value">The value.</param>
    /// <param name="given">The type a person or a command named for it, or null.</param>
    internal static FieldType TypeFor(bool notSecret, string key, string value, FieldType? given = null)
    {
        if (given is { } named && named != FieldType.Note && FieldTypes.Of(named).Group != FieldMenuGroup.CanBeShown)
        {
            return named;
        }

        var type = given ?? TypeOf(key, value);
        return notSecret || IsNeverShown(type) ? type : FieldTypes.KeepingLines(FieldType.Secret, value);
    }

    /// <summary>The type a value typed in a project's table is written with.</summary>
    /// <param name="held">The type of the environment's own value it is typed over, or null where it has none.</param>
    /// <param name="shows">Whether that value shows, or with none, whether the key is marked.</param>
    /// <param name="key">The key.</param>
    /// <param name="value">The value.</param>
    internal static FieldType TypeTyped(FieldType? held, bool shows, string key, string value) =>
        shows || held is null ? TypeFor(shows, key, value) : FieldTypes.KeepingLines(held.Value, value);

    /// <summary>Whether a value written with this type is protected: every one, but a marked key's of a type that shows.</summary>
    internal static bool Protects(bool notSecret, FieldType type) => !notSecret || (type != FieldType.Note && FieldTypes.Of(type).Group != FieldMenuGroup.CanBeShown);

    /// <summary>What a marked key's value is: a kind no mark shows, or the plain type that fits it and gives a run the value exactly as written.</summary>
    internal static FieldType TypeOf(string key, string value) =>
        FieldTypeGuesser.Guess(key, value, isProtected: false) is var guess
            && (IsNeverShown(guess) || (FieldTypes.Of(guess).Group == FieldMenuGroup.CanBeShown && value.Length == value.Trim().Length))
            ? guess
            : FieldTypes.KeepingLines(FieldType.Text, value);

    /// <summary>Whether no mark shows a value of this type: a private key, a one-time code, a passkey, a link and a file.</summary>
    internal static bool IsNeverShown(FieldType type) => type is FieldType.PrivateKey or FieldType.OneTimeCode or FieldType.Passkey or FieldType.Reference or FieldType.File;

    private static List<(EnvEntry Entry, string Value)> OwnHolders(Vault vault, string project, string key) =>
    [
        .. from entry in vault.ReadEnvSnapshot(project).Entries
           where !entry.IsInReservedGroup && entry.IsTaggedInto(project) && EnvConvention.IsHomeGroup(entry.GroupNames, project)
           from field in entry.VariableFields(project)
           where string.Equals(field.Key, key, StringComparison.Ordinal)
           select (entry, field.Value.Text()),
    ];

    private static EntryName ItemOf(EnvEntry entry) => entry.Name with { Uuid = entry.Uuid };
}
