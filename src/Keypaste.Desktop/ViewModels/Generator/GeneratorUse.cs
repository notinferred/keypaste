using Keypaste.Core.Browser;
using Keypaste.Desktop.Presentation;

namespace Keypaste.Desktop.ViewModels.Generator;

/// <summary>A place's request for a value.</summary>
/// <param name="Place">Where it goes.</param>
/// <param name="Apply">Takes the value applied where the place is still the one named, and says whether it did.</param>
internal sealed record GeneratorUse(GeneratorPlace Place, Func<SecretField, bool> Apply)
{
    /// <summary>The form's field, which stays the form's: a generated value it holds is the one the window starts with.</summary>
    internal SecretField? Target { get; init; }

    /// <summary>The form's settings, which a value generated there before was made with and Apply sets to the window's own.</summary>
    internal GeneratorViewModel? Choices { get; init; }

    /// <summary>The item's or the field's own settings, which replace the other choices in just that mode.</summary>
    internal SecretRecipe? Saved { get; init; }

    /// <summary>What the item remembers and Save replaces with the settings applied here, or null where Save leaves it.</summary>
    internal SecretRecipe? Replaced { get; init; }

    /// <summary>Whether a new password must start without URL punctuation.</summary>
    internal bool Database { get; init; }

    /// <summary>Whether a card asked, which stands beside the app rather than in it.</summary>
    internal bool FromCard { get; init; }

    /// <summary>The page that waits for the value in a browser, or null for a place in keypaste.</summary>
    internal PageGenerator? Page { get; init; }

    /// <summary>Whether the value leaves, applied or copied, only once the history holds it: a page or an agent's request may use it where keypaste never sees it again.</summary>
    internal bool WaitsForKeep => FromCard || Page is not null;

    /// <summary>Fills a form's own field, which goes only with its form and the window with it.</summary>
    internal static Func<SecretField, bool> Into(SecretField field) => value =>
    {
        field.TakeFrom(value);
        return true;
    };

    /// <summary>Told when the window goes without the value having been applied.</summary>
    internal Action? Dropped { get; init; }
}
