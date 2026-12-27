using System.Runtime.InteropServices;
using System.Security.Cryptography;
using Keypaste.Core;
using Keypaste.Desktop.Clipboard;

namespace Keypaste.Desktop.Presentation;

/// <summary>
/// One field somebody enters a secret into, and the buffer behind it.
/// </summary>
/// <remarks>
/// <para>
/// Each form a secret is typed into holds one of these, and they differ only in which form owns
/// them. A hand-rolled buffer per form would be one more chance to forget a clearing path, which is
/// the failure that matters here, so the rules live once and each form holds an instance.
/// </para>
/// <para>
/// <b>The value leaves through <see cref="Compose"/>, which is a method on purpose.</b>
/// <c>SecretHygieneTests</c> reflects over every property of every view model and reads what it
/// finds; a property returning the characters would hand them to that sweep, and one returning a
/// <see cref="ReadOnlySpan{T}"/> would throw from it and take the sweep down with it. A method is
/// invisible to both. A caller asks explicitly for a string, for example to save a field,
/// draw a reveal or copy the whole visible password draft.
/// </para>
/// <para>
/// <b>It deliberately does not override <c>ToString</c>.</b> It is about to be the value of a
/// styled property on <see cref="Controls.MaskedInput"/>, and the automation sweep in
/// <c>MaskedInputAutomationTests</c> stringifies every registered styled property it finds.
/// </para>
/// <para>
/// <b>Every mutator returns silently after disposal</b>, as <c>UnlockViewModel</c>'s do: a
/// keystroke can be in flight in the visual tree when the shell disposes its content on lock, and
/// <see cref="SecretBuffer"/> would throw from the key handler. The honest limit on all of this is
/// <see cref="SecretBuffer"/>'s own: a pasted or typed value existed as an immutable string on the
/// way in and cannot be wiped (THREATS.md T-18).
/// </para>
/// </remarks>
internal sealed partial class SecretField(ClipboardCountdown clipboard) : ObservableObject, ICaretSink, IDisposable
{
    private readonly SecretBuffer _buffer = new();

    private bool _disposed;
    private object? _pendingPaste;

    /// <summary>How many characters have been entered, which is all a screen may know.</summary>
    internal int MaskedLength => _disposed ? 0 : _buffer.Length;

    /// <summary>Whether anything has been entered.</summary>
    internal bool HasValue => MaskedLength > 0;

    /// <summary>Whether the backing array and any comparison data are all zeroes.</summary>
    internal bool IsZeroed => _buffer.IsZeroed && (_opening is null || !_opening.AsSpan().ContainsAnyExcept((byte)0));

    /// <summary>
    /// What to tell the person about the last paste, or empty when there is nothing to say.
    /// </summary>
    /// <remarks>
    /// A refused paste has to say so while the form is still open. The alternative — accepting it
    /// and quietly dropping whatever could not be typed — stores a secret that differs from the one
    /// on the clipboard, and nothing on screen would ever show the difference.
    /// </remarks>
    [ObservableProperty]
    internal partial string Note { get; private set; } = string.Empty;

    /// <summary>Whether the next edit replaces a generated value whole unless a range was selected.</summary>
    [ObservableProperty]
    internal partial bool IsGenerated { get; private set; }

    // The preview and the form share the history IDs returned by successful saves of this generated value.
    internal HashSet<string>? GeneratedHistoryIds { get; private set; }

    /// <summary>A key typed or pasted replaced a generated value.</summary>
    internal event EventHandler? GeneratedValueReplaced;

    /// <summary>A paste added what was on the clipboard, which a field that reads its value, such as a connection string, reads then.</summary>
    internal event EventHandler? Pasted;

    /// <summary>Fills the field with a value drawn from <paramref name="recipe"/>, straight into its buffer.</summary>
    internal void Generate(SecretRecipe recipe)
    {
        if (_disposed)
        {
            return;
        }

        _buffer.Clear();
        PasswordGenerator.Append(recipe, _buffer);
        Note = string.Empty;
        IsGenerated = true;
        Changed(historyIds: new HashSet<string>(StringComparer.Ordinal), wordBits: recipe.Kind == SecretRecipeKind.Words ? (uint)recipe.Bits : null);
    }

