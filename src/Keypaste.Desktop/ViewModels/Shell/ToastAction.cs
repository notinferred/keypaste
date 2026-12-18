namespace Keypaste.Desktop.ViewModels.Shell;

/// <summary>What a toast offers to do: its button's words, and what pressing it runs.</summary>
/// <param name="Label">The button's words.</param>
/// <param name="Run">What pressing it does.</param>
internal sealed record ToastAction(string Label, Action Run);
