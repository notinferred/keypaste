using System.Windows.Input;

namespace Keypaste.Desktop.Presentation;

/// <summary>A row of a menu built from a list, as the menu item themes in <c>Theme/Controls/Menus.axaml</c> read it.</summary>
internal interface IMenuChoice
{
    /// <summary>What the row says.</summary>
    string Label { get; }

    /// <summary>What a screen reader says for it, where that is more than <see cref="Label"/>.</summary>
    string Spoken => Label;

    /// <summary>The icon before its words, or null for none.</summary>
    string? Icon => null;

    /// <summary>What choosing it runs.</summary>
    ICommand? Command { get; }

    /// <summary>What <see cref="Command"/> is given.</summary>
    object? Parameter => null;
}
