using System.Text.Json;
using Keypaste.Core;
using Keypaste.Desktop.Presentation;
using Keypaste.Desktop.ViewModels.Items;
using Xunit;

namespace Keypaste.Desktop.Tests;

/// <summary>
/// Each item kind and field type draws the icon Theme/Icons/icon-meanings.json gives it, the file the design kit's icons are
/// generated from too, so the app and its drawings show one icon per meaning.
/// </summary>
[Trait("Level", "Rules")]
public sealed class IconMeaningsTests
{
    private static readonly JsonElement _meanings = JsonElement.Parse(File.ReadAllText(Path.Combine(RepoRoot(), "src", "Keypaste.Desktop", "Theme", "Icons", "icon-meanings.json")));

    [Fact]
    public void Each_kind_draws_its_listed_icon() =>
        Assert.All(Enum.GetValues<EntryKind>(), kind =>
            Assert.Equal(_meanings.GetProperty("kinds").GetProperty(kind.ToString()).GetString(), EntryKinds.Icon(kind)));

    [Fact]
    public void Each_field_type_draws_its_listed_icon() =>
        Assert.All(Enum.GetValues<FieldType>(), type =>
            Assert.Equal(_meanings.GetProperty("fieldTypes").GetProperty(type.ToString()).GetString(), FieldTypeWords.Icon(type)));

    private static string RepoRoot()
    {
        var directory = AppContext.BaseDirectory;

        while (!File.Exists(Path.Combine(directory, "keypaste.app.slnx")))
        {
            directory = Path.GetDirectoryName(directory.TrimEnd(Path.DirectorySeparatorChar))
                ?? throw new InvalidOperationException($"Could not locate keypaste.app.slnx above '{AppContext.BaseDirectory}'.");
        }

        return directory;
    }
}
