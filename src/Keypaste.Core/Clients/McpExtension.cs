using System.Text.Json;

namespace Keypaste.Core.Clients;

/// <summary>keypaste's extension for Claude Desktop, a file the person downloads and opens there, which starts the keypaste installed on this computer.</summary>
public static class McpExtension
{
    /// <summary>What the person is told when the extension and an entry would both be there, without a full stop.</summary>
    public const string Twice =
        "Claude Desktop also has keypaste's extension, so with this entry its agent gets every tool twice; keep one: "
        + "remove the extension in Claude Desktop's settings, or this entry with keypaste setup --remove --tool claude-desktop";

    private const string _folder = "Claude Extensions";

    /// <summary>Whether Claude Desktop has it, read from the extensions it keeps beside its configuration file.</summary>
    internal static bool IsInstalled(McpClient client, string configuration)
    {
        if (client.Id != McpClient.ClaudeDesktopId || Path.GetDirectoryName(configuration) is not { } settings)
        {
            return false;
        }

        try
        {
            return Directory.EnumerateDirectories(Path.Combine(settings, _folder)).Any(IsKeypaste);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static bool IsKeypaste(string folder)
    {
        try
        {
            if (McpConfigFile.ReadWhole(Path.Combine(folder, "manifest.json")) is not { } text)
            {
                return false;
            }

            using var manifest = JsonDocument.Parse(text);

            return manifest.RootElement is { ValueKind: JsonValueKind.Object } root
                && root.TryGetProperty("name", out var name) && name.ValueKind == JsonValueKind.String && name.ValueEquals(McpClientCatalog.ServerName);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return false;
        }
    }
}
