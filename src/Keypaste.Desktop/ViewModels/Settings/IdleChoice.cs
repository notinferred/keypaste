namespace Keypaste.Desktop.ViewModels.Settings;

/// <summary>One offered length of time: before the idle lock, a clear of a copied value or a hide of a revealed one.</summary>
/// <param name="Seconds">The value written to <c>app.toml</c>.</param>
/// <param name="Label">How it reads in the list.</param>
internal sealed record IdleChoice(int Seconds, string Label);
