using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>Turns a whole KDBX 4.1 file into one keypaste can't open: damaged, or whole and written in a way it doesn't know.</summary>
internal static class UnopenedFiles
{
    /// <summary>What shows a file is damaged or no KeePass file's.</summary>
    internal static TheoryData<string> Damaged { get; } =
    [
        "no KeePass file", "empty", "cut in its signature", "cut in its header", "cut in a block", "cut before its last block", "a changed header",
    ];

    /// <summary>What another program, or a later version, could have written in a good file, and a changed block, which can't be told from those.</summary>
    internal static TheoryData<string> Good { get; } =
    [
        "KeePass 1", "KDBX 5", "KDBX 4.9 cut short", "an unknown cipher", "an unknown compression", "an unknown key derivation", "refused key settings",
        "an unknown inner stream", "compression that doesn't unpack", "a wrong hash inside", "XML that doesn't parse", "a changed block",
    ];

    internal static void Make(string path, string masterPassword, string kind)
    {
        var bytes = File.ReadAllBytes(path);

        switch (kind)
        {
            case "no KeePass file":
                File.WriteAllText(path, "a page that says the network asks for a sign-in");
                break;
            case "empty":
                File.WriteAllBytes(path, []);
                break;
            case "cut in its signature":
                File.WriteAllBytes(path, bytes[..6]);
                break;
            case "cut in its header":
                File.WriteAllBytes(path, bytes[..60]);
                break;
            case "cut in a block":
                File.WriteAllBytes(path, bytes[..^60]);
                break;
            case "cut before its last block":
                File.WriteAllBytes(path, bytes[..^36]);
                break;
            case "a changed header":
                bytes[FieldAt(bytes, 4)] ^= 1;
                File.WriteAllBytes(path, bytes);
                break;
            case "a changed block":
                bytes[^40] ^= 1;
                File.WriteAllBytes(path, bytes);
                break;
            case "KeePass 1":
                bytes[4] = 0x65;
                File.WriteAllBytes(path, bytes);
                break;
            case "KDBX 5":
                InHeader(path, header => header[10] = 5);
                break;
            case "KDBX 4.9 cut short":
                ForeignXml.Edit(path, masterPassword, outer: header => header[8] = 9);
                File.WriteAllBytes(path, File.ReadAllBytes(path)[..^60]);
                break;
            case "an unknown cipher":
                InHeader(path, header => header[FieldAt(header, 2)] ^= 1);
                break;
            case "an unknown compression":
                InHeader(path, header => header[FieldAt(header, 3)] = 7);
                break;
            case "an unknown key derivation":
                InHeader(path, header => header[After(header, [0x42, 5, 0, 0, 0, .. "$UUID"u8, 16, 0, 0, 0])] ^= 1);
                break;
            case "refused key settings":
                InHeader(path, header => BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(After(header, [4, 1, 0, 0, 0, (byte)'P', 4, 0, 0, 0])), 1 << 25));
                break;
            case "too much memory":
                // Past what KeePassLib derives with, which fails before any is taken; KeePassXC allows more.
                InHeader(path, header => BinaryPrimitives.WriteUInt64LittleEndian(header.AsSpan(After(header, [5, 1, 0, 0, 0, (byte)'M', 8, 0, 0, 0])), 4UL << 30));
                break;
            case "an unknown inner stream":
                ForeignXml.Edit(path, masterPassword, inner: inner => inner[After(inner, [1, 4, 0, 0, 0])] = 9);
                break;
            case "compression that doesn't unpack":
                ForeignXml.Edit(path, masterPassword, packed: _ => Encoding.UTF8.GetBytes("packed some other way, and as long as a header would be"));
                break;
            case "a wrong hash inside":
                ForeignXml.Edit(path, masterPassword, xml: xml => xml.Replace("<Meta>", $"<Meta><HeaderHash>{Convert.ToBase64String(new byte[32])}</HeaderHash>", StringComparison.Ordinal));
                break;
            case "XML that doesn't parse":
                ForeignXml.Edit(path, masterPassword, xml: xml => xml.Replace("</Meta>", "</Other>", StringComparison.Ordinal));
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(kind), kind, null);
        }
    }

    /// <summary>Changes the header and stores its hash anew, as a program that wrote it so would.</summary>
    private static void InHeader(string path, Action<byte[]> change)
    {
        var bytes = File.ReadAllBytes(path);
        var end = FieldAt(bytes, 0) + BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(FieldAt(bytes, 0) - 4));
        change(bytes);
        SHA256.HashData(bytes.AsSpan(0, end), bytes.AsSpan(end));
        File.WriteAllBytes(path, bytes);
    }

    private static int FieldAt(byte[] bytes, byte id)
    {
        var at = 12;

        while (bytes[at] != id)
        {
            at += 5 + BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(at + 1));
        }

        return at + 5;
    }

    private static int After(byte[] bytes, ReadOnlySpan<byte> start) => bytes.AsSpan().IndexOf(start) is >= 0 and var at ? at + start.Length : throw new InvalidOperationException("The header holds no such field.");
}
