using System.Globalization;
using System.Runtime.InteropServices;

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

    /// <summary>Records written or removed of what a home item holds since its split (<see cref="EnvDifference"/>).</summary>
    public int EnvRecorded { get; init; }

    /// <summary>Whether another copy's Trash became this one's.</summary>
    public bool TrashAdopted { get; init; }

    /// <summary>Whether anything changed, the version included.</summary>
    public bool Changed => FormatUpgraded || TrashAdopted || EnvRecorded > 0 || TokensRenamed > 0 || KindsRenamed > 0 || FieldsTyped > 0 || VariablesSplit > 0 || HomeItemsRetired > 0 || ReferencesFollowed > 0;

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
/// A command that may not write the vault checks what another program brought back in memory (<see cref="CheckInMemory"/>), so it reads what an
/// unlock would leave. One whose format is earlier and that holds a shape only an earlier keypaste wrote
/// must be converted first (<see cref="MustConvert"/>), in memory where the file is read-only, and is refused where another keypaste holds it.
/// </para>
/// </remarks>
public static class VaultUpgrade
{
    /// <summary>
    /// Told of every error nobody expected while a vault is converted or its upgrade saved, whatever asked for it, and says whether it kept a
    /// report. One for the process, as the hooks for an error nothing caught are; null where nothing keeps reports, as in the command line.
    /// </summary>
    public static Func<Exception, bool>? Unexpected { get; set; }

    /// <summary>Whether a vault must be converted before it is read: an earlier format version holding a shape only an earlier keypaste wrote.</summary>
    /// <param name="vault">The open vault.</param>
    /// <returns>True when reading it unconverted would misread it.</returns>
    public static bool MustConvert(Vault vault)
    {
        ArgumentNullException.ThrowIfNull(vault);

        return Checked(() => vault.FormatVersion < VaultFormat.Current && vault.HoldsEarlierShapes());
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

        return Checked(() => vault.FormatVersion < VaultFormat.Current && (vault.SaveCount is not null || vault.HoldsEarlierShapes()));
    }

    /// <summary>Converts the vault to the current shape and saves it when anything changed.</summary>
    /// <param name="vault">A vault opened under its claim, before anything else reads or edits it.</param>
    /// <returns>What a person is told about, or null when the format was current and no earlier shape was found, or the file is read-only.</returns>
    /// <remarks>A read-only file is left as it is and the vault is answered from the conversion in memory (<see cref="ConvertInMemory"/>).</remarks>
    /// <exception cref="VaultUpgradeException">The conversion failed unexpectedly and nothing was saved.</exception>
    /// <exception cref="VaultException">The save failed, such as for a file another program changed; the caller must not use the vault as converted.</exception>
    public static VaultUpgradeReport? Run(Vault vault)
    {
        ArgumentNullException.ThrowIfNull(vault);

        if (VaultWriteBlocks.Of(vault.Path) is not null)
        {
            ConvertInMemory(vault);
            return null;
        }

        var changes = vault.ConvertToCurrentFormat();

        if (!changes.Changed)
        {
            return null;
        }

        Save(vault);

        return changes.FormatUpgraded || changes.ConvertedEarlierShapes
            ? new VaultUpgradeReport(changes.FieldsTyped + changes.TokensRenamed, changes.VariablesSplit, changes.FormatUpgraded ? vault.LastKept : null)
            : null;
    }

    /// <summary>
    /// Makes the check of every unlock on a vault upgraded before and opened to read, without a save. One never upgraded is read as it is, or
    /// needs the upgrade first (<see cref="MustConvert"/>).
    /// </summary>
    /// <param name="vault">A vault just opened, before anything else reads it.</param>
    internal static void CheckInMemory(Vault vault)
    {
        if (vault.WasUpgraded() && !MustConvert(vault) && vault.ConvertToCurrentFormat().Changed)
        {
            vault.KeepConversionInMemory(asksFirst: false);
        }
    }

    /// <summary>
    /// Converts a vault whose file keypaste leaves as it is, without a save: every field gets the type a saved upgrade would give it, so
    /// each answer read from the vault is the one an upgraded file would give.
    /// </summary>
    /// <param name="vault">A vault just opened, before anything else reads it.</param>
    public static void ConvertInMemory(Vault vault)
    {
        ArgumentNullException.ThrowIfNull(vault);

        var asksFirst = AsksFirst(vault);

        if (vault.ConvertToCurrentFormat().Changed)
        {
            vault.KeepConversionInMemory(asksFirst);
        }
    }

    /// <summary>Does one part of an upgrade, and raises what it throws unexpectedly as a <see cref="VaultUpgradeException"/>; a refusal, a vault closed meanwhile and memory running out pass as they are.</summary>
    /// <param name="part">The part.</param>
    /// <exception cref="VaultUpgradeException">It failed unexpectedly, having written nothing.</exception>
    internal static T Checked<T>(Func<T> part)
    {
        try
        {
            return part();
        }
        catch (Exception ex) when (ex is not VaultException && IsUnexpected(ex))
        {
            throw Stopped(ex, isFileUnchanged: true);
        }
    }

