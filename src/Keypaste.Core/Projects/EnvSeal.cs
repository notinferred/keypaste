namespace Keypaste.Core.Projects;

/// <summary>
/// The seal a <c>.env.keypaste</c> ends with: an HMAC-SHA256 under its project's seal key over the format version, the key's ID,
/// the project's ID and every other line of the file, so a file keypaste or a teammate sealed loads, and any other edit does not.
/// </summary>
/// <remarks>
/// The lines are the file's after <see cref="SealedEnvFile"/> normalised them: strict UTF-8 without a leading byte order mark,
/// every line ending a line feed, trailing blank lines dropped and nothing else trimmed, so a checkout that turns line endings
/// into CRLF keeps the seal and a changed character anywhere breaks it. The MAC is the standard primitive, composed only.
/// </remarks>
public static class EnvSeal
{
    /// <summary>The one format version this keypaste writes and reads.</summary>
    public const string Version = "1";

    /// <summary>What the seal line starts with, a comment so dotenv tools ignore it.</summary>
    public const string Prefix = "# keypaste-seal:";

    /// <summary>How many bytes a seal key holds.</summary>
    public const int KeyBytes = 32;

    private const string _domain = "keypaste-env-seal";

    /// <summary>The MAC of a file's covered lines, as unpadded base64url.</summary>
    /// <param name="key">The project's seal key.</param>
    /// <param name="keyId">The key's ID, which the seal line names.</param>
    /// <param name="projectId">The project's ID, as the file's first line names it.</param>
    /// <param name="covered">Every line of the file but the seal line, normalised, header first.</param>
    /// <returns>The MAC.</returns>
    public static string Mac(ReadOnlySpan<byte> key, string keyId, string projectId, IReadOnlyList<string> covered)
    {
        ArgumentNullException.ThrowIfNull(keyId);
        ArgumentNullException.ThrowIfNull(projectId);
        ArgumentNullException.ThrowIfNull(covered);

        return Base64Url(HMACSHA256.HashData(key, Input(keyId, projectId, covered)));
    }

    /// <summary>Whether a seal's MAC is the one the key gives the covered lines, compared in fixed time.</summary>
    /// <param name="key">The project's seal key.</param>
    /// <param name="keyId">The key's ID.</param>
    /// <param name="projectId">The project's ID.</param>
    /// <param name="covered">The covered lines.</param>
    /// <param name="mac">The MAC the seal line carries.</param>
    /// <returns>True only for the MAC the key gives.</returns>
    public static bool Holds(ReadOnlySpan<byte> key, string keyId, string projectId, IReadOnlyList<string> covered, string mac)
    {
        ArgumentNullException.ThrowIfNull(mac);

        return CryptographicOperations.FixedTimeEquals(
            Encoding.ASCII.GetBytes(Mac(key, keyId, projectId, covered)),
            Encoding.ASCII.GetBytes(mac));
    }

    /// <summary>The seal line for covered lines under a key.</summary>
    /// <param name="key">The project's seal key.</param>
    /// <param name="keyId">The key's ID.</param>
    /// <param name="projectId">The project's ID.</param>
    /// <param name="covered">The covered lines.</param>
    /// <returns>The line, without its line feed.</returns>
    public static string Line(ReadOnlySpan<byte> key, string keyId, string projectId, IReadOnlyList<string> covered) =>
        $"{Prefix} {Version} {keyId} {Mac(key, keyId, projectId, covered)}";

    /// <summary>Whether a text has the shape of a MAC this format writes: 43 base64url characters, 32 bytes.</summary>
    internal static bool IsMacShaped(string text) =>
        text.Length == 43 && text.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_');

    private static byte[] Input(string keyId, string projectId, IReadOnlyList<string> covered)
    {
        var text = new StringBuilder($"{_domain}\n{Version}\n{keyId}\n{projectId}\n");

        foreach (var line in covered)
        {
            text.Append(line).Append('\n');
        }

        return new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true).GetBytes(text.ToString());
    }

    private static string Base64Url(byte[] bytes) =>
        Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
}
