namespace Keypaste.Model;

/// <summary>
/// The names of keypaste's projects: the project-name rule, which custom fields a project releases,
/// which names a child process can receive, and the <c>env</c> group where keypaste creates a
/// variable's own item.
/// </summary>
/// <remarks>
/// Deliberately free of any dependency on <c>Vault</c>: it answers questions about names,
/// which the MCP bridge needs without opening a vault. Which entries are in a project is their own
/// tags' answer, never their group's.
/// </remarks>
public static class EnvConvention
{
    /// <summary>The top-level group holding the variables' own items keypaste creates, one group per project.</summary>
    public const string RootGroup = "env";

    /// <summary>The group holding one project's own items, such as <c>env/billing-api</c>.</summary>
    /// <param name="project">The project name.</param>
    /// <returns>The group path.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="project"/> is null.</exception>
    /// <remarks>Does not validate; <see cref="IsValidProject"/> is where the rules are enforced.</remarks>
    public static string GroupPath(string project)
    {
        ArgumentNullException.ThrowIfNull(project);

        return RootGroup + "/" + project;
    }

    /// <summary>The project whose own group a group path is, as <see cref="GroupPath"/> makes it, or null for any other group.</summary>
    /// <param name="groupPath">A group path as <c>VaultEntry.GroupPath</c> spells it.</param>
    /// <returns>The project's name, or null.</returns>
    public static string? ProjectOf(string groupPath)
    {
        ArgumentNullException.ThrowIfNull(groupPath);

        return groupPath.StartsWith(RootGroup + "/", StringComparison.Ordinal) && groupPath[(RootGroup.Length + 1)..] is var project && IsValidProject(project, out _)
            ? project
            : null;
    }

    /// <summary>Whether a group path is in a project's folder and that project is none of an item's.</summary>
    /// <param name="groupPath">The group path of the item.</param>
    /// <param name="projects">The projects the item is in.</param>
    internal static bool IsInAnothersFolder(string groupPath, IReadOnlyCollection<string> projects) =>
        groupPath.StartsWith(RootGroup + "/", StringComparison.Ordinal) && !projects.Contains(groupPath.Split('/')[1], StringComparer.Ordinal);

    /// <summary>The group path an agent is told an item is in, which never names a project it wasn't told the item is in.</summary>
    /// <param name="groupPath">The group path of the item.</param>
    /// <param name="projects">The projects of the item that the agent is told of.</param>
    /// <returns>The item's own, or that of the first project where it is another project's, empty without one.</returns>
    internal static string ToldGroupPath(string groupPath, IReadOnlyList<string> projects) =>
        !IsInAnothersFolder(groupPath, projects) ? groupPath : projects.Count > 0 ? GroupPath(projects[0]) : string.Empty;

    /// <summary>Whether a project name is one keypaste is willing to create.</summary>
    /// <param name="project">The project name to check.</param>
    /// <param name="error">A message naming the problem, or empty when the name is valid.</param>
    /// <returns><see langword="true"/> if the name is valid.</returns>
    /// <remarks>
    /// An empty name would resolve to the <c>env</c> group itself, because group-path resolution
    /// discards empty segments — the variable would be written to <c>env/KEY</c>, where no read
    /// path could ever find it again. A name containing a separator would nest a group one level
    /// deeper than the project listing looks, with the same result: a silent write to nowhere.
    /// </remarks>
    public static bool IsValidProject(string project, out string error) =>
        VaultNameRules.IsValidName(project, "project name", out error);

    /// <summary>
    /// Whether a custom field is named as a project variable: <c>[A-Z][A-Z0-9_]{0,127}</c>, not
    /// starting <c>KPEX_</c>, <c>KPXC_</c> or <c>KP2A_</c>, which KeePassXC and KeePass2Android keep, and not
    /// KeePassDX's <c>URL_</c> and a number (<see cref="FieldNameRules.IsKeePassDxField"/>), which holds a website.
    /// </summary>
    /// <param name="name">The field's name.</param>
    /// <returns><see langword="true"/> if a tagged entry's field of this name is one of its project's variables.</returns>
    public static bool IsEnvNamedField(string name)
    {
        ArgumentNullException.ThrowIfNull(name);

        return name.Length is > 0 and <= 128
            && char.IsAsciiLetterUpper(name[0])
            && name.All(c => char.IsAsciiLetterUpper(c) || char.IsAsciiDigit(c) || c == '_')
            && !name.StartsWith("KPEX_", StringComparison.Ordinal)
            && !name.StartsWith("KPXC_", StringComparison.Ordinal)
            && !name.StartsWith("KP2A_", StringComparison.Ordinal)
            && !FieldNameRules.IsKeePassDxField(name);
    }

    /// <summary>
    /// Whether a lower-case name can be a variable at all: any name a shell can export, <c>[A-Za-z_][A-Za-z0-9_]{0,127}</c>, except the names
    /// <see cref="IsEnvNamedField"/> leaves to KeePassXC, KeePass2Android and KeePassDX, in any case, and an item's standard field names.
    /// </summary>
    /// <param name="name">The field's name.</param>
    /// <returns><see langword="true"/> for such a name.</returns>
    public static bool IsAnyVariableName(string name)
    {
        ArgumentNullException.ThrowIfNull(name);

        return IsEnvNamedField(name)
            || (name.Length <= 128
                && IsValidKey(name, out _)
                && !name.StartsWith("KPEX_", StringComparison.OrdinalIgnoreCase)
                && !name.StartsWith("KPXC_", StringComparison.OrdinalIgnoreCase)
                && !name.StartsWith("KP2A_", StringComparison.OrdinalIgnoreCase)
                && !FieldNameRules.IsKeePassDxField(name)
                && !FieldNameRules.IsStandard(name));
    }

