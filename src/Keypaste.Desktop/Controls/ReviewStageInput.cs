using Avalonia.Controls;
using Keypaste.Desktop.Presentation;

namespace Keypaste.Desktop.Controls;

/// <summary>Show the stage that will be imported into, even when replacing a name with another spelling of the same stage.</summary>
internal sealed class ReviewStageInput : TextBox
{
    protected override Type StyleKeyOverride => typeof(TextBox);

    // Apply the same-length changes before the binding runs, so typing, paste and Undo keep their usual caret positions.
    protected override string? CoerceText(string? value) =>
        base.CoerceText(value is null ? null : EnvNameTyping.ReviewStage(value));
}
