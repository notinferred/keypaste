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
    /// <summary>Whether anything changed, the version included.</summary>
    public bool Changed => FormatUpgraded || TokensRenamed > 0 || FieldsTyped > 0 || VariablesSplit > 0 || HomeItemsRetired > 0 || ReferencesFollowed > 0;

    /// <summary>Whether a shape only an earlier format wrote was converted, which the person is told about.</summary>
    public bool ConvertedEarlierShapes => TokensRenamed > 0 || VariablesSplit > 0;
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

/// <summary>The one notice after an upgrade, which the app shows and the command line prints.</summary>
public static class UpgradeNotice
{
    /// <summary>What it says to update first, so no device still on keypaste 1.0.2 decides by its old rules.</summary>
    public const string OldDevices =
        "Update keypaste on every device that uses this vault: keypaste 1.0.2 and earlier don't know field types, and release private keys and one-time-code setup keys under their old rules.";

    /// <summary>The notice: what changed, where the copy from before is, and the old-device warning.</summary>
    /// <param name="vault">What the vault upgrade did, or null when only this computer's agent rules were upgraded.</param>
    /// <param name="rulesReset">This computer's agent rules for this vault the upgrade dropped.</param>
    /// <returns>The text, or null when there is nothing to say.</returns>
    public static string? Text(VaultUpgradeReport? vault, int rulesReset)
    {
        if (vault is null && rulesReset == 0)
        {
            return null;
        }

        List<string> sentences = [vault is null ? "keypaste upgraded this computer's agent rules to rules by field type." : "keypaste upgraded this vault to its new format."];

        if (vault is { FieldsTyped: > 0 } typed)
        {
            sentences.Add(Invariant($"{Count(typed.FieldsTyped, "field")} got a type, guessed where keypaste couldn't tell; check the guesses in each item."));
        }

        if (vault is { VariablesSplit: > 0 } split)
        {
            sentences.Add(Invariant($"{Count(split.VariablesSplit, "project variable")} moved to {(split.VariablesSplit == 1 ? "an item" : "items")} of their own."));
        }

        if (rulesReset > 0)
        {
            sentences.Add(Invariant($"{Count(rulesReset, "agent rule")} on this computer {(rulesReset == 1 ? "was" : "were")} reset to the new defaults; Always block answers stay."));
        }

        if (vault?.Backup is { } backup)
        {
            sentences.Add($"A copy of the vault from before the upgrade is at '{backup.Path}' for four weeks.");
        }

        if (vault is not null)
        {
            sentences.Add(OldDevices);
        }

        return string.Join(' ', sentences);
    }

    private static string Count(int count, string noun) => string.Create(CultureInfo.InvariantCulture, $"{count} {noun}{(count == 1 ? string.Empty : "s")}");

    private static string Invariant(FormattableString text) => text.ToString(CultureInfo.InvariantCulture);
}
