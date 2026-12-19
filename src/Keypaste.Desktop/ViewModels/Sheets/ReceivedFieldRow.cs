using Keypaste.Core;
using Keypaste.Core.Online;
using Keypaste.Desktop.Clipboard;
using Keypaste.Desktop.Presentation;

namespace Keypaste.Desktop.ViewModels.Sheets;

/// <summary>One field a share link held, as the receive sheet lists it: copied by a press, one of a type a person is not shown masked until revealed.</summary>
/// <remarks>
/// Unlike an item's row it holds its value, since nothing else does: the share is spent and no vault has it. The sheet's
/// <see cref="ReceiveShareViewModel.Dispose"/> drops every row, so the value lives as long as the sheet is open.
/// </remarks>
internal sealed class ReceivedFieldRow : ObservableObject, IRevealSource
{
    private readonly ClipboardCountdown _clipboard;
    private readonly bool _standard;
    private ShareField? _field;

    internal ReceivedFieldRow(ShareField field, ClipboardCountdown clipboard)
    {
        _field = field;
        _clipboard = clipboard;
        Name = field.Name;
        Label = field.Name switch
        {
            "username" => Resources.Strings.Username,
            "password" => Resources.Strings.Password,
            "url" => Resources.Strings.URL,
            "notes" => Resources.Strings.Notes,
            _ => EntryNameSanitizer.Sanitize(field.Name).Text,
        };
        IsMasked = field.Masked;
        _standard = field.IsStandard;
        Shown = field.Masked ? string.Empty : DisplayTextSanitizer.Sanitize(field.Value).Text;
        CopyCommand = new AsyncRelayCommand(() => _field is { } held ? _clipboard.CopyAsync(held.Value, Label) : Task.CompletedTask);
    }

    /// <summary>The field's name in the share: <c>username</c>, <c>password</c>, <c>url</c>, <c>notes</c> or a custom field's.</summary>
    internal string Name { get; }

    /// <summary>The field's name as a person reads it.</summary>
    internal string Label { get; }

    /// <summary>The field's name inside a sentence: a standard one in lower case, a custom one as it is.</summary>
    internal string Spoken => _standard ? Label.ToLower(System.Globalization.CultureInfo.CurrentCulture) : Label;

    /// <summary>Whether it is masked until revealed: every type but Text, URL, Email, Date and Checkbox.</summary>
    internal bool IsMasked { get; }

    /// <summary>A value shown in the clear as drawn, its control characters made visible; empty for a masked one, which <see cref="Reveal"/> draws.</summary>
    internal string Shown { get; private set; }

    /// <summary>Copies the value, which the clipboard clears as every copy does.</summary>
    internal AsyncRelayCommand CopyCommand { get; }

    /// <summary>Whether the field is still held, so it can be added to an item.</summary>
    internal bool IsHeld => _field is not null;

    /// <summary>Whether adding the field to <paramref name="item"/> would replace a value the item holds; false once dropped.</summary>
    internal bool Replaces(Vault vault, EntryName item) => _field is { } held && ShareReceipt.Replaces(vault, item, held);

    /// <summary>The write that adds the field to <paramref name="item"/>, or null once dropped.</summary>
    internal Func<Vault, bool>? AddingTo(EntryName item) => _field is { } held ? vault => ShareReceipt.AddToField(vault, item, held) : null;

    /// <inheritdoc/>
    public int MaskedLength => 12;

    /// <inheritdoc/>
    public string? Reveal() => _field?.Value;

    /// <inheritdoc/>
    public void Conceal()
    {
    }

    /// <summary>Drops the value.</summary>
    internal void Forget()
    {
        _field = null;
        Shown = string.Empty;
    }
}
