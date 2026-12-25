using Avalonia.Automation.Peers;
using Avalonia.Controls;

namespace Keypaste.Desktop.Views.Projects;

/// <summary>One heading of a project's table.</summary>
internal sealed class TableHeading : Border
{
    protected override AutomationPeer OnCreateAutomationPeer() => new TablePartPeer(this, AutomationControlType.HeaderItem);
}