    /// <summary>Takes <paramref name="source"/>'s value, character by character, as a generated one that is moved to the form that keeps it.</summary>
    internal void TakeFrom(SecretField source)
    {
        ArgumentNullException.ThrowIfNull(source);

        if (_disposed || source._disposed || ReferenceEquals(source, this))
        {
            return;
        }

        _buffer.Clear();

        foreach (var character in source._buffer.Value)
        {
            _buffer.Append(character);
        }

        Note = string.Empty;
        IsGenerated = source.IsGenerated;
        Changed(historyIds: source.GeneratedHistoryIds, wordBits: source._wordBits);
    }

    /// <summary>Takes a value the generator history kept, as a generated one, so the next key typed replaces it whole.</summary>
    internal void TakeGenerated(SecretBuffer value)
    {
        ArgumentNullException.ThrowIfNull(value);

        if (_disposed)
        {
            return;
        }

        _buffer.Clear();
        _buffer.Append(value.Value);
        Note = string.Empty;
        IsGenerated = true;
        Changed();
    }

    // What a passphrase's draw carries. KeePass's estimator doesn't know its words come from a list, so it rates one far above this, and one past 256 characters not at all.
    private uint? _wordBits;

    /// <summary>Whether the value is a passphrase the generator made, whole.</summary>
    internal bool IsPassphrase => _wordBits is not null;

    /// <summary>KeePass's estimate of the value's bits, no higher than a passphrase's own draw, or null when it is empty.</summary>
    internal uint? EstimateBits()
    {
        var bits = _disposed ? null : PasswordStrength.EstimateBits(_buffer.Value);
        return _wordBits is { } drawn && HasValue ? Math.Min(bits ?? drawn, drawn) : bits;
    }

    /// <summary>Whether the value passes <paramref name="rule"/>, which reads it in place.</summary>
    internal bool Meets(Func<ReadOnlySpan<char>, bool> rule) => !_disposed && rule(_buffer.Value);

    /// <inheritdoc/>
    public void Type(char value)
    {
        if (_disposed)
        {
            return;
        }

        ReplaceGenerated();
        _buffer.Append(value);
        Changed();
    }

    /// <inheritdoc/>
    public void Backspace()
    {
        if (_disposed)
        {
            return;
        }

        if (!ReplaceGenerated())
        {
            _buffer.RemoveAtSelection(_buffer.Length - 1);
        }

        Changed();
    }

    /// <inheritdoc/>
    public int Length => MaskedLength;

    /// <inheritdoc/>
    public (int Start, int End) GraphemeAt(int index) => _buffer.GraphemeAt(index);

    /// <inheritdoc/>
    public void Insert(int at, char value, int selected = 0)
    {
        if (_disposed)
        {
            return;
        }

        _buffer.Insert(PrepareInsertion(at, selected), value);
        Changed();
    }

    /// <inheritdoc/>
    public void RemoveAt(int at, int selected = 0)
    {
        if (_disposed)
        {
            return;
        }

        ReplaceGenerated(clear: selected == 0);
        if (at >= 0 && at < _buffer.Length)
        {
            _buffer.RemoveAtSelection(at, selected);
        }

        Changed();
    }

    /// <summary>Any outstanding read belongs to the earlier edit or value.</summary>
    public void CancelPaste() => _pendingPaste = null;

    /// <inheritdoc/>
    public async Task<int> PasteAt(int at, int selected = 0)
    {
        if (_disposed)
        {
            return 0;
        }

        using var pasted = await ReadPasteAsync(TakesLines || TakesSecretLines).ConfigureAwait(true);

        if (pasted is null)
        {
            return 0;
        }

        at = PrepareInsertion(at, selected);

        for (var i = 0; i < pasted.Length; i++)
        {
            _buffer.Insert(at + i, pasted.Value[i]);
        }

        Changed();
        Pasted?.Invoke(this, EventArgs.Empty);
        return pasted.Length;
    }

    /// <summary>
    /// Reads the clipboard into memory the caller wipes, saying in <see cref="Note"/> why when there is nothing to use; null then, and when the field
    /// was closed, edited or pasted into again while the clipboard was read.
    /// </summary>
    /// <param name="lines">Whether several lines are taken, whole and with their line ends; a line alone loses the one it ended with.</param>
    internal Task<SecretBuffer?> ReadPasteAsync(bool lines) => ReadPasteAsync(lines, plain: false);

    /// <summary>Reads the clipboard as <see cref="ReadPasteAsync(bool)"/> does, for a plain box: lines, tabs and a line end stay as they are.</summary>
    internal Task<SecretBuffer?> ReadPlainPasteAsync() => ReadPasteAsync(lines: true, plain: true);

