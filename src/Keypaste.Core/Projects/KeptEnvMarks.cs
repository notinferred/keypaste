using System.Text.Json;
using Keypaste.Core.Home;

namespace Keypaste.Core.Projects;

/// <summary>What keypaste remembers of a file it last wrote or accepted, to tell a change by hand; no value, and nothing to test a guess with.</summary>
/// <param name="Folder">The folder.</param>
/// <param name="Name">The file's name.</param>
/// <param name="Place">What the file held.</param>
/// <param name="At">When it was last written or accepted.</param>
internal sealed record KeptEnvMark(string Folder, string Name, KeptEnvPlace Place, DateTimeOffset At)
{
    /// <summary>The whole file's mark, or null once the file is gone.</summary>
    public string? File { get; init; }

    /// <summary>What read the file when it was written.</summary>
    public KeptEnvReader Reader { get; init; }

    /// <summary>Each variable's mark by name.</summary>
    public Dictionary<string, string> Values { get; init; } = [];

    /// <summary>How the person's own lines write values keypaste would write otherwise, for each stage the file has held.</summary>
    public List<KeptEnvOwnForm> Forms { get; init; } = [];
}

/// <summary>How the person's own line wrote a value, for as long as the value stays.</summary>
/// <param name="Stage">The stage's ID.</param>
/// <param name="Name">The variable.</param>
/// <param name="Kind">The letter of <see cref="KeptEnvForm.KindOf"/>.</param>
/// <param name="Mark">The value's mark.</param>
internal sealed record KeptEnvOwnForm(string Stage, string Name, char Kind, string Mark);

/// <summary>
/// One vault's marks on this computer. Each is an HMAC-SHA256 under a random key that only the vault holds, covering the folder, the
/// file, the stage and the variable, so without the open vault a guess can't be tested and two equal values don't show as equal.
/// </summary>
internal sealed class KeptEnvMarks(string path)
{
    private const int _maximumBytes = 16 * 1024 * 1024;

    /// <summary>Every mark, or none when the file is missing or can't be read; files are then compared with the vault instead.</summary>
    internal List<KeptEnvMark> Read()
    {
        try
        {
            var file = new FileInfo(path);
            return file.Exists && file.Length <= _maximumBytes
                ? [.. (JsonSerializer.Deserialize(System.IO.File.ReadAllBytes(path), KeptEnvJson.Default.ListKeptEnvMark) ?? [])
                    .Where(mark => mark is { Folder: not null, Name: not null, Place: { ProjectId: not null, StageId: not null }, Values: not null, Forms: not null })] : [];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return [];
        }
    }

    /// <summary>Replaces one file's mark, or removes it when <paramref name="mark"/> is null; the last one takes the file with it.</summary>
    /// <returns>Whether it was kept; a mark that couldn't be is made again from the vault.</returns>
    internal bool Set(string folder, string name, KeptEnvMark? mark)
    {
        var marks = Read();
        marks.RemoveAll(each => string.Equals(each.Folder, folder, PathIdentity.Comparison) && string.Equals(each.Name, name, PathIdentity.Comparison));

        if (mark is not null)
        {
            marks.Add(mark);
        }

        try
        {
            if (marks.Count == 0)
            {
                if (System.IO.File.Exists(path))
                {
                    HomeFiles.Delete(path);
                }
            }
            else
            {
                HomeFiles.Replace(path, JsonSerializer.SerializeToUtf8Bytes(marks, KeptEnvJson.Default.ListKeptEnvMark));
            }

            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>Whether another vault on this computer keeps a file that is still there, open or locked.</summary>
    internal bool AnotherVaultKeeps(string folder)
    {
        var directory = Path.GetDirectoryName(path)!;
        return Directory.Exists(directory) && Directory.EnumerateFiles(directory, "*.json")
            .Where(file => !string.Equals(Path.GetFileName(file), Path.GetFileName(path), StringComparison.OrdinalIgnoreCase))
            .SelectMany(file => new KeptEnvMarks(file).Read())
            .Any(mark => string.Equals(mark.Folder, folder, PathIdentity.Comparison) && System.IO.File.Exists(Path.Combine(mark.Folder, mark.Name)));
    }

    /// <summary>The marks of <paramref name="home"/>'s files kept from this vault.</summary>
    internal static KeptEnvMarks For(string? home, VaultIdentity vault) => new(KeypasteHome.EnvFilesPath(home, vault));

    internal static string OfFile(byte[] key, string folder, string name, ReadOnlySpan<byte> bytes) => Make(key, [folder, name], bytes);

    internal static string OfValue(byte[] key, string folder, string name, string stage, string variable, string value) =>
        Make(key, [folder, name, stage, variable], Encoding.UTF8.GetBytes(value));

    private static string Make(byte[] key, ReadOnlySpan<string> about, ReadOnlySpan<byte> content)
    {
        using var hmac = IncrementalHash.CreateHMAC(HashAlgorithmName.SHA256, key);
        hmac.AppendData(Encoding.UTF8.GetBytes($"keypaste env file 1 {about.Length}\0"));

        foreach (var each in about)
        {
            hmac.AppendData(Encoding.UTF8.GetBytes(each + "\0"));
        }

        hmac.AppendData(content);
        return Convert.ToBase64String(hmac.GetHashAndReset());
    }
}
