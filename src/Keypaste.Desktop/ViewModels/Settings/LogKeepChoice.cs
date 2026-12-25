using Keypaste.Core.Audit;

namespace Keypaste.Desktop.ViewModels.Settings;

/// <summary>One offered period the agent log is kept for.</summary>
/// <param name="Days">The value written to <c>app.toml</c>, <see cref="AuditRetention.Forever"/> for forever.</param>
/// <param name="Label">How it reads in the list.</param>
internal sealed record LogKeepChoice(int Days, string Label);
