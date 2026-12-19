
namespace Keypaste.Desktop.ViewModels.Cards;

/// <summary>Which part of a value prompt is on the card.</summary>
internal enum ValuePromptStep
{
    /// <summary>The value, with Use once as the primary.</summary>
    Value = 0,

    /// <summary>Save as a field…: which item keeps it.</summary>
    Save = 1,

    /// <summary>Link to a project variable…: which item that already holds it joins the stage.</summary>
    Link = 2,
}
