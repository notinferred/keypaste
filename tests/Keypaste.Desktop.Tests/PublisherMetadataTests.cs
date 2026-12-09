using Keypaste.Core.Tests;
using Xunit;

namespace Keypaste.Desktop.Tests;

/// <summary>
/// The desktop app is published as the project rather than as a person.
/// </summary>
[Trait("Level", "Unit")]
public sealed class PublisherMetadataTests
{
    [Fact]
    public void It_is_published_as_the_project() =>
        PublisherMetadata.IsThisProject(typeof(Keypaste.Desktop.App).Assembly);
}
