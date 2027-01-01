namespace Keypaste.Core;

/// <summary>A field's value as the vault held it when it was read: it stays as the vault keeps it, and becomes text only where it is used.</summary>
/// <remarks><see cref="ToString"/> never shows the value.</remarks>
internal sealed class HeldValue
{
    private static readonly AsyncLocal<Action<HeldValue>?> _madeText = new();

    private readonly Func<char[]>? _read;
    private readonly string _text = string.Empty;

    /// <summary>A value the vault keeps.</summary>
    /// <param name="read">Gives its characters, which are cleared after each look.</param>
    /// <param name="isEmpty">Whether it has none.</param>
    internal HeldValue(Func<char[]> read, bool isEmpty)
    {
        _read = read;
        IsEmpty = isEmpty;
    }

    private HeldValue(string text)
    {
        _text = text;
        IsEmpty = text.Length == 0;
    }

    /// <summary>A value with nothing in it.</summary>
    internal static HeldValue Empty { get; } = new(string.Empty);

    /// <summary>Whether it holds nothing.</summary>
    internal bool IsEmpty { get; }

    /// <summary>Told each value the vault keeps that is made text from here on. A test seam.</summary>
    internal static Action<HeldValue>? MadeText
    {
        get => _madeText.Value;
        set => _madeText.Value = value;
    }

    /// <summary>A value that is text already.</summary>
    /// <param name="text">The text.</param>
    /// <returns>The value.</returns>
    internal static HeldValue Of(string text) => new(text);

    /// <summary>The value as text, a copy the open vault doesn't keep.</summary>
    /// <returns>The text.</returns>
    internal string Text()
    {
        if (_read is null || IsEmpty)
        {
            return _text;
        }

        MadeText?.Invoke(this);
        char[] held = _read();

        try
        {
            return new string(held);
        }
        finally
        {
            Array.Clear(held);
        }
    }

    /// <summary>Looks at the characters without making them text.</summary>
    /// <param name="holds">What is asked of them.</param>
    /// <returns>Its answer.</returns>
    internal bool Meets(Func<ReadOnlySpan<char>, bool> holds) => Look(holds);

    /// <summary>Tells something of the characters without making them text.</summary>
    /// <param name="tell">What is told of them, which keeps none of a secret.</param>
    /// <returns>What it told.</returns>
    internal T Look<T>(Func<ReadOnlySpan<char>, T> tell)
    {
        if (_read is null)
        {
            return tell(_text);
        }

        char[] held = _read();

        try
        {
            return tell(held);
        }
        finally
        {
            Array.Clear(held);
        }
    }

    /// <summary>Whether it is this text.</summary>
    /// <param name="text">The text.</param>
    internal bool Is(string text) => Meets(held => held.SequenceEqual(text));

    /// <summary>Whether another value is the same.</summary>
    /// <param name="other">The other value.</param>
    internal bool Is(HeldValue other)
    {
        if (other._read is null)
        {
            return Is(other._text);
        }

        char[] theirs = other._read();

        try
        {
            return Meets(held => held.SequenceEqual(theirs));
        }
        finally
        {
            Array.Clear(theirs);
        }
    }

    /// <summary>Whether its whole value is a reference (<see cref="FieldReferences.IsReference"/>).</summary>
    internal bool IsReference() => Meets(FieldReferences.MayBeReference) && FieldReferences.IsReference(Text());

    /// <summary>Whether it holds a placeholder (<see cref="KeePassPlaceholders.HoldsPlaceholder"/>).</summary>
    internal bool HoldsPlaceholder() => Meets(KeePassPlaceholders.HoldsPlaceholder);

    /// <summary>Nothing of the value.</summary>
    /// <returns>The type's name.</returns>
    public override string ToString() => nameof(HeldValue);
}
