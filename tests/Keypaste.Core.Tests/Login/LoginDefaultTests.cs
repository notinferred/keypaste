using System.Runtime.InteropServices;
using Keypaste.Core.Home;
using Keypaste.Core.Install;
using Keypaste.Core.Login;
using Xunit;

namespace Keypaste.Core.Tests.Login;

/// <summary>The first installed start, with a private home and a login item that never reaches the computer's own.</summary>
[Trait("Level", "Integration")]
public sealed class LoginDefaultTests : IDisposable
{
    private static readonly InstallRoute _installed = new(InstalledBy.Apt, null, null);
    private readonly string _home = Directory.CreateTempSubdirectory("keypaste-login-default-").FullName;
    private readonly Login _login = new();

    public void Dispose() => Directory.Delete(_home, recursive: true);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_new_or_existing_home_gets_one_attempt_even_across_updates_and_rewrites_of_settings(bool existing)
    {
        var settings = KeypasteHome.SettingsPath(_home);
        const string Earlier = "[[settings]]\nsend_crash_reports = 0\n";
        if (existing)
        {
            File.WriteAllText(settings, Earlier);
        }

        Assert.Equal(LoginChange.Added, LoginDefault.Apply(_home, _installed, _login));
        Assert.True(_login.IsEnabled);
        Assert.Equal(existing ? Earlier : null, File.Exists(settings) ? File.ReadAllText(settings) : null);

        Assert.True(_login.Disable());
        File.WriteAllText(settings, "[[broken");
        Assert.Equal(LoginChange.Unchanged, LoginDefault.Apply(_home, _installed, _login, settingsReadable: false));
        File.Delete(settings);
        Assert.Equal(LoginChange.Unchanged, LoginDefault.Apply(_home, _installed, _login));
        File.WriteAllText(settings, Earlier);
        Assert.Equal(LoginChange.Unchanged, LoginDefault.Apply(_home, new InstallRoute(InstalledBy.Dnf, null, null), _login));
        Assert.Equal(1, _login.Attempts);
        Assert.False(_login.IsEnabled);
    }

    [Theory]
    [InlineData(LoginEntry.Keypaste, true, false)]
    [InlineData(LoginEntry.Keypaste, false, false)]
    [InlineData(LoginEntry.Keypaste, false, true)]
    [InlineData(LoginEntry.NotKeypaste, false, false)]
    public void An_existing_entry_counts_even_if_off_waiting_for_approval_or_someone_elses(LoginEntry entry, bool enabled, bool pending)
    {
        _login.Entry = entry;
        _login.IsEnabled = enabled;
        _login.AwaitsApproval = pending;
        Assert.Equal(LoginChange.Unchanged, LoginDefault.Apply(_home, _installed, _login));
        Assert.Equal((entry, enabled, pending), (_login.Entry, _login.IsEnabled, _login.AwaitsApproval));

        // The system removed it between starts.
        Assert.Equal(LoginChange.Unchanged, LoginDefault.Apply(_home, _installed, new Login()));
        Assert.Equal(0, _login.Attempts);
    }

    [Fact]
    public async Task Two_copies_cannot_both_try_even_when_the_system_refuses()
    {
        var other = new Login { Refuses = true };
        _login.Refuses = true;
        var results = await Task.WhenAll(Attempt(_login), Attempt(other));

        Assert.Single(results, result => result == LoginChange.Refused);
        Assert.Single(results, result => result == LoginChange.Unchanged);
        Assert.Equal(1, _login.Attempts + other.Attempts);
        Assert.Equal(LoginChange.Unchanged, LoginDefault.Apply(_home, _installed, new Login()));

        Task<LoginChange> Attempt(Login item) => Task.Run(() => LoginDefault.Apply(_home, _installed, item), TestContext.Current.CancellationToken);
    }

