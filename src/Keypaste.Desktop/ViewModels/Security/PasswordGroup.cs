namespace Keypaste.Desktop.ViewModels.Security;

/// <summary>The password findings of one problem, which their heading explains once.</summary>
/// <param name="Heading">The problem.</param>
/// <param name="Reason">Why it is one.</param>
/// <param name="Rows">Each item with it.</param>
internal sealed record PasswordGroup(string Heading, string Reason, IReadOnlyList<PasswordRow> Rows);
