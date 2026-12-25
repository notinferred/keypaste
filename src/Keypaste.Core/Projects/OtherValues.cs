using Keypaste.Core.Upgrades;

namespace Keypaste.Core.Projects;

/// <summary>What another copy of the vault has for a key: another value, or none since it removed the key.</summary>
/// <param name="Id">What tells it from the key's other ones.</param>
/// <param name="Set">When it was set, or the key removed.</param>
/// <param name="SetAgain">When it may have been set again, or null.</param>
/// <param name="IsRemoval">Whether the other copy removed the key.</param>
public sealed record OtherValue(string Id, DateTimeOffset Set, DateTimeOffset? SetAgain, bool IsRemoval);

/// <summary>A key with another value in another copy of the vault, which waits for the person. It holds names and dates; a value is read when it is asked for.</summary>
/// <param name="Id">What tells it from another key, the same after the vault is read again.</param>
/// <param name="Project">Its project.</param>
/// <param name="Key">Its name.</param>
/// <param name="Environments">The environments it is in.</param>
/// <param name="InUseSince">When the value in use was set, or null when the project doesn't have the key.</param>
/// <param name="Others">What other copies have, the earliest first.</param>
public sealed record KeyWithOtherValues(string Id, string Project, string Key, IReadOnlyList<string> Environments, DateTimeOffset? InUseSince, IReadOnlyList<OtherValue> Others)
{
    /// <summary>Whether the project has the key.</summary>
    public bool IsHere => InUseSince is not null;
}

/// <summary>The keys another copy of the vault has other values for, and the person's choices. Only this knows how they were found.</summary>
public static class OtherValues
{
    /// <summary>Reads what waits for the person in every project.</summary>
    /// <param name="vault">The open vault.</param>
    /// <returns>The keys, by project, name and environment.</returns>
    public static IReadOnlyList<KeyWithOtherValues> Read(Vault vault)
    {
        ArgumentNullException.ThrowIfNull(vault);

        return
        [
            .. vault.EnvDifferences().GroupBy(IdOf, StringComparer.Ordinal).Select(same => new KeyWithOtherValues(
                    same.Key,
                    same.First().Project,
                    same.First().Key,
                    same.First().Environments,
                    same.First().Changed,
                    [.. same.OrderBy(each => each.EnvChangedAgain ?? each.EnvChanged).Select(each => new OtherValue(each.Print, each.EnvChanged, each.EnvChangedAgain, each.Kind == EnvDifferenceKind.Removed))]))
                .OrderBy(key => key.Project, StringComparer.Ordinal)
                .ThenBy(key => key.Key, StringComparer.Ordinal)
                .ThenBy(key => string.Join(' ', key.Environments), StringComparer.Ordinal),
        ];
    }

    /// <summary>The value in use, or null when the key isn't here.</summary>
    /// <param name="vault">The open vault.</param>
    /// <param name="key">One of <see cref="Read"/>.</param>
    /// <returns>The value.</returns>
    public static string? ReadInUse(Vault vault, KeyWithOtherValues key) =>
        Waiting(vault, key) is [{ Item: { } item, Field: { } field }, ..]
            ? key.Environments.Select(environment => ProjectTable.ReadValue(vault, key.Project, key.Key, environment)).FirstOrDefault(value => value is not null) ?? vault.ReadField(item, field)
            : null;

    /// <summary>One other value, or null for a removal and once it no longer waits.</summary>
    /// <param name="vault">The open vault.</param>
    /// <param name="key">One of <see cref="Read"/>.</param>
    /// <param name="other">One of its <see cref="KeyWithOtherValues.Others"/>.</param>
    /// <returns>The value.</returns>
    public static string? ReadOther(Vault vault, KeyWithOtherValues key, OtherValue other)
    {
        ArgumentNullException.ThrowIfNull(other);

        return Waiting(vault, key).Find(each => each.Print == other.Id) is { } found ? vault.ReadEnvDifferenceValue(found) : null;
    }

    /// <summary>Writes the person's choice for each key: one other value is used, or the one in use stays, and none is asked about again. The caller saves.</summary>
    /// <param name="vault">The open vault.</param>
    /// <param name="choices">Each key with the other value to use, or null to keep the one in use.</param>
    /// <returns>Whether each still waited as it was read. Nothing changes otherwise.</returns>
    public static bool Choose(Vault vault, IReadOnlyList<(KeyWithOtherValues Key, OtherValue? Use)> choices)
    {
        ArgumentNullException.ThrowIfNull(choices);

        var waiting = choices.Select(choice => (Found: Waiting(vault, choice.Key), choice.Key, choice.Use)).ToList();

        if (waiting.Exists(each => !each.Found.Select(found => found.Print).ToHashSet(StringComparer.Ordinal).SetEquals(each.Key.Others.Select(other => other.Id))))
        {
            return false;
        }

        foreach (var (found, _, use) in waiting)
        {
            vault.AnswerEnvDifferences(found, use is null ? null : found.Single(each => each.Print == use.Id));
        }

        return true;
    }

    private static List<EnvDifference> Waiting(Vault vault, KeyWithOtherValues key)
    {
        ArgumentNullException.ThrowIfNull(vault);
        ArgumentNullException.ThrowIfNull(key);

        return [.. vault.EnvDifferences().Where(difference => IdOf(difference) == key.Id)];
    }

    private static string IdOf(EnvDifference difference) => $"{difference.Home:N}/{difference.Key}";
}
