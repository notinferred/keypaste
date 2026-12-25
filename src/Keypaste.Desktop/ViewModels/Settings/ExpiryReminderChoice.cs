namespace Keypaste.Desktop.ViewModels.Settings;

/// <summary>One offered number of days before an item expires that Recommendations lists it.</summary>
/// <param name="Days">The value written to <c>app.toml</c>, 0 for off.</param>
/// <param name="Label">How it reads in the list.</param>
internal sealed record ExpiryReminderChoice(int Days, string Label);
