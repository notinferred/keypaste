using Keypaste.Core;
using Keypaste.Desktop.Presentation;
using Keypaste.Desktop.ViewModels.Security;

namespace Keypaste.Desktop.ViewModels;

/// <summary>
/// A form's own buffer behind the editor's caret, such as a master password's: each change runs through the form's edit, so the form
/// rates, clears its message or enables its button as it does for any change, and a paste through the form's paste, which reads the
/// clipboard into a buffer of its own and hands it over only once it has answered.
/// </summary>
/// <param name="current">The form's buffer as it stands, which the form zeroes, disposes and replaces.</param>
/// <param name="edit">Runs a change to the buffer, or nothing once the form is closed.</param>
/// <param name="pasteInto">Reads the clipboard and runs the action with what was pasted, or says why nothing was.</param>
/// <param name="reveal">What the form's eye shows of the buffer, or null for nothing.</param>
internal sealed class FormSecret(Func<SecretBuffer> current, Action<Action> edit, Func<Action<SecretBuffer>, Task> pasteInto, Func<IRevealSource?>? reveal = null) : ICaretSink
{
    private SecretBuffer Buffer => current();
    private object? _pendingPaste;

    /// <inheritdoc/>
    public int Length => Buffer.Length;

    /// <inheritdoc/>
    public (int Start, int End) GraphemeAt(int index) => Buffer.GraphemeAt(index);

    /// <inheritdoc/>
    public void Insert(int at, char value, int selected = 0) => Change(() =>
    {
        var start = Math.Clamp(at, 0, Buffer.Length);
        Buffer.RemoveRange(start, selected);
        Buffer.Insert(start, value);
    });

    /// <inheritdoc/>
    public void RemoveAt(int at, int selected = 0) => Change(() =>
    {
        if (at >= 0 && at < Buffer.Length)
        {
            Buffer.RemoveAtSelection(at, selected);
        }
    });

    /// <inheritdoc/>
    public void CancelPaste() => _pendingPaste = null;

    /// <inheritdoc/>
    public async Task<int> PasteAt(int at, int selected = 0)
    {
        var added = 0;
        var request = new object();
        var buffer = Buffer;
        var length = buffer.Length;
        _pendingPaste = request;

        await pasteInto(pasted =>
        {
            if (!ReferenceEquals(request, _pendingPaste) || !ReferenceEquals(buffer, Buffer) || buffer.Length != length || pasted.Length == 0)
            {
                return;
            }

            Change(() =>
            {
                var start = Math.Clamp(at, 0, buffer.Length);
                buffer.RemoveRange(start, selected);
                for (var i = 0; i < pasted.Length; i++)
                {
                    buffer.Insert(start + i, pasted.Value[i]);
                }

                added = pasted.Length;
            });
        }).ConfigureAwait(true);

        return added;
    }

    /// <inheritdoc/>
    public void Type(char value) => Insert(Buffer.Length, value);

    /// <inheritdoc/>
    public void Backspace() => RemoveAt(Buffer.Length - 1);

    /// <inheritdoc/>
    public void Clear() => Change(() => Buffer.Clear());

    private void Change(Action change)
    {
        CancelPaste();
        edit(change);
    }

    /// <inheritdoc/>
    public Task Paste() => PasteAt(Buffer.Length);

    /// <inheritdoc/>
    public IRevealSource? RevealEntered() => reveal?.Invoke();
}
