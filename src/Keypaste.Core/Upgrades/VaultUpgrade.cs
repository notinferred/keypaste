using System.Globalization;

namespace Keypaste.Core.Upgrades;

/// <summary>What <see cref="Vault.ConvertToCurrentFormat"/> changed in memory.</summary>
/// <param name="FormatUpgraded">Whether the vault held an earlier format version, or none.</param>
/// <param name="TokensRenamed">Fields whose retired type token became the type that replaced it.</param>
/// <param name="FieldsTyped">Fields without a type that were given one.</param>
/// <param name="VariablesSplit">Variables moved from a home item to an item of their own.</param>
/// <param name="HomeItemsRetired">Home items that went to the Trash, or were deleted with the Trash off.</param>
/// <param name="ReferencesFollowed">References to a moved variable pointed at its own item.</param>
internal sealed record VaultShapeChanges(bool FormatUpgraded, int TokensRenamed, int FieldsTyped, int VariablesSplit, int HomeItemsRetired, int ReferencesFollowed)
{
    /// <summary>Kind names keypaste 1.0.0 kept, on items or in smart groups, that were renamed.</summary>
    public int KindsRenamed { get; init; }

    /// <summary>Each variable moved.</summary>
    public IReadOnlyList<SplitVariable> Moved { get; init; } = [];

    /// <summary>Whether anything changed, the version included.</summary>
    public bool Changed => FormatUpgraded || TokensRenamed > 0 || KindsRenamed > 0 || FieldsTyped > 0 || VariablesSplit > 0 || HomeItemsRetired > 0 || ReferencesFollowed > 0;

    /// <summary>Whether a shape only an earlier format wrote was converted, which the person is told about.</summary>
    public bool ConvertedEarlierShapes => TokensRenamed > 0 || KindsRenamed > 0 || VariablesSplit > 0;
}

/// <summary>What one vault upgrade did, for its notice.</summary>
/// <param name="FieldsTyped">Fields given a type, a retired token's included.</param>
/// <param name="VariablesSplit">Project variables moved to items of their own.</param>
/// <param name="Backup">The copy of the vault from before the upgrade, or null when the save kept none.</param>
public sealed record VaultUpgradeReport(int FieldsTyped, int VariablesSplit, VaultBackup? Backup);

/// <summary>
/// The one-time step that brings a vault keypaste or another program wrote in an earlier shape to the current one (<see cref="VaultFormat"/>):
/// the app at each unlock and the command line whenever it holds the vault's claim run it before anything else reads the vault.
/// </summary>
/// <remarks>
/// <para>
/// It is idempotent and runs at every such open, since a keypaste 1.0.2 on another device or a conflicted copy merged in can bring an earlier
/// shape back: whatever it finds is converted and saved, and only the save that first writes the format version keeps a copy apart.
/// </para>
/// <para>
/// A command that may not write the vault reads one whose format is current as it is, an earlier shape another program brought back
/// read safely (an unknown token counts as Secret). One whose format is earlier and that holds a shape only an earlier keypaste wrote
/// must be converted first (<see cref="MustConvert"/>), and is refused where it can't be written.
/// </para>
/// </remarks>
public static class VaultUpgrade
{
    /// <summary>Whether a vault must be converted before it is read: an earlier format version holding a shape only an earlier keypaste wrote.</summary>
    /// <param name="vault">The open vault.</param>
    /// <returns>True when reading it unconverted would misread it.</returns>
    public static bool MustConvert(Vault vault)
    {
        ArgumentNullException.ThrowIfNull(vault);

        return vault.FormatVersion < VaultFormat.Current && vault.HoldsEarlierShapes();
    }

    /// <summary>
    /// Whether opening the vault makes its first upgrade from a keypaste before this one, which the person is asked about first: it holds an
    /// earlier format version, or none, and an earlier keypaste saved it or wrote a shape it converts. A vault only another program ever
    /// saved, such as KeePassXC, has no device on an earlier keypaste to warn of, and is upgraded without asking.
    /// </summary>
    /// <param name="vault">The open vault.</param>
    /// <returns>True before the first upgrade of a vault an earlier keypaste used.</returns>
    public static bool AsksFirst(Vault vault)
    {
        ArgumentNullException.ThrowIfNull(vault);

        return vault.FormatVersion < VaultFormat.Current && (vault.SaveCount is not null || vault.HoldsEarlierShapes());
    }

