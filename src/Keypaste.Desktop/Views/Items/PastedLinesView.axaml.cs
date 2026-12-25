using Avalonia;
using Avalonia.Controls;
using Avalonia.Markup.Xaml;
using Keypaste.Desktop.Controls;

namespace Keypaste.Desktop.Views.Items;

/// <summary>The review of several <c>KEY=value</c> lines pasted into a field with no name yet.</summary>
internal sealed partial class PastedLinesView : UserControl
{
    public PastedLinesView()
    {
        AvaloniaXamlLoader.Load(this);

        // The note's buttons scroll in with their note, so the choice is read whole.
        var note = this.FindControl<Note>("PasteNote")!;
        note.AddHandler(RequestBringIntoViewEvent, (_, e) => (e.TargetObject, e.TargetRect) = (note, new Rect(note.Bounds.Size)));
    }
}
