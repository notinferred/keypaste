using System.Runtime.InteropServices;
using Keypaste.Core.Install;
using Keypaste.Core.Login;
using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>
/// A bare AppImage lists itself in the applications menu with the packages' entry and icons under a temporary data
/// directory; a copy apt or dnf installed writes nothing, and an entry the person wrote stays.
/// </summary>
[Trait("Level", "Integration")]
public sealed class XdgMenuEntryTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("keypaste-xdg-menu-").FullName;

    public XdgMenuEntryTests()
    {
        var icons = Path.Combine(AppDir, "usr", "share", "icons", "hicolor");
        Directory.CreateDirectory(Path.Combine(icons, "scalable", "apps"));
        Directory.CreateDirectory(Path.Combine(icons, "256x256", "apps"));
        File.WriteAllText(Path.Combine(icons, "scalable", "apps", "com.keypaste.app.svg"), "<svg/>");
        File.WriteAllBytes(Path.Combine(icons, "256x256", "apps", "com.keypaste.app.png"), [0x89, 0x50, 0x4e, 0x47]);
    }

    private string AppDir => Path.Combine(_folder, "mount");

    private string DataHome => Path.Combine(_folder, "data");

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    [Fact]
    public void A_start_writes_the_icons_and_the_packages_entry_for_its_AppImage_and_a_moved_one_re_points_it()
    {
        var entry = new XdgMenuEntry(DataHome, "/home/sam/Apps/keypaste.AppImage", AppDir);

        Assert.True(entry.KeepCurrent());

        Assert.Equal(Path.Combine(DataHome, "applications", "com.keypaste.app.desktop"), entry.EntryPath);
        Assert.Equal(
            string.Join(
                '\n',
                "[Desktop Entry]",
                "Type=Application",
                "Name=keypaste",
                "Comment=AI agents get your secrets only when you say yes",
                "TryExec=/home/sam/Apps/keypaste.AppImage",
                "Exec=\"/home/sam/Apps/keypaste.AppImage\" %f",
                "Icon=com.keypaste.app",
                "Terminal=false",
                "Categories=Utility;Security;",
                "MimeType=application/x-keepass2;",
                string.Empty),
            File.ReadAllText(entry.EntryPath));
        Assert.Equal("<svg/>", File.ReadAllText(Path.Combine(DataHome, "icons", "hicolor", "scalable", "apps", "com.keypaste.app.svg")));
        Assert.Equal([0x89, 0x50, 0x4e, 0x47], File.ReadAllBytes(Path.Combine(DataHome, "icons", "hicolor", "256x256", "apps", "com.keypaste.app.png")));
        Assert.Equal(LoginEntry.Keypaste, entry.Entry);

        var moved = new XdgMenuEntry(DataHome, "/opt/keypaste.AppImage", AppDir);
        Assert.True(moved.KeepCurrent());
        Assert.Contains("\nExec=\"/opt/keypaste.AppImage\" %f\n", File.ReadAllText(moved.EntryPath), StringComparison.Ordinal);
        Assert.Contains("\nTryExec=/opt/keypaste.AppImage\n", File.ReadAllText(moved.EntryPath), StringComparison.Ordinal);
    }

    [Fact]
    public void An_AppImage_path_with_spaces_quotes_and_percents_is_quoted_as_the_spec_says_and_still_read_as_keypastes()
    {
        const string program = "/home/sam/My \"Apps\"/50% $keypaste\\.AppImage";
        var entry = new XdgMenuEntry(DataHome, program, AppDir);

        Assert.True(entry.KeepCurrent());

        var written = File.ReadAllText(entry.EntryPath);
        Assert.Contains("\nTryExec=/home/sam/My \"Apps\"/50% $keypaste\\\\.AppImage\n", written, StringComparison.Ordinal);
        Assert.Equal(program, XdgAutostart.ProgramOf(written, "%f"));
        Assert.Equal(LoginEntry.Keypaste, new XdgMenuEntry(DataHome).Entry);
    }

    [Fact]
    public void An_entry_the_person_wrote_at_its_place_stays_through_a_start_and_a_removal()
    {
        var entry = new XdgMenuEntry(DataHome, "/home/sam/keypaste.AppImage", AppDir);
        Directory.CreateDirectory(Path.GetDirectoryName(entry.EntryPath)!);
        File.WriteAllText(entry.EntryPath, "[Desktop Entry]\nName=mine\nExec=keypaste-app %f\n");

        Assert.False(entry.KeepCurrent());
        Assert.Equal(LoginEntry.NotKeypaste, entry.Entry);
        Assert.True(entry.Remove());

        Assert.Equal("[Desktop Entry]\nName=mine\nExec=keypaste-app %f\n", File.ReadAllText(entry.EntryPath));
        Assert.DoesNotContain(entry.IconPaths, File.Exists);
    }

    [Fact]
    public void Removing_deletes_keypastes_entry_and_icons_whichever_AppImage_it_names()
    {
        Assert.True(new XdgMenuEntry(DataHome, "/home/sam/keypaste.AppImage", AppDir).KeepCurrent());
        var removal = new XdgMenuEntry(DataHome);

        Assert.Equal(LoginEntry.Keypaste, removal.Entry);
        Assert.True(removal.Remove());

        Assert.False(File.Exists(removal.EntryPath));
        Assert.DoesNotContain(removal.IconPaths, File.Exists);
        Assert.Equal(LoginEntry.None, removal.Entry);
        Assert.True(removal.Remove());
    }

    [Fact]
    public void Icons_left_without_their_entry_are_keypastes_and_removed()
    {
        Assert.True(new XdgMenuEntry(DataHome, "/home/sam/keypaste.AppImage", AppDir).KeepCurrent());
        File.Delete(Path.Combine(DataHome, "applications", XdgMenuEntry.FileName));
        var removal = new XdgMenuEntry(DataHome);

        Assert.Equal(LoginEntry.Keypaste, removal.Entry);
        Assert.True(removal.Remove());
        Assert.DoesNotContain(removal.IconPaths, File.Exists);
    }

    [Fact]
    public void An_AppImage_without_its_icons_lists_nothing()
    {
        Directory.Delete(Path.Combine(AppDir, "usr"), recursive: true);
        var entry = new XdgMenuEntry(DataHome, "/home/sam/keypaste.AppImage", AppDir);

        Assert.False(entry.KeepCurrent());
        Assert.False(File.Exists(entry.EntryPath));
    }

    [Fact]
    public void An_entry_only_read_for_removal_writes_nothing()
    {
        var removal = new XdgMenuEntry(DataHome);

        Assert.False(removal.KeepCurrent());
        Assert.False(Directory.Exists(DataHome));
    }

    [Fact]
    public void Only_a_running_AppImage_writes_an_entry_never_a_copy_apt_or_dnf_installed()
    {
        var appImage = new InstallRoute(InstalledBy.App, new UpdateTarget(UpdateKind.LinuxAppImage, Architecture.X64, "/home/sam/keypaste.AppImage"), null);

        Assert.NotNull(XdgMenuEntry.For(appImage, AppDir, DataHome));
        Assert.Null(XdgMenuEntry.For(appImage, appDir: null, DataHome));
        Assert.Null(XdgMenuEntry.For(new InstallRoute(InstalledBy.Apt, null, "sudo apt install --only-upgrade keypaste") { RemoveCommand = "sudo apt purge keypaste" }, AppDir, DataHome));
        Assert.Null(XdgMenuEntry.For(new InstallRoute(InstalledBy.Dnf, null, "sudo dnf upgrade keypaste") { RemoveCommand = "sudo dnf remove keypaste" }, AppDir, DataHome));
        Assert.Null(XdgMenuEntry.For(new InstallRoute(InstalledBy.Archive, null, null), AppDir, DataHome));
        Assert.Null(XdgMenuEntry.For(new InstallRoute(InstalledBy.App, new UpdateTarget(UpdateKind.LinuxAppImage, Architecture.X64, "/home/sam/key\npaste.AppImage"), null), AppDir, DataHome));
    }
}
