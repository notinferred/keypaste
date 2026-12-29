using Keypaste.Core.Projects;
using Keypaste.Desktop.Clipboard;
using Keypaste.Desktop.Presentation;

namespace Keypaste.Desktop.ViewModels.Projects;

/// <summary>A change to a project's table with its value held apart, so it is cleared as every held secret is.</summary>
/// <param name="Shape">The change, without its value.</param>
internal sealed record HeldChange(ProjectTableChange Shape) : IDisposable
{
    /// <summary>The value it writes, or null.</summary>
    internal SecretField? Value { get; private init; }

    /// <summary>A change that writes a value, held as every typed secret is.</summary>
    internal static HeldChange Writing(ProjectTableChange shape, string value, ClipboardCountdown clipboard)
    {
        var held = new HeldChange(shape) { Value = new SecretField(clipboard) { TakesLines = true } };
        held.Value.Load(value);
        return held;
    }

    /// <summary>A change that writes a copy of a value.</summary>
    internal static HeldChange Writing(ProjectTableChange shape, SecretField value, ClipboardCountdown clipboard)
    {
        var held = new HeldChange(shape) { Value = new SecretField(clipboard) { TakesLines = true } };
        held.Value.TakeFrom(value);
        return held;
    }

    internal ProjectTableChange Compose() => Value is { } value ? Shape with { Value = value.ComposeForWrite() } : Shape;

    public void Dispose() => Value?.Dispose();

    /// <inheritdoc/>
    public override string ToString() => Shape.ToString();
}