    [Fact]
    public void A_mark_that_cannot_be_created_or_is_not_a_file_never_allows_a_write()
    {
        var file = Path.Combine(_home, "file");
        File.WriteAllText(file, "leave me");
        Assert.NotEqual(LoginChange.Added, LoginDefault.Apply(file, _installed, _login));
        var mark = Path.Combine(_home, KeypasteHome.LoginDefaultFileName);
        Directory.CreateDirectory(mark);
        Assert.NotEqual(LoginChange.Added, LoginDefault.Apply(_home, _installed, _login));
        Directory.Delete(mark);
        File.WriteAllText(mark, "leave me");
        Assert.Equal(LoginChange.Unchanged, LoginDefault.Apply(_home, _installed, _login));
        Assert.Equal("leave me", File.ReadAllText(mark));
        Assert.Equal(0, _login.Attempts);
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(false, false)]
    public void A_login_itself_or_an_unreadable_first_start_consumes_the_attempt_without_adding_anything(bool atLogin, bool readable)
    {
        Assert.Equal(LoginChange.Unchanged, LoginDefault.Apply(_home, _installed, _login, atLogin, readable));
        Assert.Equal(LoginChange.Unchanged, LoginDefault.Apply(_home, _installed, _login));
        Assert.Equal(0, _login.Attempts);
    }

    [Theory]
    [InlineData(InstalledBy.Unknown)]
    [InlineData(InstalledBy.Archive)]
    [InlineData(InstalledBy.DiskImage)]
    [InlineData(InstalledBy.OtherVolume)]
    [InlineData(InstalledBy.Homebrew)]
    public void A_copy_that_is_not_installed_leaves_the_first_start_to_one_that_is(InstalledBy by)
    {
        Assert.Equal(LoginChange.Unchanged, LoginDefault.Apply(_home, new InstallRoute(by, null, null), _login));
        _login.RunsFromTemporaryLocation = true;
        Assert.Equal(LoginChange.Unchanged, LoginDefault.Apply(_home, _installed, _login));
        _login.RunsFromTemporaryLocation = false;
        Assert.Empty(Directory.GetFileSystemEntries(_home));
        Assert.Equal(LoginChange.Added, LoginDefault.Apply(_home, _installed, _login));
    }

    [Theory]
    [InlineData(InstalledBy.Scoop)]
    [InlineData(InstalledBy.Apt)]
    [InlineData(InstalledBy.Dnf)]
    public void A_package_managers_app_counts(InstalledBy by) =>
        Assert.Equal(LoginChange.Added, LoginDefault.Apply(_home, new InstallRoute(by, null, null), _login));

    [Theory]
    [InlineData(UpdateKind.WindowsInstaller, @"C:\Users\me\AppData\Local\Programs\keypaste\keypaste-app.exe", true)]
    [InlineData(UpdateKind.MacBundle, "/Applications/keypaste.app", true)]
    [InlineData(UpdateKind.MacBundle, "/private/tmp/keypaste.app", false)]
    [InlineData(UpdateKind.MacBundle, "/Volumes/keypaste/keypaste.app", false)]
    [InlineData(UpdateKind.LinuxAppImage, "/home/me/Applications/keypaste.AppImage", true)]
    [InlineData(UpdateKind.LinuxAppImage, "/tmp/keypaste.AppImage", false)]
    [InlineData(UpdateKind.LinuxAppImage, "/var/tmp/keypaste.AppImage", false)]
    public void The_installed_path_must_last(UpdateKind kind, string path, bool installed)
    {
        var route = new InstallRoute(InstalledBy.App, new UpdateTarget(kind, Architecture.X64, path), null);
        Assert.Equal(installed ? LoginChange.Added : LoginChange.Unchanged, LoginDefault.Apply(_home, route, _login));
    }

    private sealed class Login : ILoginItem
    {
        public LoginEntry Entry { get; set; }

        public bool IsEnabled { get; set; }

        public bool AwaitsApproval { get; set; }

        public bool RunsFromTemporaryLocation { get; set; }

        internal bool Refuses { get; set; }

        internal int Attempts { get; private set; }

        public bool Enable()
        {
            Attempts++;
            if (!Refuses)
            {
                Entry = LoginEntry.Keypaste;
                IsEnabled = true;
            }

            return IsEnabled;
        }

        public bool Disable()
        {
            IsEnabled = false;
            Entry = LoginEntry.None;
            return true;
        }
    }
}
