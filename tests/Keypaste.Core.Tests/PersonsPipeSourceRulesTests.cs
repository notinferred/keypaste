using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>Only <c>keypaste lock</c> takes a pipe that <c>CurrentUserOnly</c> refuses and the person's own account owns (THREATS.md T-10).</summary>
/// <remarks>A text scan of every program's source, since a new caller of the connection would compile. Comments are left out.</remarks>
[Trait("Level", "Rules")]
public sealed class PersonsPipeSourceRulesTests
{
    [Theory]
    [InlineData("orPersonsOwn: true", "Keypaste.Core/Ipc/ApproverClient.cs", "Keypaste.Core/Ownership/LockedAppEndpoint.cs")]
    [InlineData(".LockOnPersonsPipeAsync(", "Keypaste.Cli/Commands/LockCommand.cs")]
    [InlineData("LockedAppEndpoint.LockAsync(", "Keypaste.Cli/LockedVault.cs")]
    [InlineData(".EndUnlockAsync(", "Keypaste.Cli/Commands/LockCommand.cs")]
    [InlineData("PersonsPipe.Check(", "Keypaste.Core/Ipc/ApproverClient.cs")]
    public void Only_the_lock_reaches_the_persons_own_pipe(string call, params string[] callers)
    {
        var source = Path.Combine(VendoredWordList.RepoRoot(), "src");
        var found = Directory.EnumerateFiles(source, "*.cs", SearchOption.AllDirectories)
            .Select(path => (Name: Path.GetRelativePath(source, path).Replace('\\', '/'), Path: path))
            .Where(file => !file.Name.Contains("/obj/", StringComparison.Ordinal))
            .SelectMany(file => File.ReadLines(file.Path)
                .Where(line => !line.TrimStart().StartsWith("//", StringComparison.Ordinal) && line.Contains(call, StringComparison.Ordinal))
                .Select(_ => file.Name));

        // Each caller once: a second call in one of these files is as new as one elsewhere.
        Assert.Equal(callers, found.Order(StringComparer.Ordinal));
    }
}
