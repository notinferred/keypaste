using System.Text.RegularExpressions;
using Xunit;

namespace Keypaste.Desktop.Tests.Rendering;

/// <summary>
/// Each part of the component sheet names the design taxonomy's values it draws, or says why the taxonomy has none yet, so no part is
/// drawn without a class its rules and values hang on.
/// </summary>
[Trait("Level", "Rules")]
public sealed partial class ComponentTaxonomyTests
{
    [GeneratedRegex(@"^DX-\d{3}$")]
    private static partial Regex Id();

    [Fact]
    public void Every_part_has_a_DX_ID_or_says_why_it_has_none()
    {
        var parts = ComponentSheet.Parts.Select(part => part.Id).ToList();

        Assert.DoesNotContain(parts, part => !ComponentSheet.Taxonomy.ContainsKey(part) && !ComponentSheet.Unplaced.ContainsKey(part));
        Assert.DoesNotContain(parts, part => ComponentSheet.Taxonomy.ContainsKey(part) && ComponentSheet.Unplaced.ContainsKey(part));
        Assert.Empty(ComponentSheet.Taxonomy.Keys.Concat(ComponentSheet.Unplaced.Keys).Except(parts));
        Assert.All(ComponentSheet.Taxonomy.Values.SelectMany(ids => ids), id => Assert.Matches(Id(), id));
        Assert.All(ComponentSheet.Taxonomy.Values, ids => Assert.NotEmpty(ids));
    }
}