    private async Task<SecretBuffer?> ReadPasteAsync(bool lines, bool plain)
    {
        // A discarded reply must never land in the field, even briefly.
        var request = new object();
        _pendingPaste = request;
        var pasted = new SecretBuffer();

        try
        {
            var outcome = lines
                ? await clipboard.TryPasteLinesIntoAsync(pasted).ConfigureAwait(true)
                : await clipboard.TryPasteIntoAsync(pasted).ConfigureAwait(true);

            // A space alone is no line, yet a plain box takes one.
            if (outcome == PasteOutcome.Empty && plain)
            {
                outcome = await clipboard.TryPasteIntoAsync(pasted).ConfigureAwait(true);
            }

            if (_disposed || !ReferenceEquals(_pendingPaste, request))
            {
                return null;
            }

            if (outcome == PasteOutcome.Pasted && lines && !plain && !TakesLines && !HasLines(pasted.Value.TrimEnd("\r\n")))
            {
                using var read = pasted;
                pasted = new SecretBuffer();
                outcome = SecretInput.Accept(read.Value, pasted);
            }

            CancelPaste();
            Note = NoteFor(outcome);

            if (outcome != PasteOutcome.Pasted || pasted.Length == 0)
            {
                return null;
            }

            var taken = pasted;
            pasted = null;
            return taken;
        }
        finally
        {
            pasted?.Dispose();
        }
    }

    /// <summary>Whether a paste takes lines as notes do, each as it is.</summary>
    internal bool TakesLines { get; set; }

    /// <summary>Whether a paste takes a secret of several lines, such as a private key, whole; a line alone still loses the line end it was copied with.</summary>
    internal bool TakesSecretLines { get; set; }

    internal static bool HasLines(ReadOnlySpan<char> value) => SecretInput.HasLines(value);

    /// <summary>Says <paramref name="note"/> under the field, or nothing when it is empty.</summary>
    internal void Say(string note) => Note = _disposed ? string.Empty : note;

    /// <summary>Starts the field from a stored value, so its row edits that value in place; the value arrives as the string the vault keeps it as (THREATS T-18).</summary>
    internal void Load(string value)
    {
        ArgumentNullException.ThrowIfNull(value);

        if (_disposed)
        {
            return;
        }

        _buffer.Clear();
        _buffer.Append(value);
        ForgetOpening();

        if (_buffer.Length > 0)
        {
            _opening ??= GC.AllocateArray<byte>(2 * HMACSHA256.HashSizeInBytes, pinned: true);
            var key = _opening.AsSpan(0, HMACSHA256.HashSizeInBytes);
            RandomNumberGenerator.Fill(key);
            HMACSHA256.HashData(key, MemoryMarshal.AsBytes(_buffer.Value), _opening.AsSpan(HMACSHA256.HashSizeInBytes));
        }

        _openedLength = _buffer.Length;
        Note = string.Empty;
        IsGenerated = false;
        Changed(loaded: true);
    }

    // Only a loaded field needs an equality check. A fresh key per edit avoids keeping the earlier value or a stable fingerprint.
    private byte[]? _opening;
    private int? _openedLength;
    private bool? _changedSinceLoad;

    /// <summary>Whether the current value differs from the opening value, even if the vault changed in the meantime.</summary>
    internal bool ChangedSinceLoad => _openedLength is null ? HasValue : (_changedSinceLoad ??= !OpenedWith(_buffer.Value));

    /// <summary>Whether a replacement entered under another field type is the same as the loaded value.</summary>
    internal bool OpenedWith(ReadOnlySpan<char> value)
    {
        if (value.IsEmpty || _opening is null || _openedLength != value.Length)
        {
            return value.IsEmpty && _openedLength == 0;
        }

        Span<byte> tag = stackalloc byte[HMACSHA256.HashSizeInBytes];
        try
        {
            HMACSHA256.HashData(_opening.AsSpan(0, tag.Length), MemoryMarshal.AsBytes(value), tag);
            return CryptographicOperations.FixedTimeEquals(tag, _opening.AsSpan(tag.Length));
        }
        finally
        {
            CryptographicOperations.ZeroMemory(tag);
        }
    }

    /// <summary>Ends the edit and clears its comparison data along with the current value.</summary>
    internal void EndEdit()
    {
        ForgetOpening();
        Clear();
    }

