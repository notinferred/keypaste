namespace Keypaste.Desktop.Presentation;

/// <summary>A paste asked for in a plain text box, for whoever reads the clipboard to say what becomes of it before the box holds any of it.</summary>
internal interface IBoxPaste
{
    /// <summary>Whether the paste would be all the box holds.</summary>
    bool ReplacesAll { get; }

    /// <summary>Whether the box takes lines.</summary>
    bool TakesLines { get; }

    /// <summary>What the box would hold with <paramref name="pasted"/> in place of its selection; the box is left as it is.</summary>
    string With(string pasted);

    /// <summary>Pastes <paramref name="pasted"/> into the box as typing it would, so undo takes it back.</summary>
    void Insert(string pasted);
}