    /// <summary>Converts the vault to the current shape and saves it when anything changed.</summary>
    /// <param name="vault">A vault opened under its claim, before anything else reads or edits it.</param>
    /// <returns>What a person is told about, or null when the format was current and no earlier shape was found.</returns>
    /// <exception cref="VaultException">The save failed, such as for a file another program changed; the caller must not use the vault as converted.</exception>
    public static VaultUpgradeReport? Run(Vault vault)
    {
        ArgumentNullException.ThrowIfNull(vault);

        var changes = vault.ConvertToCurrentFormat();

        if (!changes.Changed)
        {
            return null;
        }

        vault.Save();

        return changes.FormatUpgraded || changes.ConvertedEarlierShapes
            ? new VaultUpgradeReport(changes.FieldsTyped + changes.TokensRenamed, changes.VariablesSplit, changes.FormatUpgraded ? vault.LastKept : null)
            : null;
    }
}

/// <summary>What the one notice after an upgrade says: a headline, a short line for each change, and the copy kept before it.</summary>
/// <param name="Headline">What happened and what to do first.</param>
/// <param name="Details">One short line for each change.</param>
/// <param name="Backup">The copy of the vault from before the upgrade, or null when none was kept.</param>
public sealed record UpgradeNoticeText(string Headline, IReadOnlyList<string> Details, string? Backup)
{
    /// <summary>The notice as a terminal prints it: the headline, each line indented under it, then where the copy is.</summary>
    public string Printed =>
        string.Join('\n', [Headline, .. Details.Select(detail => "  " + detail), .. Backup is { } path ? [$"  A copy from before the upgrade is at '{path}' for four weeks."] : Array.Empty<string>()]);
}

/// <summary>What keypaste says before and after the one-time upgrade, the same in the app and from a terminal.</summary>
public static class UpgradeNotice
{
    /// <summary>What to update first, so no device still on keypaste 1.0.2 decides by its old rules.</summary>
    public const string OldDevices =
        "Update keypaste on every device that uses this vault first: keypaste 1.0.2 and earlier don't know field types, and release private keys and one-time-code setup keys under their old rules.";

    /// <summary>What keypaste asks before upgrading a vault: what it does, where the copy goes, and to update every device first.</summary>
    /// <param name="vaultPath">The vault.</param>
    /// <returns>The words, before the question.</returns>
    public static string Ask(string vaultPath) =>
        "This vault needs a one-time upgrade to keypaste's new format: every field gets a type and each project variable becomes an item of its own. "
        + $"keypaste keeps a copy of the file first, in '{VaultBackups.DirectoryFor(vaultPath)}'. {OldDevices}";

    /// <summary>The notice after an upgrade.</summary>
    /// <param name="vault">What the vault upgrade did, or null when only this computer's agent rules were upgraded.</param>
    /// <param name="rulesReset">This computer's agent rules for this vault the upgrade dropped.</param>
    /// <returns>The notice, or null when there is nothing to say.</returns>
    public static UpgradeNoticeText? For(VaultUpgradeReport? vault, int rulesReset)
    {
        if (vault is null && rulesReset == 0)
        {
            return null;
        }

        List<string> details = [];

        if (vault is { FieldsTyped: > 0 } typed)
        {
            details.Add($"{Count(typed.FieldsTyped, "field")} got a type; check the guesses.");
        }

        if (vault is { VariablesSplit: > 0 } split)
        {
            details.Add($"{Count(split.VariablesSplit, "project variable")} moved to {(split.VariablesSplit == 1 ? "an item" : "items")} of {(split.VariablesSplit == 1 ? "its" : "their")} own.");
        }

        if (rulesReset > 0)
        {
            details.Add($"{Count(rulesReset, "agent rule")} on this computer {(rulesReset == 1 ? "was" : "were")} reset to the new defaults.");
        }

        return new UpgradeNoticeText(
            vault is null ? "keypaste reset this computer's agent rules to rules by field type." : "keypaste upgraded this vault; update keypaste on every device that uses it.",
            details,
            vault?.Backup?.Path);
    }

    private static string Count(int count, string noun) => string.Create(CultureInfo.InvariantCulture, $"{count} {noun}{(count == 1 ? string.Empty : "s")}");
}
