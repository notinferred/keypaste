using System.Security.Cryptography;
using System.Text;
using Avalonia.Controls;
using Avalonia.Input.Platform;

namespace Keypaste.Desktop.Tests.Clipboard;

/// <summary>What a window's clipboard holds, compared by hash so a failing assertion prints no value.</summary>
internal static class ClipboardContents
{
    internal static byte[] Hash(string value) => SHA256.HashData(Encoding.UTF8.GetBytes(value));

    internal static async Task<byte[]?> HashAsync(TopLevel window) =>
        await window.Clipboard!.TryGetTextAsync() is { } text ? Hash(text) : null;
}
