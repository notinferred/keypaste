using System.Diagnostics.CodeAnalysis;
using System.Globalization;

namespace Keypaste.Core.Projects;

/// <summary>How reading a <c>.env.keypaste</c>'s frame went.</summary>
public enum SealedEnvFileRead
{
    /// <summary>It has a header, and a seal line or none, in the shape this format allows.</summary>
    Read = 0,

    /// <summary>Its first line names no project, as a file written before the sealed format; nothing in it is sealed.</summary>
    NoHeader = 1,

    /// <summary>It can never be used as it is: too large, not UTF-8, a NUL, a second header, a seal not on its last line, or an unknown format.</summary>
    Refused = 2,
}

/// <summary>What checking a file's seal found.</summary>
public enum EnvSealCheck
{
    /// <summary>The seal holds under the project's current key, and the file is one keypaste can use.</summary>
    Verified = 0,

    /// <summary>The file has no seal line.</summary>
    Unsealed = 1,

    /// <summary>The seal names a key that is not the project's current one, as after Rotate seal key.</summary>
    OtherKey = 2,

    /// <summary>The seal does not hold: the file changed after it was sealed, or someone without the key sealed it.</summary>
    Broken = 3,

    /// <summary>The seal holds but a line cannot be used, such as a reference naming a stage or a vault item.</summary>
    Unusable = 4,

    /// <summary>The vault holds no project with the ID the file names.</summary>
    NoProject = 5,
}

/// <summary>
/// A <c>.env.keypaste</c> read only as far as its seal needs: the project ID its first line names, and the format version and key ID
/// its seal line names. Nothing else in it is read until <c>TryVerify</c> has checked the seal.
/// </summary>
/// <remarks>
/// <para>
/// The file is <c>[&lt;project&gt; id=&lt;project ID&gt;]</c>, then any references and literals, then
/// <c># keypaste-seal: 1 &lt;key ID&gt; &lt;MAC&gt;</c> as its last non-blank line, exactly once (<see cref="EnvSeal"/>). The name in the
/// header is a hint for people; the ID decides.
/// </para>
/// <para>
/// Nothing that could select or relax anything is read before the seal holds: no stage, vault or format choice comes from a file
/// keypaste has not verified, which is the lesson of tools that read a configuration's own trust settings before trusting it. A
/// version other than 1 is refused, never read in another way, and a file whose shape is ambiguous, with a second header, a seal
/// line anywhere but last, a NUL, or bytes that are not UTF-8, is refused rather than normalised into a meaning.
/// </para>
/// </remarks>
public sealed class SealedEnvFile
{
    private readonly IReadOnlyList<string> _covered;
    private readonly string? _mac;

    private SealedEnvFile(string projectId, string projectHint, string? keyId, string? mac, IReadOnlyList<string> covered)
    {
        ProjectId = projectId;
        ProjectHint = projectHint;
        KeyId = keyId;
        _mac = mac;
        _covered = covered;
    }

    /// <summary>The project ID the header names, which finds the project's record and key.</summary>
    public string ProjectId { get; }

    /// <summary>The project's name as the header spells it, sanitized: shown to people, never used to find anything.</summary>
    public string ProjectHint { get; }

    /// <summary>The ID of the key the seal line names, or null for a file with no seal line.</summary>
    public string? KeyId { get; }

    /// <summary>Whether the file has a seal line.</summary>
    [MemberNotNullWhen(true, nameof(KeyId))]
    public bool IsSealed => KeyId is not null;

    /// <summary>The seal line as written, for showing beside what changed, or null without one.</summary>
    public string? SealLine => KeyId is null ? null : $"{EnvSeal.Prefix} {EnvSeal.Version} {KeyId} {_mac}";

    /// <summary>The file as text with its line endings normalised and its seal line left out, for showing what changed; never parsed for meaning.</summary>
    public string ShownText => string.Join('\n', _covered);

