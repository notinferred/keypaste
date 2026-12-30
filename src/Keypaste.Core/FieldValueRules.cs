namespace Keypaste.Core;

/// <summary>Checks a value before it is written as a field of the given type.</summary>
public static class FieldValueRules
{
    /// <summary>Why a value does not fit the type given to a new field, naming no value: a Date that is not one, a Checkbox that is neither, a one-time code keypaste cannot compute.</summary>
    /// <param name="type">The type given.</param>
    /// <param name="field">The field's name, which a one-time code's settings may be read under.</param>
    /// <param name="value">The value.</param>
    /// <returns>The words completing "the value …", or null when it fits.</returns>
    public static string? Unfit(FieldType type, string field, string value)
    {
        ArgumentNullException.ThrowIfNull(field);
        ArgumentNullException.ThrowIfNull(value);

        switch (type)
        {
            case FieldType.Date when !FieldTypes.TryReadDate(value, out _):
                return $"is not a date written {FieldTypes.DateFormat}";
            case FieldType.Checkbox when !value.Trim().Equals("true", StringComparison.OrdinalIgnoreCase) && !value.Trim().Equals("false", StringComparison.OrdinalIgnoreCase):
                return "is not true or false";
            case FieldType.Reference when !FieldReferences.IsReference(value):
                return "is not a whole reference: {REF:<T|U|P|A|N>@I:<UUID>} or kp:///<group>/<title>?id=<UUID>#<field>";
            case FieldType.OneTimeCode:
                using (var spec = Totp.TotpSpec.FromField(value, field, out var unread))
                {
                    return spec is null ? $"is not a one-time code's setup key{(unread is { Length: > 0 } ? $": {unread}" : string.Empty)}" : null;
                }

            default:
                return null;
        }
    }
}
