namespace Keypaste.Core;

/// <summary>Where one field's value came from, as its item records it, while the value is still the one it was given. Holds no value.</summary>
/// <param name="Field">The field, as KeePass names it: <c>Password</c> for an item's password.</param>
/// <param name="Kind">What kind of origin: <see cref="Supplied"/> for a value an agent handed over.</param>
/// <param name="By">Who it came from: the agent's name, or the name it gave itself when it has none.</param>
/// <param name="On">The day it was saved, on the saving computer's calendar.</param>
public sealed record FieldOrigin(string Field, string Kind, string By, DateOnly On)
{
    /// <summary>The kind of a value an agent handed over, which a model has seen.</summary>
    public const string Supplied = "supplied";

    /// <summary>The line Details shows for it, until the value changes.</summary>
    public string Shown => $"Supplied by {EntryNameSanitizer.Sanitize(By).Text} on {On.ToString("d MMM yyyy", System.Globalization.CultureInfo.InvariantCulture)}; rotate it";
}
