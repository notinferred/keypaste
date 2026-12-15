namespace Keypaste.Core.Upgrades;

/// <summary>
/// The field-type tokens builds before Secret and Note wrote, which the vault upgrade rewrites as the types that replaced them; nothing
/// else reads them, so a field another device writes with one counts as Secret until the next upgrade, and nothing writes them.
/// </summary>
internal static class FieldTokenUpgrade
{
    /// <summary>Reads a retired token.</summary>
    /// <param name="token">The token as stored.</param>
    /// <param name="type">The type that replaced it: <c>hidden</c> is <see cref="FieldType.Secret"/>, <c>multiline</c> <see cref="FieldType.Note"/>.</param>
    /// <returns>Whether it is a retired token.</returns>
    internal static bool TryRead(string? token, out FieldType type)
    {
        (bool retired, type) = token switch
        {
            "hidden" => (true, FieldType.Secret),
            "multiline" => (true, FieldType.Note),
            _ => (false, default),
        };

        return retired;
    }
}
