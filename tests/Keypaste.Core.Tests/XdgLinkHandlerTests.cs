using Keypaste.Core.Login;
using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>Linux hands keypaste: links to the running keypaste, and a person's own choice of handler stays.</summary>
[Trait("Level", "Integration")]
public sealed class XdgLinkHandlerTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("keypaste-xdg-links-").FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private XdgLinkHandler Handler(string program) => new(Path.Combine(_folder, "data"), Path.Combine(_folder, "config"), program);

    [Fact]
    public void A_start_writes_the_entry_for_its_program_and_the_schemes_default()
    {
        var handler = Handler("/home/sam/Apps/keypaste.AppImage");

        Assert.True(handler.KeepCurrent());

        var entry = File.ReadAllText(handler.EntryPath);
        Assert.Contains("Exec=\"/home/sam/Apps/keypaste.AppImage\" %u", entry, StringComparison.Ordinal);
        Assert.Contains("MimeType=x-scheme-handler/keypaste;", entry, StringComparison.Ordinal);
        Assert.Contains("NoDisplay=true", entry, StringComparison.Ordinal);
        Assert.Equal("[Default Applications]\nx-scheme-handler/keypaste=com.keypaste.app.links.desktop\n", File.ReadAllText(handler.DefaultsPath));

        // A moved AppImage's next start re-points the entry; the default already names it.
        var moved = Handler("/opt/keypaste.AppImage");
        Assert.True(moved.KeepCurrent());
        Assert.Contains("Exec=\"/opt/keypaste.AppImage\" %u", File.ReadAllText(moved.EntryPath), StringComparison.Ordinal);
        Assert.Single(File.ReadAllLines(moved.DefaultsPath), line => line.StartsWith("x-scheme-handler/keypaste=", StringComparison.Ordinal));
    }

    [Fact]
    public void A_default_the_person_set_stays_and_other_lines_are_kept()
    {
        const string held = "[Added Associations]\ntext/plain=gedit.desktop\n\n[Default Applications]\nx-scheme-handler/keypaste=mine.desktop\n";
        Assert.Null(XdgLinkHandler.WithDefault(held));

        const string other = "[Default Applications]\ntext/html=firefox.desktop\n";
        Assert.Equal(
            "[Default Applications]\nx-scheme-handler/keypaste=com.keypaste.app.links.desktop\ntext/html=firefox.desktop\n",
            XdgLinkHandler.WithDefault(other));
    }
}
