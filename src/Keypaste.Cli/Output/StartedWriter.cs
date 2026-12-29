using System.Text;

namespace Keypaste.Cli.Output;

/// <summary>A writer that knows whether the one behind it took anything, so output that fails is known to have given nothing or to have begun.</summary>
/// <remarks>A failed write doesn't say how much of it was taken, so the first character goes alone: only when that one fails was nothing taken.</remarks>
internal sealed class StartedWriter : TextWriter
{
    private readonly TextWriter _inner;

    internal StartedWriter(TextWriter inner) : base(inner.FormatProvider)
    {
        _inner = inner;
        CoreNewLine = inner.NewLine.ToCharArray();
    }

    /// <summary>Whether the first character was taken.</summary>
    internal bool HasStarted { get; private set; }

    /// <inheritdoc/>
    public override Encoding Encoding => _inner.Encoding;

    /// <inheritdoc/>
    public override void Write(char value) => Write([value]);

    /// <inheritdoc/>
    public override void Write(string? value) => Write(value.AsSpan());

    /// <inheritdoc/>
    public override void Write(char[] buffer, int index, int count) => Write(buffer.AsSpan(index, count));

    /// <inheritdoc/>
    public override void Write(ReadOnlySpan<char> buffer)
    {
        if (!HasStarted && buffer.Length > 0)
        {
            var first = char.IsHighSurrogate(buffer[0]) && buffer.Length > 1 ? 2 : 1;
            _inner.Write(buffer[..first]);
            _inner.Flush();
            HasStarted = true;
            buffer = buffer[first..];
        }

        if (buffer.Length > 0)
        {
            _inner.Write(buffer);
        }
    }

    /// <inheritdoc/>
    public override void Flush() => _inner.Flush();
}
