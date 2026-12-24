using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using Keypaste.Core.Totp;

namespace Keypaste.Core;

/// <summary>
/// What a field's type lets leave the vault on a path no agent rule decides: a run's environment, a <c>{S:}</c> placeholder, a <c>kp://</c>
/// reference, auto-type, a share, a project's export or <c>.env</c> copy, and the person's own terminal.
/// </summary>
/// <remarks>
/// The release form holds there as it does for an agent: a one-time code gives only its current code, a Private key and a Passkey nothing, except that the
/// person's own <c>keypaste run</c> and shell hook get a Private key as stored, a
/// File nothing but to a run, which is served it from memory, and a Reference its source's value under the source's type, never its own text. A setup key, a Private key or a Passkey leaves as stored only to an agent
/// under a rule naming it that the person confirmed in the app.
/// </remarks>
public static class FieldRelease
{
    /// <summary>Whether a field of this type can leave on such a path at all.</summary>
    /// <param name="type">The field's type.</param>
    /// <returns>True for a type released as its value or as a current code; false for a Private key, a Passkey, a File and a Reference.</returns>
    public static bool Reaches(FieldType type) =>
        type is not (FieldType.File or FieldType.Reference) && FieldTypes.Of(type).Release is ReleaseForm.Value or ReleaseForm.CurrentCode;

    /// <summary>Whether a field of this type can reach a run: as <see cref="Reaches"/> says, and a File, which the run is served from memory (law 4).</summary>
    /// <param name="type">The field's type.</param>
    /// <returns>True for a type <see cref="Reaches"/> accepts and for a File.</returns>
    public static bool ReachesRun(FieldType type) => type == FieldType.File || Reaches(type);

    /// <summary>Whether a field of this type can go into a command's environment as text.</summary>
    /// <param name="type">The field's type.</param>
    /// <param name="toPerson">Whether the command is the person's own, by <c>keypaste run</c> or the shell hook, which gets a Private key like any other value; an agent's never does here.</param>
    /// <returns>True for a type <see cref="Reaches"/> accepts, and for a Private key in the person's own command.</returns>
    internal static bool ReachesEnvironment(FieldType type, bool toPerson) => Reaches(type) || (toPerson && type == FieldType.PrivateKey);

    /// <summary>What a field gives on such a path: its value, or the current code computed from its setup key.</summary>
    /// <param name="type">The field's type.</param>
    /// <param name="field">The field's name, which a setup key's settings may be read under.</param>
    /// <param name="stored">The value as stored.</param>
    /// <param name="now">The moment a current code is computed for.</param>
    /// <param name="given">What it gives, when it gives anything.</param>
    /// <param name="refusal">Why it gives nothing, otherwise empty, naming no value.</param>
    /// <returns>Whether it gives anything.</returns>
    public static bool TryGive(FieldType type, string field, string stored, DateTimeOffset now, [NotNullWhen(true)] out string? given, out string refusal)
    {
        ArgumentNullException.ThrowIfNull(field);
        ArgumentNullException.ThrowIfNull(stored);

        given = null;

        if (!Reaches(type))
        {
            refusal = Refusal(type);
            return false;
        }

        if (FieldTypes.Of(type).Release == ReleaseForm.Value)
        {
            given = stored;
            refusal = string.Empty;
            return true;
        }

        using var spec = TotpSpec.FromField(stored, field, out var unread);

        if (spec is null)
        {
            refusal = $"is a one-time code keypaste cannot compute{(unread is { Length: > 0 } ? $": {unread}" : string.Empty)}";
            return false;
        }

        given = spec.Code(now).Value;
        refusal = string.Empty;
        return true;
    }

    /// <summary>
    /// What a field gives a run's environment: <see cref="TryGive"/>'s release, written in its type's environment form, a Checkbox as
    /// <c>true</c> or <c>false</c> and a Date as <c>yyyy-MM-dd</c>.
    /// </summary>
    /// <param name="type">The field's type.</param>
    /// <param name="field">The field's name.</param>
    /// <param name="stored">The value as stored, its placeholders already filled.</param>
    /// <param name="now">The moment a current code is computed for.</param>
    /// <param name="given">What the environment receives, when it receives anything.</param>
    /// <param name="refusal">Why it receives nothing, otherwise empty, naming no value.</param>
    /// <param name="toPerson">Whether the command is the person's own (<see cref="ReachesEnvironment"/>).</param>
    /// <returns>Whether it receives anything.</returns>
    public static bool TryGiveToEnvironment(FieldType type, string field, string stored, DateTimeOffset now, [NotNullWhen(true)] out string? given, out string refusal, bool toPerson = false)
    {
        ArgumentNullException.ThrowIfNull(stored);

        if (!Reaches(type) && ReachesEnvironment(type, toPerson))
        {
            (given, refusal) = (stored, string.Empty);
            return true;
        }

        if (!TryGive(type, field, stored, now, out given, out refusal))
        {
            return false;
        }

        switch (type)
        {
            // An empty value stays empty, as every path gives it.
            case FieldType.Checkbox when given.Length > 0:
                given = FieldTypes.Checkbox(FieldTypes.IsChecked(given));
                return true;

            case FieldType.Date when given.Length > 0:
                if (FieldTypes.TryReadDate(given.Trim(), out var date))
                {
                    given = date.ToString(FieldTypes.DateFormat, CultureInfo.InvariantCulture);
                    return true;
                }

                given = null;
                refusal = $"is a date keypaste cannot read as {FieldTypes.DateFormat}";
                return false;

            default:
                return true;
        }
    }

