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

    [Fact]
    public void A_removal_takes_out_keypastes_entry_and_its_default_and_keeps_every_other_line()
    {
        var handler = Handler("/home/sam/Apps/keypaste.AppImage");
        Assert.Equal(LoginEntry.None, handler.Entry);
        Assert.True(handler.KeepCurrent());
        File.AppendAllText(handler.DefaultsPath, "text/html=firefox.desktop\n");

        // The entry is keypaste's whichever program it names, as one an AppImage since moved wrote.
        var removing = Handler("/opt/elsewhere/keypaste");
        Assert.Equal(LoginEntry.Keypaste, removing.Entry);
        Assert.True(removing.Remove());

        Assert.False(File.Exists(handler.EntryPath));
        Assert.Equal("[Default Applications]\ntext/html=firefox.desktop\n", File.ReadAllText(handler.DefaultsPath));
        Assert.Equal(LoginEntry.None, removing.Entry);
    }

    [Fact]
    public void A_persons_own_entry_under_keypastes_name_and_a_default_naming_another_app_stay()
    {
        var handler = Handler("/home/sam/Apps/keypaste.AppImage");
        Assert.True(handler.KeepCurrent());
        var own = handler.Document.Replace("NoDisplay=true", "NoDisplay=false", StringComparison.Ordinal);
        File.WriteAllText(handler.EntryPath, own);

        Assert.Equal(LoginEntry.NotKeypaste, handler.Entry);
        Assert.True(handler.Remove());
        Assert.Equal(own, File.ReadAllText(handler.EntryPath));
        Assert.Contains("x-scheme-handler/keypaste=com.keypaste.app.links.desktop", File.ReadAllText(handler.DefaultsPath), StringComparison.Ordinal);

        Assert.Null(XdgLinkHandler.WithoutDefault("[Default Applications]\nx-scheme-handler/keypaste=mine.desktop;com.keypaste.app.links.desktop;\n"));
        Assert.Equal("[Default Applications]\n", XdgLinkHandler.WithoutDefault("[Default Applications]\nx-scheme-handler/keypaste=com.keypaste.app.links.desktop;\n"));
    }
}
