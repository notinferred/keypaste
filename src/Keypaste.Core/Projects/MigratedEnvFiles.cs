namespace Keypaste.Core.Projects;

/// <summary>
/// The folder files the move of 1.0.0's links writes: a sealed <c>.env.keypaste</c> placed without replacing anything, and an earlier
/// file swapped for its sealed form with the original kept beside it as <c>.env.keypaste.1.0.0</c>.
/// </summary>
/// <remarks>Each write leaves the earlier file where it was on failure, and one a crash left aside is put back before the folder is moved.</remarks>
internal static class MigratedEnvFiles
{
    /// <summary>The name an adopted file's 1.0.0 original is kept under, beside the sealed one.</summary>
    internal const string KeptFileName = EnvReferenceFile.FileName + ".1.0.0";

    /// <summary>The ending of a folder file renamed aside while it is compared, which only a crash leaves behind.</summary>
    internal const string AsideSuffix = ".migrating";

    /// <summary>The ending of a sealed file written before it is renamed into place.</summary>
    internal const string TemporarySuffix = ".sealing";

    /// <summary>Whether the folder of <paramref name="path"/> already holds a kept original.</summary>
    internal static bool HasKept(string path) => File.Exists(Kept(path)) || Directory.Exists(Kept(path));

    private static string Kept(string path) => Path.Combine(Path.GetDirectoryName(path)!, KeptFileName);

    /// <summary>
    /// Puts back an earlier file a crash left renamed aside and deletes sealed files a crash left unplaced; why the folder can't be moved
    /// yet, or null.
    /// </summary>
    internal static string? Recover(string path)
    {
        var folder = Path.GetDirectoryName(path)!;
        var name = Path.GetFileName(path);

        try
        {
            foreach (var unplaced in Directory.EnumerateFiles(folder, $"{name}.*{TemporarySuffix}"))
            {
                File.Delete(unplaced);
            }

            foreach (var aside in Directory.EnumerateFiles(folder, $"{name}.*{AsideSuffix}").Order(StringComparer.Ordinal))
            {
                if (File.Exists(path) || new FileInfo(path).LinkTarget is not null)
                {
                    // A crash between placing the sealed file and keeping the original leaves the sealed one where the original goes back.
                    return IsSealed(folder, path)
                        ? $"an earlier move left its earlier file as {Path.GetFileName(aside)} under a sealed {name}; remove the sealed {name} first, then put {Path.GetFileName(aside)} back as {name}"
                        : $"an earlier move left its earlier file as {Path.GetFileName(aside)}; put it back as {name}";
                }

                File.Move(aside, path);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return $"an earlier move's files couldn't be put back: {ex.Message.TrimEnd('.')}";
        }

        return null;
    }

    private static bool IsSealed(string folder, string path) =>
        EnvFileDiscovery.TryRead(new DiscoveredEnvFile(folder, path), out var bytes, out _) && SealedEnvFile.TryRead(bytes, out _, out _) == SealedEnvFileRead.Read;

    /// <summary>Writes a new file under a temporary name and renames it into place without replacing one there; nothing is left on failure.</summary>
    internal static bool TryPlace(string path, string text, out string problem)
    {
        var temporary = $"{path}.{Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(4))}{TemporarySuffix}";

        if (!TryWriteNew(temporary, text, out problem))
        {
            return false;
        }

        try
        {
            File.Move(temporary, path, overwrite: false);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            TryDelete(temporary);
            problem = File.Exists(path) ? $"{Path.GetFileName(path)} appeared meanwhile" : ex.Message;
            return false;
        }
    }

    /// <summary>
    /// Writes the sealed file under a temporary name, renames the earlier one aside and compares it with what was read, then renames the
    /// sealed one into place and keeps the earlier one as <c>.env.keypaste.1.0.0</c>; on any failure the earlier file is put back.
    /// </summary>
    internal static bool TryReplaceChecked(string path, byte[] read, string text, out bool changed, out string problem)
    {
        changed = false;
        var token = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(4));
        var temporary = $"{path}.{token}{TemporarySuffix}";
        var aside = $"{path}.{token}{AsideSuffix}";
        var kept = Kept(path);

        if (!TryWriteNew(temporary, text, out problem))
        {
            return false;
        }

        try
        {
            File.Move(path, aside);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            TryDelete(temporary);
            problem = ex.Message;
            return false;
        }

        byte[] now;

        try
        {
            now = File.ReadAllBytes(aside);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            TryDelete(temporary);
            problem = PutBack(aside, path, ex.Message);
            return false;
        }

        if (!now.AsSpan().SequenceEqual(read))
        {
            changed = true;
            TryDelete(temporary);
            problem = PutBack(aside, path, string.Empty);
            return false;
        }

        try
        {
            File.Move(temporary, path, overwrite: false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            TryDelete(temporary);
            problem = PutBack(aside, path, ex.Message);
            return false;
        }

        try
        {
            File.Move(aside, kept, overwrite: false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // The original must never sit aside under a sealed file, so the sealed one goes and the original comes back.
            TryDelete(path);
            problem = PutBack(aside, path, ex.Message);
            return false;
        }

        problem = string.Empty;
        return true;
    }

    private static bool TryWriteNew(string path, string text, out string problem)
    {
        try
        {
            using (var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write))
            {
                file.Write(Encoding.UTF8.GetBytes(text));
                file.Flush(flushToDisk: true);
            }

            problem = string.Empty;
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            TryDelete(path);
            problem = ex.Message;
            return false;
        }
    }

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Recover deletes a sealed file left unplaced at the next unlock.
        }
    }

    private static string PutBack(string aside, string path, string problem)
    {
        try
        {
            File.Move(aside, path);
            return problem;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return $"{problem} (the earlier file is kept as {aside})".TrimStart();
        }
    }
}