    /// <summary>Reads a file's frame: its header and seal line, and nothing between them.</summary>
    /// <param name="bytes">The file's bytes.</param>
    /// <param name="file">The frame, when <see cref="SealedEnvFileRead.Read"/>.</param>
    /// <param name="problem">Why it was not read, in a sentence naming no line's text; otherwise empty.</param>
    /// <returns>What reading it found.</returns>
    public static SealedEnvFileRead TryRead(ReadOnlySpan<byte> bytes, out SealedEnvFile? file, out string problem)
    {
        file = null;

        if (!TryLines(bytes, out var lines, out problem))
        {
            return SealedEnvFileRead.Refused;
        }

        if (lines.Count > 0 && IsHeaderShaped(lines[0]) && !TryHeader(lines[0], out _, out _))
        {
            problem = "its first line is not in the form `[<project> id=<project ID>]`";
            return SealedEnvFileRead.Refused;
        }

        if (lines.Count == 0 || !TryHeader(lines[0], out var projectId, out var hint))
        {
            // Refused rather than read as an earlier file when a header sits further down, which would leave the reader to guess.
            if (lines.Skip(1).Any(IsHeaderShaped))
            {
                problem = "its project line is not its first line";
                return SealedEnvFileRead.Refused;
            }

            if (lines.Any(IsSealShaped))
            {
                problem = "it has a seal line but no project line first";
                return SealedEnvFileRead.Refused;
            }

            problem = "its first line names no project";
            return SealedEnvFileRead.NoHeader;
        }

        var last = lines.Count - 1;
        string? keyId = null;
        string? mac = null;
        var covered = lines;

        if (last > 0 && IsSealShaped(lines[last]))
        {
            if (!TrySeal(lines[last], out keyId, out mac, out problem))
            {
                return SealedEnvFileRead.Refused;
            }

            covered = lines.Take(last).ToList();
        }

        for (var i = 1; i < covered.Count; i++)
        {
            if (IsHeaderShaped(covered[i]))
            {
                problem = string.Create(CultureInfo.InvariantCulture, $"line {i + 1} is a second project line");
                return SealedEnvFileRead.Refused;
            }

            if (IsSealShaped(covered[i]))
            {
                problem = string.Create(CultureInfo.InvariantCulture, $"line {i + 1} is a seal line, which may only be the last line");
                return SealedEnvFileRead.Refused;
            }
        }

        file = new SealedEnvFile(projectId, hint, keyId, mac, covered);
        problem = string.Empty;
        return SealedEnvFileRead.Read;
    }

    /// <summary>Checks the seal under the current key of the project the file's ID names in a vault.</summary>
    /// <param name="vault">The open vault.</param>
    /// <param name="verified">The file's meaning, only for <see cref="EnvSealCheck.Verified"/>.</param>
    /// <param name="problem">Why it cannot be used, naming no value; otherwise empty.</param>
    /// <returns>What checking found.</returns>
    /// <remarks>A project with no seal key yet sealed nothing, so its file is as good as sealed by someone else.</remarks>
    public EnvSealCheck TryVerify(Vault vault, out VerifiedEnvFile? verified, out string problem)
    {
        ArgumentNullException.ThrowIfNull(vault);

        verified = null;

        if (ProjectRecords.FindById(vault, ProjectId) is not { } record)
        {
            problem = VerifiedEnvFile.NotInVault(ProjectId);
            return EnvSealCheck.NoProject;
        }

        if (ProjectSealKey.Current(vault, record) is not { } key)
        {
            problem = IsSealed ? "its project has no seal key in this vault, so this vault did not seal it" : "it has no seal";
            return IsSealed ? EnvSealCheck.Broken : EnvSealCheck.Unsealed;
        }

        return TryVerify(key.Key, key.Id, out verified, out problem);
    }

    /// <summary>Checks the seal under the project's current key and, only when it holds, reads the rest of the file.</summary>
    /// <param name="key">The project's current seal key.</param>
    /// <param name="currentKeyId">That key's ID.</param>
    /// <param name="verified">The file's meaning, only for <see cref="EnvSealCheck.Verified"/>.</param>
    /// <param name="problem">Why it cannot be used, naming no value; otherwise empty.</param>
    /// <returns>What checking found.</returns>
    public EnvSealCheck TryVerify(ReadOnlySpan<byte> key, string currentKeyId, out VerifiedEnvFile? verified, out string problem)
    {
        ArgumentNullException.ThrowIfNull(currentKeyId);

        verified = null;

        if (!IsSealed)
        {
            problem = "it has no seal";
            return EnvSealCheck.Unsealed;
        }

        if (!string.Equals(KeyId, currentKeyId, StringComparison.Ordinal))
        {
            problem = "it was sealed with an earlier seal key of its project";
            return EnvSealCheck.OtherKey;
        }

        if (!EnvSeal.Holds(key, KeyId, ProjectId, _covered, _mac!))
        {
            problem = "it changed after it was sealed";
            return EnvSealCheck.Broken;
        }

        return VerifiedEnvFile.TryRead(this, _covered, out verified, out problem) ? EnvSealCheck.Verified : EnvSealCheck.Unusable;
    }

    /// <summary>The file sealed anew under a key: its lines as they are, normalised, with the seal line for them.</summary>
    /// <param name="key">The project's current seal key.</param>
    /// <param name="keyId">That key's ID.</param>
    /// <returns>The file's text, ending in a line feed.</returns>
    /// <remarks>Only for the person's own Seal, Seal again or a rotation of the key; the lines are kept as they are, never read.</remarks>
    public string Resealed(ReadOnlySpan<byte> key, string keyId) => Compose(key, keyId, ProjectId, _covered);

