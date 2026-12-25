namespace Keypaste.Core;

/// <summary>Reads SSH's wire format: big-endian lengths before each string.</summary>
internal ref struct SshWireReader(ReadOnlySpan<byte> data, int at)
{
    private readonly ReadOnlySpan<byte> _data = data;
    private int _at = at;

    public readonly ReadOnlySpan<byte> Rest => _data[_at..];

    public byte Byte() => _data[_at++];

    public uint UInt32()
    {
        var value = BinaryPrimitives.ReadUInt32BigEndian(_data[_at..]);
        _at += 4;
        return value;
    }

    public ReadOnlySpan<byte> String()
    {
        var length = checked((int)UInt32());

        if (length < 0 || _at + length > _data.Length)
        {
            throw new FormatException("an SSH string runs past its key");
        }

        var value = _data.Slice(_at, length);
        _at += length;
        return value;
    }
}
