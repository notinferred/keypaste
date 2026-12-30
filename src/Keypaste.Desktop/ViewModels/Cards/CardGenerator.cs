using Keypaste.Desktop.Clipboard;
using Keypaste.Desktop.Session;
using Keypaste.Desktop.ViewModels.Generator;

namespace Keypaste.Desktop.ViewModels.Cards;

/// <summary>What a card needs to open the generator beside the app.</summary>
/// <param name="Generators">The app's one generator window.</param>
/// <param name="Session">The request's vault, which keeps what is applied.</param>
/// <param name="Clipboard">The app's clipboard, which outlasts the card, or null while no vault is open.</param>
/// <param name="GiveBack">Brings the card forward again once the window has closed.</param>
internal sealed record CardGenerator(Generators Generators, AppVaultSession Session, Func<ClipboardCountdown?> Clipboard, Action GiveBack);
