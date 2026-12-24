using Keypaste.Desktop.Resources;

namespace Keypaste.Desktop.ViewModels.Security;

/// <summary>Whether a share link needs a passphrase too, and whose.</summary>
/// <param name="Words">What the menu says.</param>
/// <param name="Value">What the row says once chosen.</param>
internal sealed record SharePassphraseChoice(string Words, string Value)
{
    /// <summary>The link alone opens it.</summary>
    internal static readonly SharePassphraseChoice None = new(Strings.NoneWord, Strings.NoneWord);

    /// <summary>Six words keypaste generates.</summary>
    internal static readonly SharePassphraseChoice Generated = new(Strings.GenerateOne, Strings.GeneratedWord);

    /// <summary>The person's own.</summary>
    internal static readonly SharePassphraseChoice Typed = new(Strings.TypeYourOwnEllipsis, Strings.YourOwn);

    internal static readonly IReadOnlyList<SharePassphraseChoice> All = [None, Generated, Typed];
}
