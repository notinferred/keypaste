using System.Runtime.Versioning;
using Keypaste.Core.Internal;
using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>On macOS and Linux a file is read through the descriptor it was checked on, and a link put in its place is not followed.</summary>
[Trait("Level", "Integration")]
[UnsupportedOSPlatform("windows")]
public sealed class UnixFileFactsTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("keypaste-file-").FullName;

    private string File_ => Path.Combine(_folder, ".env");

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    [Fact]
    public void The_bytes_read_are_those_of_the_file_that_was_checked_even_when_another_file_replaces_its_name()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "the descriptor's check is on macOS and Linux");
        var planted = Path.Combine(_folder, "planted");
        File.WriteAllText(File_, "KEY=checked\n");
        File.WriteAllText(planted, "KEY=planted\n");

        Assert.True(UnixFileFacts.TryOpenRegular(File_, out var stream, out _, out var problem), problem);

        using (stream)
        {
            File.Move(planted, File_, overwrite: true);

            using var reader = new StreamReader(stream);
            Assert.Equal("KEY=checked\n", reader.ReadToEnd());
        }
    }

    [Fact]
    public void A_link_put_in_place_of_the_checked_file_is_not_opened()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "the descriptor's check is on macOS and Linux");
        File.WriteAllText(Path.Combine(_folder, "elsewhere"), "KEY=elsewhere\n");
        File.CreateSymbolicLink(File_, "elsewhere");

        Assert.False(UnixFileFacts.TryOpenRegular(File_, out _, out var missing, out var problem));
        Assert.False(missing);
        Assert.Contains("became a link", problem, StringComparison.Ordinal);
    }
}
