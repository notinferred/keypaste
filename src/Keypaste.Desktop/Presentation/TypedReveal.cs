using System.ComponentModel;
using Keypaste.Core;

namespace Keypaste.Desktop.Presentation;

/// <summary>
/// A form's own buffer for a secret being typed, such as a master password, read only while its field's eye shows it.
/// </summary>
/// <remarks>
/// The form keeps the buffer and replaces it at will, so this asks for whichever one is current at each reveal and keeps none; it says it changed
/// whenever the form says the buffer's length did, so a value shown while it is typed shows what was typed.
/// </remarks>
internal sealed class TypedReveal : IRevealSource
{
    private readonly Func<SecretBuffer?> _buffer;

    /// <param name="owner">The form, which says when the buffer's length changes.</param>
    /// <param name="lengthProperty">The form's property that says the buffer's length.</param>
    /// <param name="buffer">The buffer now.</param>
    internal TypedReveal(INotifyPropertyChanged owner, string lengthProperty, Func<SecretBuffer?> buffer)
    {
        ArgumentNullException.ThrowIfNull(owner);
        ArgumentNullException.ThrowIfNull(buffer);

        _buffer = buffer;
        owner.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == lengthProperty)
            {
                Changed?.Invoke(this, EventArgs.Empty);
            }
        };
    }

    public int MaskedLength => _buffer()?.Length ?? 0;

    public string? Reveal() => _buffer() is { Length: > 0 } typed && typed.Value is { Length: > 0 } value ? new string(value) : null;

    public void Conceal()
    {
    }

    public bool ChangesByHand => true;

    public event EventHandler? Changed;
}
