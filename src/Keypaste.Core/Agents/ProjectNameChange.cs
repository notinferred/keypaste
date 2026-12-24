using System.Globalization;

namespace Keypaste.Core.Agents;

/// <summary>A project keypaste renamed, kept in the vault so each computer's rules for it follow (<see cref="AgentRules.Renaming"/>).</summary>
/// <remarks>
/// <para>
/// Written by the edit that changes the project's tags, so one save holds both: the rules follow exactly when the project's items do,
/// and a save that fails or never happens leaves both as they were. No rules file is written, so none can be left behind.
/// </para>
/// <para>
/// <see cref="SealedAgentRules"/> applies each change its home has not written into its own file yet to the rules it reads, and names it in
/// that home's <see cref="WrittenTitle"/> record in the save that seals a file holding it. The changes stay for the vault's other homes.
/// </para>
/// <para>A record each, since a merge keeps every entry either copy made and takes one both changed as the newer whole.</para>
/// </remarks>
/// <param name="Id">What the record's title ends with, random.</param>
/// <param name="Order">Its place among the vault's changes; two copies can each give one, which <paramref name="Id"/> then settles.</param>
/// <param name="Project">The project's name before.</param>
/// <param name="Renamed">Its new name.</param>
internal sealed record ProjectNameChange(string Id, ulong Order, string Project, string Renamed)
{
    /// <summary>The field that holds the order and the names, apart by the slash no project's name has.</summary>
    internal const string ChangeField = "project";

    /// <summary>The field of a home's record that lists the changes its rules file already holds.</summary>
    internal const string WrittenField = "written";

    private const string _titlePrefix = ReservedGroups.AgentRulesKey + "-project-";

    /// <summary>The title of a home's record of the changes its rules file already holds.</summary>
    internal static string WrittenTitle(string home) => $"{ReservedGroups.AgentRulesKey}-projects-{home}";

    /// <summary>Records that a project was renamed, in the open vault its caller saves.</summary>
    /// <param name="vault">The vault.</param>
    /// <param name="project">The project's name before.</param>
    /// <param name="renamed">Its new name.</param>
    internal static void Record(Vault vault, string project, string renamed)
    {
        var order = Read(vault).Select(change => change.Order).DefaultIfEmpty().Max() + 1;
        var id = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(8));
        vault.WriteRecord(new EntryName(ReservedGroups.Keys, _titlePrefix + id), AcafIds.Agent, ChangeField, string.Create(CultureInfo.InvariantCulture, $"{order}/{project}/{renamed}"));
    }

    /// <summary>The changes a home's rules file does not hold yet, oldest first.</summary>
    /// <param name="vault">The open vault.</param>
    /// <param name="home">The home's identity.</param>
    /// <returns>The changes.</returns>
    internal static IReadOnlyList<ProjectNameChange> Unwritten(Vault vault, string home)
    {
        var changes = Read(vault);
        var written = Written(vault, home);
        return [.. changes.Where(change => !written.Contains(change.Id, StringComparer.Ordinal))];
    }

    /// <summary>Records that a home's rules file holds these changes too, in the save that seals it.</summary>
    /// <returns>Whether anything changed.</returns>
    internal static bool MarkWritten(Vault vault, string home, IReadOnlyList<ProjectNameChange> changes) =>
        changes.Count > 0
        && vault.WriteRecord(
            new EntryName(ReservedGroups.Keys, WrittenTitle(home)),
            AcafIds.Agent,
            WrittenField,
            string.Join(' ', Written(vault, home).Concat(changes.Select(change => change.Id)).Distinct(StringComparer.Ordinal)));

    private static string[] Written(Vault vault, string home) =>
        vault.ReadRecords(ReservedGroups.Keys, WrittenField)
            .FirstOrDefault(record => string.Equals(record.Title, WrittenTitle(home), StringComparison.Ordinal))?.Value?
            .Split(' ', StringSplitOptions.RemoveEmptyEntries) ?? [];

    private static List<ProjectNameChange> Read(Vault vault) =>
    [
        .. vault.ReadRecords(ReservedGroups.Keys, ChangeField)
            .Where(record => record.Title.StartsWith(_titlePrefix, StringComparison.Ordinal))
            .Select(record => Parse(record.Title[_titlePrefix.Length..], record.Value))
            .OfType<ProjectNameChange>()
            .DistinctBy(change => change.Id, StringComparer.Ordinal)
            .OrderBy(change => change.Order)
            .ThenBy(change => change.Id, StringComparer.Ordinal),
    ];

    private static ProjectNameChange? Parse(string id, string? text) =>
        text?.Split('/') is [var place, { Length: > 0 } project, { Length: > 0 } renamed]
        && ulong.TryParse(place, NumberStyles.None, CultureInfo.InvariantCulture, out var order) && order < ulong.MaxValue
            ? new ProjectNameChange(id, order, project, renamed)
            : null;
}
