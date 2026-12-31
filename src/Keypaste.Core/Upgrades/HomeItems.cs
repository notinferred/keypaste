namespace Keypaste.Core.Upgrades;

/// <summary>
/// The home items keypaste 1.0.2 and earlier wrote a project's new variables on: <c>env/&lt;project&gt;/.env</c> for <c>dev</c> and
/// <c>env/&lt;project&gt;/.env.&lt;stage&gt;</c> for another, followed by <c> (2)</c> and so on where the title was taken, tagged into the
/// project, each variable a field of it, a lower-case name included. The vault upgrade gives each variable its own item instead.
/// </summary>
internal static class HomeItems
{
    private const string _title = ".env";
    private const string _retired = " (before 1.1.0)";

    /// <summary>Whether a title is one those releases gave a home item.</summary>
    /// <param name="title">The item's title.</param>
    /// <returns>True for <c>.env</c> or <c>.env.&lt;stage&gt;</c>, either followed by <c> (n)</c>.</returns>
    internal static bool IsHomeTitle(string title)
    {
        ArgumentNullException.ThrowIfNull(title);

        var bare = Unnumbered(title);

        // A stage's name holds no space, so a title such as .env.prod (before 1.1.0) is no home item's.
        return string.Equals(bare, _title, StringComparison.Ordinal)
            || (bare.StartsWith(_title + ".", StringComparison.Ordinal) && bare.Length > _title.Length + 1 && !bare.Contains(' ', StringComparison.Ordinal));
    }

    /// <summary>The title a home item keeps in place, out of its stages, when the vault's Trash is off: no home item's title.</summary>
    /// <param name="title">Its title now.</param>
    /// <returns>Such as <c>.env (before 1.1.0)</c>.</returns>
    internal static string Retired(string title) => title + _retired;

    /// <summary>Whether a title is one <see cref="Retired"/> gave, with or without the <c> (n)</c> of a second one.</summary>
    /// <param name="title">The item's title.</param>
    /// <returns>True for a home item kept in place once emptied.</returns>
    internal static bool IsRetiredTitle(string title)
    {
        ArgumentNullException.ThrowIfNull(title);

        return Unnumbered(title) is var bare && bare.EndsWith(_retired, StringComparison.Ordinal) && IsHomeTitle(bare[..^_retired.Length]);
    }

    /// <summary>
    /// Whether a field of a home item was one of its project's variables: any name a shell can export, except the
    /// item's own fields (<see cref="IsItemsOwn"/>), as those releases read it.
    /// </summary>
    /// <param name="name">The field's name.</param>
    /// <returns>True for a variable.</returns>
    internal static bool IsVariable(string name) => EnvConvention.IsAnyVariableName(name) && !IsItemsOwn(name);

    /// <summary>
    /// Whether a name is one of the five fields every item has, which stay with it. <c>URL</c>, its web address, is the one spelled like a
    /// variable; a field spelled otherwise, such as <c>PASSWORD</c>, is another field and can be one.
    /// </summary>
    /// <param name="name">The name.</param>
    /// <returns>True for a standard field, spelled exactly as KeePass spells it.</returns>
    internal static bool IsItemsOwn(string name) => FieldNameRules.Standard.Contains(name, StringComparer.Ordinal);

    private static string Unnumbered(string title) =>
        title is [.., ')'] && title.LastIndexOf(" (", StringComparison.Ordinal) is var open and > 0
        && title.AsSpan(open + 2, title.Length - open - 3) is { Length: > 0 } number && !number.ContainsAnyExceptInRange('0', '9')
            ? title[..open]
            : title;
}
