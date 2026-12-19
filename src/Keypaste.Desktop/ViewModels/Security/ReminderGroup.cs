namespace Keypaste.Desktop.ViewModels.Security;

/// <summary>The reminders of one reason, which their heading explains once.</summary>
/// <param name="Heading">The reason.</param>
/// <param name="Reason">What it means.</param>
/// <param name="Rows">Each item with it.</param>
internal sealed record ReminderGroup(string Heading, string Reason, IReadOnlyList<ReminderRow> Rows);
