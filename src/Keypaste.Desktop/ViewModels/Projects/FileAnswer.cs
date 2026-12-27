namespace Keypaste.Desktop.ViewModels.Projects;

/// <summary>One answer to a question about a .env.</summary>
/// <param name="Words">What its button says.</param>
/// <param name="Give">Does it.</param>
/// <param name="IsFirst">Whether it is the one offered first.</param>
internal sealed record FileAnswer(string Words, IAsyncRelayCommand Give, bool IsFirst);
