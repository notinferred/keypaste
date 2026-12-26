using Avalonia.Automation.Peers;
using Avalonia.Controls;

namespace Keypaste.Desktop.Views.Projects;

/// <summary>How a part of a project's table reads to a screen reader: the table, a heading, a row or a cell.</summary>
/// <param name="owner">The part.</param>
/// <param name="type">What it is.</param>
internal sealed class TablePartPeer(Control owner, AutomationControlType type) : ControlAutomationPeer(owner)
{
    protected override AutomationControlType GetAutomationControlTypeCore() => type;

    protected override bool IsContentElementCore() => true;

    protected override bool IsControlElementCore() => true;
}
