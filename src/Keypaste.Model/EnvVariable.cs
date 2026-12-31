namespace Keypaste.Model;

/// <summary>One environment variable read out of a vault.</summary>
/// <remarks>Its constructor is written out so it has no <c>Deconstruct</c>, which would hand its value out under a name no ban sees.</remarks>
public sealed record EnvVariable
{
    /// <summary>One variable.</summary>
    /// <param name="key">Its name.</param>
    /// <param name="value">Its value.</param>
    public EnvVariable(string key, string value) => (Key, Value) = (key, value);

    /// <summary>The variable's name, which is its field's.</summary>
    public string Key { get; init; }

    /// <summary>The variable's value; a File variable's content as base64, until it is served (<c>Launch.ServedFiles</c>).</summary>
    public string Value { get; init; }

    /// <summary>Whether it is a File variable: an item's attachment, which reaches a run as the path it is served at, never as its value.</summary>
    public bool IsFile { get; init; }

    /// <summary>Its name.</summary>
    /// <returns>Never a value.</returns>
    public override string ToString() => Key;
}
