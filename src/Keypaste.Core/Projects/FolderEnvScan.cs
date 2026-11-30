namespace Keypaste.Core.Projects;

/// <summary>What a project's folder holds in its <c>.env</c>.</summary>
public enum FolderEnvState
{
    /// <summary>The folder has no <c>.env</c>.</summary>
    None = 0,

    /// <summary>A <c>.env</c> of plain values, which keypaste can take in.</summary>
    Plain = 1,

    /// <summary>A <c>.env</c> holding <c>kp://</c> references, which is not a file of values and is left alone.</summary>
    References = 2,

    /// <summary>A <c>.env</c> that could not be read as one; <see cref="FolderEnvScan.Problem"/> says why.</summary>
    Unreadable = 3,
}

/// <summary>The names in a project folder's <c>.env</c> set against a stage, never a value.</summary>
/// <param name="DotEnvPath">The <c>.env</c> looked at.</param>
/// <param name="State">What it is.</param>
/// <param name="NotInStage">Its names the stage does not hold, in the file's order.</param>
/// <param name="InStage">Its names the stage holds, in the file's order.</param>
/// <param name="Problem">Why it could not be read, naming lines and never a value; empty otherwise.</param>
public sealed record FolderEnvScan(string DotEnvPath, FolderEnvState State, IReadOnlyList<string> NotInStage, IReadOnlyList<string> InStage, string Problem)
{
    /// <summary>The file a project folder's plain values are in.</summary>
    public const string DotEnvName = ".env";

    /// <summary>Whether to offer moving the file into keypaste: it holds plain values under names the stage does not have.</summary>
    public bool OffersMove => State == FolderEnvState.Plain && NotInStage.Count > 0;

    /// <summary>Reads a folder's <c>.env</c> and sets its names against a stage's.</summary>
    /// <param name="folder">The project's folder, as a full path.</param>
    /// <param name="stageKeys">The names the stage holds.</param>
    /// <returns>What the folder holds, by name only.</returns>
    /// <remarks>The values are read to tell a plain file from a reference file, and then dropped.</remarks>
    public static FolderEnvScan Scan(string folder, IEnumerable<string> stageKeys)
    {
        ArgumentException.ThrowIfNullOrEmpty(folder);
        ArgumentNullException.ThrowIfNull(stageKeys);

        var path = Path.Combine(folder, DotEnvName);

        if (!DotEnvFile.TryRead(path, out var bytes, out var failure, out var readError))
        {
            return failure == DotEnvFileFailure.Missing
                ? new FolderEnvScan(path, FolderEnvState.None, [], [], string.Empty)
                : new FolderEnvScan(path, FolderEnvState.Unreadable, [], [], readError);
        }

        try
        {
            if (!DotEnv.TryDecode(bytes, out var text, out var decodeError))
            {
                return new FolderEnvScan(path, FolderEnvState.Unreadable, [], [], decodeError);
            }

            if (!DotEnv.TryParse(text, out var document))
            {
                return new FolderEnvScan(path, FolderEnvState.Unreadable, [], [], string.Join("; ", document.Problems.Select(problem => problem.Message)));
            }

            if (document.Variables.Any(variable => variable.Value.StartsWith(KpReferences.Scheme, StringComparison.Ordinal)))
            {
                return new FolderEnvScan(path, FolderEnvState.References, [], [], string.Empty);
            }

            var held = stageKeys.ToHashSet(StringComparer.Ordinal);
            var names = document.Variables.Select(variable => variable.Key).ToList();
            return new FolderEnvScan(path, FolderEnvState.Plain, [.. names.Where(name => !held.Contains(name))], [.. names.Where(held.Contains)], string.Empty);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(bytes);
        }
    }
}
