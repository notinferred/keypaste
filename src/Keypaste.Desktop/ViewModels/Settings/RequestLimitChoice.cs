using Keypaste.Core.Approval;

namespace Keypaste.Desktop.ViewModels.Settings;

/// <summary>One choice of a limit on agents' requests.</summary>
/// <param name="Label">How it reads in the menu.</param>
/// <param name="Set">The limits with it chosen.</param>
internal sealed record RequestLimitChoice(string Label, Func<ApprovalLimits, ApprovalLimits> Set)
{
    public override string ToString() => Label;
}
