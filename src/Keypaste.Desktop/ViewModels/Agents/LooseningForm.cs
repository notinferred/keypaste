using System.Windows.Input;

namespace Keypaste.Desktop.ViewModels.Agents;

/// <summary>
/// A change that gives agents more, put to the person as DESIGN's Confirmation form: a title naming the action, one boxed statement saying
/// exactly what it allows, the affected things, Cancel as the default and a button named for the action.
/// </summary>
/// <param name="Title">The action, asked.</param>
/// <param name="Statement">Exactly what it allows.</param>
/// <param name="Facts">What it covers.</param>
/// <param name="Action">The confirming button's words.</param>
/// <param name="Caption">Where the person undoes it.</param>
/// <param name="Confirm">Makes the change.</param>
/// <param name="Cancel">Drops it, leaving the rules as they are.</param>
internal sealed record LooseningForm(string Title, string Statement, IReadOnlyList<LooseningFact> Facts, string Action, string Caption, ICommand Confirm, ICommand Cancel)
{
    internal bool HasFacts => Facts.Count > 0;
}
