using System.Runtime.CompilerServices;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Threading;

namespace Keypaste.Desktop.Controls;

/// <summary>Tells a screen reader on Linux that a list's rows changed, so it reads the rows there are now rather than those it first found.</summary>
/// <remarks>
/// Linux's screen readers are given a list's rows as the list's own children, while Avalonia says a row came or went only of the panel the rows sit
/// in, which those readers never see. Windows and macOS read through the panel and need nothing here.
/// </remarks>
internal static class ListRowChanges
{
    private static readonly HashSet<ListBox> _changed = [];
    private static bool _installed;

    /// <summary>Starts watching every list, once for the app's life.</summary>
    internal static void Install()
    {
        if (!_installed)
        {
            _installed = true;

            // Avalonia 12.2.2 follows the panel itself (issue 22583): remove this class once keypaste uses it.
            TemplatedControl.TemplateAppliedEvent.AddClassHandler<ListBox>((list, _) => Follow(list));
        }
    }

    // A list given another template is followed once.
    private static void Follow(ListBox list)
    {
        list.ContainerPrepared -= OnPrepared;
        list.ContainerClearing -= OnClearing;
        list.ContainerIndexChanged -= OnMoved;
        list.ContainerPrepared += OnPrepared;
        list.ContainerClearing += OnClearing;
        list.ContainerIndexChanged += OnMoved;
    }

    private static void OnPrepared(object? sender, ContainerPreparedEventArgs e) => Note(sender);

    private static void OnClearing(object? sender, ContainerClearingEventArgs e) => Note(sender);

    private static void OnMoved(object? sender, ContainerIndexChangedEventArgs e) => Note(sender);

    // Posted, because the rows are read as soon as this is said and a layout is still placing them; many rows changing together are said once.
    private static void Note(object? sender)
    {
        if (sender is ListBox list && ControlAutomationPeer.FromElement(list) is ControlAutomationPeer peer && _changed.Add(list))
        {
            Dispatcher.UIThread.Post(() =>
            {
                _changed.Remove(list);
                InvalidateChildren(peer);
            });
        }
    }

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "InvalidateChildren")]
    private static extern void InvalidateChildren(ControlAutomationPeer peer);
}
