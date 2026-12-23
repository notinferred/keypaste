using Keypaste.Core;

namespace Keypaste.Desktop.ViewModels.Items;

/// <summary>A field a paste goes into, in Edit or in New item, as <see cref="FieldPaste"/> asks of it.</summary>
internal interface IPastedField
{
    /// <summary>Whether <c>KEY=value</c> lines name the field: one being added that has no name yet.</summary>
    bool TakesEnvLines { get; }

    /// <summary>Whether its type still follows what is typed and pasted, until the person chooses one.</summary>
    bool FollowsValue { get; }

    /// <summary>The type its name and <paramref name="value"/> read as.</summary>
    FieldType Reads(string value);

    /// <summary>Guesses the type from the value it holds.</summary>
    void GuessType();

    /// <summary>Holds <paramref name="value"/> whole as a value of <paramref name="type"/>, which takes its lines.</summary>
    void Hold(string value, FieldType type);

    /// <summary>Keeps the value it holds, as <paramref name="type"/>, the person's own choice.</summary>
    void Keep(FieldType type);

    /// <summary>Becomes the pasted line: its name, its type and its value.</summary>
    /// <param name="line">The line.</param>
    /// <param name="typing">Whether the person is still in the field, so a plain value stays where they can type on.</param>
    void Take(PastedLine line, bool typing);
}
