using System.Text.RegularExpressions;
using System.Xml.Linq;
using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>
/// The app opens no picture from outside itself. The compiler holds that ban for C#, where a bitmap is made; markup makes one without
/// saying so, from an element or a <c>Source</c>, so none is written there. A window's own icon, shipped in the app, is the one picture.
/// </summary>
[Trait("Level", "Rules")]
public sealed partial class PictureMarkupTests
{
    private const string _windowIcon = "avares://keypaste-app/Assets/keypaste.ico";

    private static readonly HashSet<string> _elements =
    [
        "Image", "ImageBrush", "Bitmap", "WriteableBitmap", "RenderTargetBitmap", "CroppedBitmap", "ImageDrawing", "DrawingImage", "Svg", "SvgImage", "WindowIcon", "TrayIcon",
    ];

    [GeneratedRegex(@"\.(png|jpe?g|gif|bmp|webp|ico|svg|tiff?)\b", RegexOptions.IgnoreCase)]
    private static partial Regex PictureFile();

    [Fact]
    public void No_markup_opens_a_picture()
    {
        var desktop = Path.Combine(VendoredWordList.RepoRoot(), "src", "Keypaste.Desktop");
        var files = Directory.GetFiles(desktop, "*.axaml", SearchOption.AllDirectories)
            .Where(file => !file.Split(Path.DirectorySeparatorChar).Any(part => part is "bin" or "obj")).ToList();
        Assert.True(files.Count > 100, $"only {files.Count} files were read");

        Assert.Empty(files.SelectMany(file => Pictures(XDocument.Load(file)).Select(found => $"{Path.GetRelativePath(desktop, file)}: {found}")));
    }

    [Theory]
    [InlineData("<Image Source='{Binding Icon}' />", true)]
    [InlineData("<Border><Border.Background><ImageBrush /></Border.Background></Border>", true)]
    [InlineData("<Style Selector='Image' />", true)]
    [InlineData("<Style Selector='Border &gt; Image.site' />", true)]
    [InlineData("<Setter Property='Image.Source' Value='{Binding Icon}' />", true)]
    [InlineData("<ControlTheme TargetType='Image' />", true)]
    [InlineData("<Border Background='url(avares://keypaste-app/Assets/site.png)' />", true)]
    [InlineData("<Window Icon='https://example.com/favicon.ico' />", true)]
    [InlineData("<svg:Svg xmlns:svg='using:Some.Svg' Path='x' />", true)]
    [InlineData("<Window Icon='avares://keypaste-app/Assets/keypaste.ico' />", false)]
    [InlineData("<PathIcon Data='M1 1L2 2' />", false)]
    public void A_picture_in_markup_is_found(string markup, bool found) => Assert.Equal(found, Pictures(XDocument.Parse(markup)).Any());

    private static IEnumerable<string> Pictures(XDocument document)
    {
        foreach (var element in document.Descendants())
        {
            if (element.Name.LocalName.Split('.').Any(_elements.Contains))
            {
                yield return $"<{element.Name.LocalName}>";
            }

            foreach (var attribute in element.Attributes().Where(attribute => !attribute.IsNamespaceDeclaration))
            {
                if (PictureFile().IsMatch(attribute.Value) && !(attribute.Name.LocalName == "Icon" && attribute.Value == _windowIcon))
                {
                    yield return $"{attribute.Name.LocalName}=\"{attribute.Value}\"";
                }

                if (attribute.Name.LocalName is "Selector" or "Property" or "TargetType" && attribute.Value.Split(' ', '>', '.', ':', '|', ',', '(', ')', '[', '^', '/').Any(_elements.Contains))
                {
                    yield return $"{attribute.Name.LocalName}=\"{attribute.Value}\"";
                }
            }
        }
    }
}