    /// <summary>Saves the upgrade. A save words whatever stopped it as a failure to save, so what did tells one that could not write from an error nobody expected.</summary>
    private static void Save(Vault vault)
    {
        try
        {
            vault.Save();
        }
        catch (Exception ex) when (ex.GetBaseException() is var cause && IsUnexpected(cause) && cause is not (VaultException or IOException or UnauthorizedAccessException or NotSupportedException or ExternalException))
        {
            throw Stopped(ex.GetBaseException(), isFileUnchanged: false);
        }
    }

    private static VaultUpgradeException Stopped(Exception cause, bool isFileUnchanged) => new(cause, isFileUnchanged) { IsReported = Unexpected?.Invoke(cause) == true };

    private static bool IsUnexpected(Exception ex) => ex is not (ObjectDisposedException or OutOfMemoryException);
}

/// <summary>Raised when upgrading a vault failed in a way keypaste doesn't expect, so the caller must not use the vault it opened.</summary>
public sealed class VaultUpgradeException : VaultException
{
    private const string _text = "keypaste couldn't upgrade this vault.";

    /// <summary>Creates the exception.</summary>
    public VaultUpgradeException()
        : base(_text)
    {
    }

    /// <summary>Creates the exception with a message.</summary>
    /// <param name="message">A description of the failure.</param>
    public VaultUpgradeException(string message)
        : base(message)
    {
    }

    /// <summary>Creates the exception with a message and cause.</summary>
    /// <param name="message">A description of the failure.</param>
    /// <param name="innerException">The underlying failure.</param>
    public VaultUpgradeException(string message, Exception innerException)
        : base(message, innerException)
    {
    }

    /// <summary>Creates the exception for what stopped the upgrade, naming its type and where it was thrown but not its message, which can hold what the vault holds.</summary>
    /// <param name="cause">What the upgrade threw.</param>
    /// <param name="isFileUnchanged">Whether it stopped before anything was written.</param>
    internal VaultUpgradeException(Exception cause, bool isFileUnchanged)
        : base($"{_text}{(isFileUnchanged ? " The file wasn't changed." : string.Empty)} The error: {cause.GetType().Name}{cause.StackTrace?.Split('\n')[0].TrimEnd().Split(" in ")[0].Replace("   at ", " at ", StringComparison.Ordinal)}.", cause) => IsFileUnchanged = isFileUnchanged;

    /// <summary>Whether the upgrade is known to have stopped before anything was written.</summary>
    public bool IsFileUnchanged { get; }

    /// <summary>Whether a report of it was kept (<see cref="VaultUpgrade.Unexpected"/>).</summary>
    public bool IsReported { get; internal init; }
}

/// <summary>What keypaste asks before the one-time upgrade, in the app and from a terminal, and what a terminal says after it; the app says that in its own words.</summary>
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

    /// <summary>What a terminal prints after an upgrade: a headline, a line indented under it for each change, then where the copy from before it is.</summary>
    /// <param name="vault">What the upgrade did.</param>
    /// <returns>The lines.</returns>
    public static string Printed(VaultUpgradeReport vault)
    {
        ArgumentNullException.ThrowIfNull(vault);

        List<string> lines = ["keypaste upgraded this vault; update keypaste on every device that uses it."];

        if (vault.FieldsTyped > 0)
        {
            lines.Add($"  {Count(vault.FieldsTyped, "field")} got a type; check the guesses.");
        }

        if (vault.VariablesSplit > 0)
        {
            lines.Add($"  {Count(vault.VariablesSplit, "project variable")} moved to {(vault.VariablesSplit == 1 ? "an item" : "items")} of {(vault.VariablesSplit == 1 ? "its" : "their")} own.");
        }

        if (vault.Backup is { } kept)
        {
            lines.Add($"  A copy from before the upgrade is at '{kept.Path}' for four weeks.");
        }

        return string.Join('\n', lines);
    }

    /// <summary>What a terminal says, in one line, when another copy of the vault changed old <c>.env</c> items: each key by its project, never a value.</summary>
    /// <param name="differences">The changes to tell of (<see cref="DismissedEnvChanges.Without"/>), at least one.</param>
    /// <returns>The line.</returns>
    public static string Waiting(IReadOnlyList<EnvDifference> differences)
    {
        ArgumentNullException.ThrowIfNull(differences);

        var projects = differences.GroupBy(difference => difference.Project, difference => Named(difference.Key), StringComparer.Ordinal)
            .Select(project => (Name: Named(project.Key), Keys: project.Distinct(StringComparer.Ordinal).ToList())).ToList();
        return $"another copy of this vault changed {Count(projects.Sum(project => project.Keys.Count), "key")} here: "
            + string.Join("; ", projects.Select(project => $"{string.Join(", ", project.Keys)} in {project.Name}"))
            + ". keypaste keeps its own values. Update keypaste on your other computers.";
    }

    private static string Named(string name) => EntryNameSanitizer.Sanitize(name).Text;

    private static string Count(int count, string noun) => string.Create(CultureInfo.InvariantCulture, $"{count} {noun}{(count == 1 ? string.Empty : "s")}");
}