    /// <summary>A new sealed file: the header for a project, the lines given, and the seal.</summary>
    /// <param name="key">The project's seal key.</param>
    /// <param name="keyId">That key's ID.</param>
    /// <param name="projectName">The project's name, the header's hint.</param>
    /// <param name="projectId">The project's ID.</param>
    /// <param name="lines">The lines under the header, such as references and literals, each without its line feed.</param>
    /// <returns>The file's text, ending in a line feed.</returns>
    public static string Write(ReadOnlySpan<byte> key, string keyId, string projectName, string projectId, IEnumerable<string> lines)
    {
        ArgumentNullException.ThrowIfNull(projectName);
        ArgumentNullException.ThrowIfNull(lines);

        return Compose(key, keyId, projectId, [Header(projectName, projectId), .. lines]);
    }

    /// <summary>A file's first line, naming its project.</summary>
    /// <param name="projectName">The project's name.</param>
    /// <param name="projectId">The project's ID.</param>
    /// <returns>The line, without its line feed.</returns>
    public static string Header(string projectName, string projectId) => $"[{projectName} id={projectId}]";

    private static string Compose(ReadOnlySpan<byte> key, string keyId, string projectId, IReadOnlyList<string> lines)
    {
        ArgumentNullException.ThrowIfNull(keyId);
        ArgumentNullException.ThrowIfNull(projectId);

        // Normalised as a reader will, so what is sealed is what a reader covers.
        var covered = Trimmed([.. lines.SelectMany(line => line.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n').Split('\n'))]);
        var text = new StringBuilder();

        foreach (var line in covered)
        {
            text.Append(line).Append('\n');
        }

        return text.Append(EnvSeal.Line(key, keyId, projectId, covered)).Append('\n').ToString();
    }

    /// <summary>The file's lines: strict UTF-8 within the size limit, no NUL, a leading byte order mark dropped, line endings normalised, trailing blank lines dropped.</summary>
    private static bool TryLines(ReadOnlySpan<byte> bytes, out List<string> lines, out string problem)
    {
        lines = [];

        if (bytes.Length > DotEnv.MaximumBytes)
        {
            problem = DotEnv.TooLargeError;
            return false;
        }

        if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF)
        {
            bytes = bytes[3..];
        }

        string text;

        try
        {
            text = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true).GetString(bytes);
        }
        catch (DecoderFallbackException)
        {
            problem = "the file is not valid UTF-8 text";
            return false;
        }

        if (text.Contains('\0', StringComparison.Ordinal))
        {
            problem = "the file holds a NUL character";
            return false;
        }

        lines = Trimmed(text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n').Split('\n'));
        problem = string.Empty;
        return true;
    }

    private static List<string> Trimmed(string[] lines)
    {
        var end = lines.Length;

        while (end > 0 && IsBlank(lines[end - 1]))
        {
            end--;
        }

        return [.. lines.Take(end)];
    }

    private static bool IsBlank(string line) => line.All(c => c is ' ' or '\t');

    private static bool IsHeaderShaped(string line)
    {
        var trimmed = line.Trim(' ', '\t');
        return trimmed.StartsWith('[', StringComparison.Ordinal) && trimmed.EndsWith(']', StringComparison.Ordinal);
    }

    private static bool IsSealShaped(string line) =>
        line.TrimStart(' ', '\t').StartsWith("# keypaste-seal", StringComparison.Ordinal);

    /// <summary>Reads <c>[&lt;name&gt; id=&lt;id&gt;]</c>, exactly, splitting at its last <c> id=</c>.</summary>
    private static bool TryHeader(string line, out string projectId, out string hint)
    {
        projectId = string.Empty;
        hint = string.Empty;

        if (line.Length < 3 || line[0] != '[' || line[^1] != ']')
        {
            return false;
        }

        var inside = line[1..^1];
        var split = inside.LastIndexOf(" id=", StringComparison.Ordinal);

        if (split <= 0 || !ProjectIds.IsValid(inside[(split + 4)..]))
        {
            return false;
        }

        projectId = inside[(split + 4)..];
        hint = EntryNameSanitizer.Sanitize(inside[..split]).Text;
        return true;
    }

    /// <summary>Reads <c># keypaste-seal: &lt;version&gt; &lt;key ID&gt; &lt;MAC&gt;</c>, the version first, so another version is refused before anything else on the line is read.</summary>
    private static bool TrySeal(string line, out string? keyId, out string? mac, out string problem)
    {
        keyId = null;
        mac = null;

        if (!line.StartsWith(EnvSeal.Prefix + " ", StringComparison.Ordinal))
        {
            problem = "its seal line is not in the form `# keypaste-seal: 1 <key ID> <MAC>`";
            return false;
        }

        var parts = line[(EnvSeal.Prefix.Length + 1)..].Split(' ');

        if (!string.Equals(parts[0], EnvSeal.Version, StringComparison.Ordinal))
        {
            problem = "its seal is in a format this keypaste does not read; a newer keypaste may have written it";
            return false;
        }

        if (parts.Length != 3 || !ProjectIds.IsValid(parts[1]) || !EnvSeal.IsMacShaped(parts[2]))
        {
            problem = "its seal line is not in the form `# keypaste-seal: 1 <key ID> <MAC>`";
            return false;
        }

        keyId = parts[1];
        mac = parts[2];
        problem = string.Empty;
        return true;
    }
}