    private void ForgetOpening()
    {
        if (_opening is not null)
        {
            CryptographicOperations.ZeroMemory(_opening);
        }

        _openedLength = null;
        _changedSinceLoad = null;
    }

    /// <summary>Whether it holds exactly <paramref name="value"/>, so a kept edit that changed nothing writes nothing.</summary>
    internal bool Holds(string value) => !_disposed && _buffer.Value.SequenceEqual(value);

    // The source listens for changes to this field. Reuse its single subscription across frames.
    private SecretFieldReveal? _entered;

    /// <inheritdoc/>
    public IRevealSource? RevealEntered() => _entered ??= new SecretFieldReveal(this);

    /// <inheritdoc/>
    public void Clear()
    {
        if (_disposed)
        {
            return;
        }

        _buffer.Clear();
        Note = string.Empty;
        IsGenerated = false;
        Changed();
    }

    /// <summary>Empties a generated value the generator's choices no longer make, keeping it generated so those choices stay shown and fill it again.</summary>
    internal void Withdraw()
    {
        if (_disposed)
        {
            return;
        }

        _buffer.Clear();
        Note = string.Empty;
        IsGenerated = true;
        Changed();
    }

    /// <inheritdoc/>
    public Task Paste() => PasteAt(Length);

    /// <summary>Replaces the value with part of another secret the person entered, such as a pasted connection string's password.</summary>
    internal void Replace(string value)
    {
        ArgumentNullException.ThrowIfNull(value);

        if (_disposed)
        {
            return;
        }

        ReplaceGenerated();
        _buffer.Clear();

        foreach (var character in value)
        {
            _buffer.Append(character);
        }

        Note = string.Empty;
        Changed();
    }

    /// <summary>Pastes from the clipboard of the screen it is shown on next.</summary>
    internal void MoveTo(ClipboardCountdown next) => clipboard = next;

    /// <summary>What to tell the person about a paste, or empty when it added what was on the clipboard.</summary>
    /// <remarks>Shared with the master-password fields, which paste through their own forms.</remarks>
    internal static string NoteFor(PasteOutcome outcome) => outcome switch
    {
        PasteOutcome.Pasted => string.Empty,
        PasteOutcome.Empty => "There was nothing to paste.",
        PasteOutcome.Refused =>
            "That could not be pasted: it contains something no keyboard can type. Nothing was added. Type it instead.",
        _ => "The clipboard could not be read. Copy it again, then paste.",
    };

    /// <summary>Reads the whole current value for a caller that needs a string, such as a vault write or a draft Copy.</summary>
    /// <remarks>The returned string cannot be wiped. See <see cref="SecretBuffer"/>.</remarks>
    internal string Compose() => _disposed ? string.Empty : new string(_buffer.Value);

    /// <summary>Reads the value for a write to the vault, which a cleared field refuses, since its empty value would take the place of a real one.</summary>
    internal string ComposeForWrite()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        return Compose();
    }

    /// <inheritdoc/>
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        ForgetOpening();
        CancelPaste();
        _buffer.Dispose();
        GeneratedHistoryIds = null;
        _disposed = true;
        Note = string.Empty;

        OnPropertyChanged(nameof(MaskedLength));
        OnPropertyChanged(nameof(HasValue));
        OnPropertyChanged(nameof(Note));
    }

    private int PrepareInsertion(int at, int selected)
    {
        ReplaceGenerated(clear: selected == 0);
        at = Math.Clamp(at, 0, _buffer.Length);
        if (selected > 0)
        {
            _buffer.RemoveRange(at, selected);
        }

        return at;
    }

    // Editing a selected range keeps the rest of the generated value, but ends its link to history.
    private bool ReplaceGenerated(bool clear = true)
    {
        if (!IsGenerated)
        {
            return false;
        }

        if (clear)
        {
            _buffer.Clear();
        }

        IsGenerated = false;
        GeneratedValueReplaced?.Invoke(this, EventArgs.Empty);
        return true;
    }

    private void Changed(bool loaded = false, HashSet<string>? historyIds = null, uint? wordBits = null)
    {
        _wordBits = wordBits;
        GeneratedHistoryIds = historyIds;
        CancelPaste();
        _changedSinceLoad = loaded ? false : null;
        OnPropertyChanged(nameof(MaskedLength));
        OnPropertyChanged(nameof(HasValue));
    }
}
