namespace Keypaste.Core.Approval;

/// <summary>
/// One field released after approval or under a rule that permits it.
/// </summary>
/// <remarks>
/// <para>
/// Returning just the requested field prevents the caller from serializing any other fields of the same item.
/// </para>
/// <para>
/// The value is held in a <see cref="SecretBuffer"/> so it can be zeroed once the reply is written.
/// The honest limit is the one <see cref="SecretBuffer"/> already states: the value reached this
/// type as a <see cref="string"/> out of <see cref="VaultEntry"/>, and that copy cannot be
/// cleared. This narrows the window; it is not in-memory secrecy, and docs/security-model.md says so.
/// </para>
/// </remarks>
public sealed class ReleasedField : IDisposable
{
    private readonly SecretBuffer _value = new();

    /// <summary>Holds one field value under the name it was asked for.</summary>
    /// <param name="field">The field name the agent requested, such as <c>password</c>.</param>
    /// <param name="value">The characters of that field, copied into a clearable buffer.</param>
    /// <exception cref="ArgumentNullException"><paramref name="field"/> is null.</exception>
    public ReleasedField(string field, ReadOnlySpan<char> value)
    {
        ArgumentNullException.ThrowIfNull(field);

        Field = field;
        _value.Append(value);
    }

    /// <summary>The field name that was asked for.</summary>
    public string Field { get; }

    /// <summary>How long the value stays current: a TOTP code's time left in its period, or null for a field, which does not change with time.</summary>
    public TimeSpan? CurrentFor { get; init; }

    /// <summary>The released characters, or empty once this has been disposed.</summary>
    public ReadOnlySpan<char> Value => _value.Value;

    /// <summary>How many characters were released.</summary>
    public int Length => _value.Length;

    /// <summary>
    /// Whether the backing storage holds nothing but zeroes. A test hook, for the same reason
    /// <see cref="SecretBuffer.IsZeroed"/> is one: expiry has to be assertable rather than assumed.
    /// </summary>
    public bool IsZeroed => _value.IsZeroed;

    /// <inheritdoc/>
    public void Dispose() => _value.Dispose();
}