    /// <summary>Whether an item in the groups <paramref name="groupNames"/> is in <paramref name="project"/>'s own folder, where keypaste creates its variables' items.</summary>
    /// <param name="groupNames">Each of the item's groups' own names from the top of the vault down, as <c>Vault.GroupNamesOf</c> reads them.</param>
    /// <param name="project">The project.</param>
    /// <returns><see langword="true"/> for the group named as the project inside <see cref="RootGroup"/> at the top, matched exactly, group by group.</returns>
    /// <remarks>The folder only places items; which fields are variables is <see cref="IsVariableField"/>'s, by the item's title.</remarks>
    public static bool IsHomeGroup(IReadOnlyList<string> groupNames, string project)
    {
        ArgumentNullException.ThrowIfNull(groupNames);
        ArgumentNullException.ThrowIfNull(project);

        return groupNames is [var root, var own]
            && string.Equals(root, RootGroup, StringComparison.Ordinal)
            && string.Equals(own, project, StringComparison.Ordinal);
    }

    /// <summary>
    /// Whether a field of an item tagged into a project is one of its variables: a name in capitals (<see cref="IsEnvNamedField"/>) on any item,
    /// and any name a shell can export (<see cref="IsAnyVariableName"/>), lower case included, on the item titled with it, wherever it sits.
    /// </summary>
    /// <param name="name">The field's name.</param>
    /// <param name="title">The item's title, which names the field as it is or followed by <c> (n)</c>.</param>
    /// <returns>Whether the field is a variable, so a login's ordinary fields never join a project.</returns>
    public static bool IsVariableField(string name, string title)
    {
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(title);

        return IsEnvNamedField(name) || IsTitledVariable(name, title);
    }

    /// <summary>Whether an item's title names one of its fields as the variable the item is for, as keypaste titles a variable's own item.</summary>
    /// <param name="name">The field's name.</param>
    /// <param name="title">The item's title.</param>
    /// <returns>Whether the item is titled with the variable the field holds.</returns>
    private static bool IsTitledVariable(string name, string title) => string.Equals(TitledVariable(title), name, StringComparison.Ordinal);

    /// <summary>The variable a title names, without the <c> (n)</c> a second item for it is titled with when the first holds the name.</summary>
    /// <param name="title">The item's title.</param>
    /// <returns>The variable's name, or null when the title names none.</returns>
    internal static string? TitledVariable(string title)
    {
        var numbered = title.IndexOf(" (", StringComparison.Ordinal) is > 0 and var at
            && title.AsSpan(at + 2) is [.. var number, ')'] && number.Length > 0 && !number.ContainsAnyExceptInRange('0', '9')
                ? title[..at]
                : title;
        return IsAnyVariableName(numbered) ? numbered : null;
    }

    private const string _environmentHolder = " environment";

    /// <summary>The title of the empty item that holds open an environment with no value yet, since only an item's tag says an environment exists.</summary>
    /// <param name="environment">The environment.</param>
    /// <returns>The title, which no variable can have.</returns>
    internal static string EnvironmentHolder(string environment) => environment + _environmentHolder;

    /// <summary>Whether a title is one <c>EnvironmentHolder</c> gives.</summary>
    /// <param name="title">The item's title.</param>
    /// <returns><see langword="true"/> for a holder's title.</returns>
    internal static bool IsEnvironmentHolder(string title) => title.EndsWith(_environmentHolder, StringComparison.Ordinal);

    /// <summary>Whether a variable name is one keypaste is willing to create.</summary>
    /// <param name="key">The variable name to check.</param>
    /// <param name="error">A message naming the problem, or empty when the name is valid.</param>
    /// <returns><see langword="true"/> if the name is valid.</returns>
    /// <remarks>
    /// Validate POSIX variable names on write so child processes can use them. Reads still show names written by KeePassXC.
    /// </remarks>
    public static bool IsValidKey(string key, out string error)
    {
        ArgumentNullException.ThrowIfNull(key);

        if (key.Length == 0)
        {
            error = "the variable name cannot be empty";
            return false;
        }

        if (!IsNameStart(key[0]))
        {
            error = $"'{key}' is not a valid environment variable name: it must start with a letter or underscore";
            return false;
        }

        // Spelled out as a loop rather than a regular expression or a character-set array: the
        // former is a dependency-free but heavyweight way to say something this simple, and the
        // latter allocates on every call for no benefit.
        for (int i = 1; i < key.Length; i++)
        {
            if (!IsNameStart(key[i]) && !char.IsAsciiDigit(key[i]))
            {
                error = $"'{key}' is not a valid environment variable name: '{key[i]}' is not allowed";
                return false;
            }
        }

        error = string.Empty;
        return true;
    }

    private static bool IsNameStart(char c) => char.IsAsciiLetter(c) || c == '_';
}