    /// <summary>Why a field of a type that never leaves on such a path gave nothing, completing a sentence that names the field.</summary>
    /// <param name="type">The field's type.</param>
    /// <returns>Such as <c>is a private key, which keypaste never releases as stored</c>.</returns>
    public static string Refusal(FieldType type) => type switch
    {
        FieldType.File => "is a file, which keypaste serves only to a run, or gives an agent that asks for it",
        FieldType.Reference => "is a reference keypaste could not follow to a value",
        _ => $"is a {FieldTypes.Word(type)}, which keypaste never releases as stored",
    };

    /// <summary>
    /// What a field of this type gives the person's own terminal, which opened the vault itself: its type's release form, or its value where
    /// a rule for Every agent naming the type, which only the app sets with a confirmation, gives more than nothing.
    /// </summary>
    /// <param name="vault">The vault the terminal opened.</param>
    /// <param name="keypasteHome">The <c>KEYPASTE_HOME</c> override, or null.</param>
    /// <param name="vaultPath">The vault's file.</param>
    /// <param name="type">The field's type.</param>
    /// <returns>The release form; a rule file that cannot be read or whose seal does not hold loosens nothing (law 7).</returns>
    public static ReleaseForm ForTerminal(Vault vault, string? keypasteHome, string vaultPath, FieldType type)
    {
        ArgumentNullException.ThrowIfNull(vault);
        ArgumentNullException.ThrowIfNull(vaultPath);

        var release = FieldTypes.Of(type).Release;

        if (release == ReleaseForm.Value)
        {
            return release;
        }

        var rules = Terminal(vault, keypasteHome, vaultPath);

        return rules.TryRead(out var read, out _) && rules.Ignored is null && read.Decide(null, null, string.Empty, type, []) is { Target.NamedOnly: true, Rule: not Agents.AccessRule.Block } loosened
            ? loosened.Release
            : release;
    }

    /// <summary>
    /// What a field whose whole value is a reference gives the person's own terminal: its source's value as <see cref="ForTerminal(Vault, string?, string, FieldType)"/>
    /// releases the source's type, the source's own placeholders filled in, or a one-time code's current code; never the reference's text.
    /// </summary>
    /// <param name="vault">The vault the terminal opened.</param>
    /// <param name="keypasteHome">The <c>KEYPASTE_HOME</c> override, or null.</param>
    /// <param name="vaultPath">The vault's file.</param>
    /// <param name="followed">Where the reference led.</param>
    /// <param name="now">The moment a current code is computed for.</param>
    /// <param name="refusal">Why it gives nothing, completing a sentence that names the referring field, otherwise empty.</param>
    /// <returns>What it gives, or null.</returns>
    public static string? ForTerminal(Vault vault, string? keypasteHome, string vaultPath, FollowedReference followed, DateTimeOffset now, out string refusal)
    {
        ArgumentNullException.ThrowIfNull(vault);
        ArgumentNullException.ThrowIfNull(followed);

        if (followed.Refusal is { } why)
        {
            refusal = why;
            return null;
        }

        var type = followed.Type;
        var release = ForTerminal(vault, keypasteHome, vaultPath, type);

        // A setup key, a Private key or a Passkey a confirmed rule loosens leaves as stored, as it does when asked for directly.
        if (release == ReleaseForm.Value && FieldTypes.Of(type).Release != ReleaseForm.Value)
        {
            refusal = string.Empty;
            return followed.Value;
        }

        var fill = EnvResolution.Through(followed, now);
        refusal = fill.Refusal ?? string.Empty;
        return fill.Value;
    }

    /// <summary>
    /// Reads, for a terminal that opened the vault itself, the field types this computer recorded, so its runs, exports, placeholders and
    /// reads decide a field by the stricter of the type stored and the type recorded; a terminal writes no record.
    /// </summary>
    /// <param name="vault">The vault the terminal opened.</param>
    /// <param name="keypasteHome">The <c>KEYPASTE_HOME</c> override, or null.</param>
    /// <param name="vaultPath">The vault's file.</param>
    public static void ReadRecordedTypes(Vault vault, string? keypasteHome, string vaultPath)
    {
        ArgumentNullException.ThrowIfNull(vault);
        ArgumentNullException.ThrowIfNull(vaultPath);

        _ = Terminal(vault, keypasteHome, vaultPath).TryRead(out _, out _);
    }

    private static Agents.SealedAgentRules Terminal(Vault vault, string? keypasteHome, string vaultPath) =>
        new(
            Agents.AgentRulesFile.For(keypasteHome, Home.VaultIdentity.Of(Home.KeypasteHome.Resolve(keypasteHome), vaultPath)),
            () => vault,
            _ => new Agents.AgentSave(Agents.AgentSaveOutcome.Refused, "a terminal writes no rules"));
}
