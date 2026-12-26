using Keypaste.Desktop.ViewModels.Shell;

namespace Keypaste.Desktop.ViewModels.Projects;

/// <summary>What a save did to the .env files it reaches, as its notice says it.</summary>
/// <param name="Words">What happened to them.</param>
/// <param name="Settles">What settles a file that wasn't written, offered in place of Undo; null when every file was.</param>
internal sealed record SaveNote(string Words, ToastAction? Settles = null);
