using System.Text.Json;
using Keypaste.Core.Home;

namespace Keypaste.Core.Projects;

/// <summary>
/// What this computer remembers of a file the person turned on here: what they chose, and what the file last held, to tell a change by
/// hand; no value, and nothing to test a guess with. A choice the vault holds without it, as a restored backup may, is asked about first.
/// </summary>
/// <param name="Folder">The folder.</param>
/// <param name="Name">The file's name.</param>
/// <param name="Chosen">The stage the person chose on this computer.</param>
/// <param name="At">When the file was last written or accepted.</param>
internal sealed record KeptEnvMark(string Folder, string Name, KeptEnvPlace Chosen, DateTimeOffset At)
{
    /// <summary>The folder's number (<see cref="FolderIdentity.Number"/>). Its device isn't kept, since Linux may number devices anew at a restart.</summary>
    public ulong FolderNumber { get; init; }

    /// <summary>When the folder was made, where the file system keeps it.</summary>
    public DateTime? FolderBorn { get; init; }

    /// <summary>What the file held when it was last written, or null before that.</summary>
    public KeptEnvPlace? Place { get; init; }

    /// <summary>The whole file's mark, or null once the file is gone.</summary>
    public string? File { get; init; }

    /// <summary>What read the file when it was written.</summary>
    public KeptEnvReader Reader { get; init; }

    /// <summary>Each variable's mark by name.</summary>
    public Dictionary<string, string> Values { get; init; } = [];

    /// <summary>The variables of the stage chosen that the person knows the file goes without.</summary>
    public List<string> Without { get; init; } = [];

    /// <summary>The private keys the file has held, for each stage.</summary>
    public List<KeptEnvPrivateKey> PrivateKeys { get; init; } = [];

    /// <summary>What to remember once the write that has begun is done; the next look tells whether one that was stopped was.</summary>
    public KeptEnvMark? Next { get; init; }

    /// <summary>The folder beside the file that <see cref="Next"/> is written from.</summary>
    public string? NextFrom { get; init; }

    /// <summary>What each file held that a write replaced and that still lies beside this one, by its folder's name.</summary>
    public Dictionary<string, KeptEnvCopy> Copies { get; init; } = [];

    /// <summary>Whether a mark that was read lacks nothing.</summary>
    internal static bool IsWhole(KeptEnvMark? mark) =>
        mark is { Folder: not null, Name: not null, Chosen: { ProjectId: not null, StageId: not null }, Values: not null, Without: not null, PrivateKeys: not null, Copies: not null }
        && mark.Copies.Values.All(copy => copy is { File: not null, Values: not null }) && (mark.Next is null || IsWhole(mark.Next));
}

/// <summary>What a file that a write replaced held, so that a save which reaches it late is judged by that and by nothing written since.</summary>
/// <param name="Place">The stage it held, or null for a file keypaste hadn't written.</param>
/// <param name="File">Its whole mark.</param>
/// <param name="Reader">What read it.</param>
/// <param name="Values">Each variable's mark by name.</param>
internal sealed record KeptEnvCopy(KeptEnvPlace? Place, string File, KeptEnvReader Reader, Dictionary<string, string> Values);

/// <summary>A private key a file has held.</summary>
/// <param name="Stage">The stage's ID.</param>
/// <param name="Name">The variable.</param>
/// <param name="Told">Whether the person was shown that it is there.</param>
internal sealed record KeptEnvPrivateKey(string Stage, string Name, bool Told);

/// <summary>
/// One vault's marks on this computer. Each is an HMAC-SHA256 under a random key that only the vault holds, covering the folder, the
/// file, the stage and the variable, so without the open vault a guess can't be tested and two equal values don't show as equal.
/// </summary>
internal sealed class KeptEnvMarks(string path)
{
    private const int _maximumBytes = 16 * 1024 * 1024;

    /// <summary>Every mark, or none when the file is missing or can't be read; each file is then asked about first.</summary>
    internal List<KeptEnvMark> Read()
    {
        try
        {
            var file = new FileInfo(path);
            return file.Exists && file.Length <= _maximumBytes
                ? [.. (JsonSerializer.Deserialize(System.IO.File.ReadAllBytes(path), KeptEnvJson.Default.ListKeptEnvMark) ?? []).Where(KeptEnvMark.IsWhole)] : [];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return [];
        }
    }

    /// <summary>Replaces one file's mark, or removes it when <paramref name="mark"/> is null; the last one takes the file with it.</summary>
    /// <returns>Whether it was kept.</returns>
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
    /// <param name="folder">The folder.</param>
    /// <param name="isOurs">Whether a project is this vault's own, so that the other is this one before it was moved, or its copy.</param>
    internal bool AnotherVaultKeeps(string folder, Func<string, bool> isOurs) =>
        Others().SelectMany(other => other.Read()).Any(mark => !isOurs(mark.Chosen.ProjectId) && string.Equals(mark.Folder, folder, PathIdentity.Comparison) && System.IO.File.Exists(Path.Combine(mark.Folder, mark.Name)));

    /// <summary>Makes this vault the one that keeps a file, as when it was moved and its marks from before stayed under its earlier path.</summary>
    internal void TakeOver(string folder, string name)
    {
        foreach (var other in Others().Where(other => other.Read().Exists(mark => string.Equals(mark.Folder, folder, PathIdentity.Comparison))).ToList())
        {
            other.Set(folder, name, null);
        }
    }

    private IEnumerable<KeptEnvMarks> Others()
    {
        var directory = Path.GetDirectoryName(path)!;
        return !Directory.Exists(directory) ? [] : Directory.EnumerateFiles(directory, "*.json")
            .Where(file => !string.Equals(Path.GetFileName(file), Path.GetFileName(path), StringComparison.OrdinalIgnoreCase))
            .Select(file => new KeptEnvMarks(file));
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
