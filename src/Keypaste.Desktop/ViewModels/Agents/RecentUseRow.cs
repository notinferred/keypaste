using Keypaste.Desktop.ViewModels.Security;

namespace Keypaste.Desktop.ViewModels.Agents;

/// <summary>Something an agent did lately, as its page's Recent use lists it (A50): the activity log's sentence for it, and when.</summary>
/// <param name="Row">The activity log's row for the record.</param>
/// <param name="When">How long ago it was.</param>
internal sealed record RecentUseRow(LogRow Row, string When);
