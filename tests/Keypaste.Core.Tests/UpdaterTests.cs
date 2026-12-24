using System.Net;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using Keypaste.Core.Install;
using Keypaste.Core.Updates;
using Keypaste.Infrastructure;
using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>
/// The updater offers only a later release, reads only from https://dl.keypaste.com, and hands a package to the platform's
/// checks only once its bytes match the release's published SHA-256; readying leaves the installed app as it was, and
/// every refusal and interruption leaves nothing of the download behind (T-67).
/// </summary>
/// <remarks>
/// The mutation each must fail: the checksum compare removed or made to accept another file's line; a downgrade, a
/// same-version or a prerelease offer let through; another host, scheme or port accepted, or a redirect followed; a
/// partial download kept, handed on or left on disk; a kept package used without matching the checksum read again.
/// </remarks>
[Trait("Level", "Integration")]
public sealed class UpdaterTests : IDisposable
{
    private static readonly byte[] _package = RandomNumberGenerator.GetBytes(300_000);

    private readonly string _directory = Directory.CreateTempSubdirectory("keypaste-updater-").FullName;
    private readonly RecordingPlatform _platform = new();
    private readonly UpdateTarget _target;
    private readonly byte[] _installed = RandomNumberGenerator.GetBytes(1000);

    public UpdaterTests()
    {
        _target = new UpdateTarget(UpdateKind.LinuxAppImage, Architecture.X64, Path.Combine(_directory, "keypaste.AppImage"));
        File.WriteAllBytes(_target.InstalledPath, _installed);
    }

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private string Staging => Path.Combine(_directory, "home", "updates");

    [Fact]
    public async Task A_later_release_is_offered_with_its_line_on_what_changed()
    {
        using var downloads = FakeDownloads.Release(_target, "1.0.1", _package, "Fixes the idle lock.");

        using var updater = Updater(downloads, "1.0.0");
        var check = await updater.CheckAsync(Token);

        Assert.True(check.Answered);
        Assert.Equal("1.0.1", check.Offer?.Version.ToString());
        Assert.Equal("Fixes the idle lock.", check.Offer?.Notes);
        var request = Assert.Single(downloads.Requests);
        Assert.Equal(HttpMethod.Get, request.Method);
        Assert.Equal("https://dl.keypaste.com/latest.json", request.Uri.ToString());
        Assert.Equal("User-Agent: keypaste/1.0.0", request.Headers);
    }

    [Theory]
    [InlineData("1.0.1", "1.0.1")]
    [InlineData("1.0.2", "1.0.1")]
    public async Task Asked_alone_the_feed_names_its_release_whether_or_not_it_is_newer_and_fetches_nothing_else(string running, string feed)
    {
        using var downloads = FakeDownloads.Release(_target, feed, _package);

        var latest = await LatestRelease.AskAsync(new UpdateClient(downloads, UpdateClient.Origin, running), Token);

        Assert.Equal(feed, latest?.Version.ToString());
        var request = Assert.Single(downloads.Requests);
        Assert.Equal("https://dl.keypaste.com/latest.json", request.Uri.ToString());
        Assert.Equal($"User-Agent: keypaste/{running}", request.Headers);
    }

    [Fact]
    public async Task Asked_alone_a_feed_that_does_not_answer_is_no_release()
    {
        using var downloads = new FakeDownloads();

        Assert.Null(await LatestRelease.AskAsync(new UpdateClient(downloads, UpdateClient.Origin, "1.0.1"), Token));
    }

    [Theory]
    [InlineData("1.0.0", "1.0.0")]
    [InlineData("1.0.1", "1.0.0")]
    [InlineData("2.0.0", "1.9.9")]
    [InlineData("1.0.0", "1.0.1-rc.1")]
    [InlineData("1.0.0", "1.1.0-beta")]
    public async Task A_downgrade_the_same_version_or_a_prerelease_to_a_release_is_never_offered(string running, string published)
    {
        using var downloads = FakeDownloads.Release(_target, published, _package);
        using var updater = Updater(downloads, running);

        var check = await updater.CheckAsync(Token);

        Assert.True(check.Answered);
        Assert.Null(check.Offer);
    }

    [Theory]
    [InlineData("1.0.0-rc.1", "1.0.0")]
    [InlineData("1.0.0-rc.1", "1.0.0-rc.2")]
    [InlineData("1.0.0", "1.0.1")]
    [InlineData("1.9.9", "1.10.0")]
    public void A_later_version_is_offered_by_strict_semver_order(string running, string published) =>
        Assert.True(new UpdateFeed(FakeDownloads.Parse(published), null).IsOfferedTo(FakeDownloads.Parse(running)));

    [Fact]
    public async Task A_downgrade_is_refused_at_install_without_a_request()
    {
        using var downloads = FakeDownloads.Release(_target, "0.9.0", _package);

        using var updater = Updater(downloads, "1.0.0");
        var install = await updater.PrepareAsync(new UpdateFeed(FakeDownloads.Parse("0.9.0"), null), null, Token);

        Assert.Equal(UpdateRefusal.NotNewer, install.Refusal);
        Assert.Empty(downloads.Requests);
        Assert.Empty(_platform.Prepared);
        AssertInstalledUntouched();
    }

    [Theory]
    [InlineData("1.0.0")]
    [InlineData("1.0.2")]
    public async Task A_release_the_feed_no_longer_names_is_refused_before_its_package_is_fetched(string feedNow)
    {
        using var downloads = FakeDownloads.Release(_target, "1.0.1", _package);
        using var updater = Updater(downloads, "1.0.0");
        var offer = (await updater.CheckAsync(Token)).Offer!;
        downloads.Serve("latest.json", $$"""{"schema":1,"version":"{{feedNow}}"}""");

        var install = await updater.PrepareAsync(offer, null, Token);

        Assert.Equal(UpdateRefusal.NoLongerOffered, install.Refusal);
        Assert.All(downloads.Requests, request => Assert.EndsWith("/latest.json", request.Uri.AbsolutePath, StringComparison.Ordinal));
        Assert.Empty(_platform.Prepared);
        AssertInstalledUntouched();
    }

    [Fact]
    public async Task A_package_whose_bytes_match_the_published_checksum_goes_to_the_platform_checks()
    {
        using var downloads = FakeDownloads.Release(_target, "1.0.1", _package);
        List<UpdateProgress> stages = [];

        using var updater = Updater(downloads, "1.0.0");
        var install = await updater.PrepareAsync(Offer("1.0.1"), new Recorder(stages), Token);

        Assert.True(install.IsReady);
        var prepared = Assert.Single(_platform.Prepared);
        Assert.Equal(_package, prepared.Bytes);
        Assert.Equal("keypaste-app-1.0.1-linux-x64.AppImage", Path.GetFileName(prepared.Package));
        Assert.Equal(
            ["https://dl.keypaste.com/latest.json", "https://dl.keypaste.com/v1.0.1/keypaste-app-1.0.1-linux-x64.AppImage.sha256", "https://dl.keypaste.com/v1.0.1/keypaste-app-1.0.1-linux-x64.AppImage"],
            downloads.Requests.Select(request => request.Uri.ToString()));
        Assert.Contains(stages, stage => stage.Stage == UpdateStage.Verifying);
        Assert.Equal(UpdateStage.Installing, stages[^1].Stage);
        AssertInstalledUntouched();
    }

    [Fact]
    public async Task A_check_names_the_feeds_release_even_when_it_is_not_offered()
    {
        using var downloads = FakeDownloads.Release(_target, "1.0.0", _package, "Fixes the idle lock.");
        using var updater = Updater(downloads, "1.0.0");

        var check = await updater.CheckAsync(Token);

        Assert.Null(check.Offer);
        Assert.Equal("1.0.0", check.Named?.Version.ToString());
        Assert.Equal("Fixes the idle lock.", check.Named?.Notes);
    }

    [Fact]
    public async Task A_package_kept_from_an_earlier_run_is_checked_again_without_downloading_it_again()
    {
        using var downloads = FakeDownloads.Release(_target, "1.0.1", _package);
        using (var first = Updater(downloads, "1.0.0"))
        {
            Assert.True((await first.PrepareAsync(Offer("1.0.1"), null, Token)).IsReady);
        }

        downloads.Requests.Clear();
        using var second = Updater(downloads, "1.0.0");
        var install = await second.PrepareAsync(Offer("1.0.1"), null, Token);

        Assert.True(install.IsReady);
        Assert.Equal(2, _platform.Prepared.Count);
        Assert.Equal(_package, _platform.Prepared[^1].Bytes);
        Assert.DoesNotContain(downloads.Requests, request => request.Uri.AbsolutePath.EndsWith(".AppImage", StringComparison.Ordinal));
        Assert.Contains(downloads.Requests, request => request.Uri.AbsolutePath.EndsWith(".sha256", StringComparison.Ordinal));
        AssertInstalledUntouched();
    }

    [Fact]
    public async Task A_kept_package_that_no_longer_matches_is_downloaded_again()
    {
        using var downloads = FakeDownloads.Release(_target, "1.0.1", _package);
        using var updater = Updater(downloads, "1.0.0");
        Assert.True((await updater.PrepareAsync(Offer("1.0.1"), null, Token)).IsReady);
        var kept = _platform.Prepared[0].Package;
        File.WriteAllBytes(kept, [1, 2, 3]);
        downloads.Requests.Clear();

        var install = await updater.PrepareAsync(Offer("1.0.1"), null, Token);

        Assert.True(install.IsReady);
        Assert.Equal(_package, _platform.Prepared[^1].Bytes);
        Assert.Contains(downloads.Requests, request => request.Uri.AbsolutePath.EndsWith(".AppImage", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Clearing_the_staging_removes_the_copy_readied_beside_the_installed_appimage()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "AppImages are Linux's");
        byte[] appImage = [0x7F, (byte)'E', (byte)'L', (byte)'F', 2, 1, 1, 0, (byte)'A', (byte)'I', 2, .. _package];
        using var downloads = FakeDownloads.Release(_target, "1.0.1", appImage);
        using var updater = new Updater(new UpdateClient(downloads, UpdateClient.Origin, "1.0.0"), FakeDownloads.Parse("1.0.0"), _target, Staging, new LinuxAppImageUpdate(new NoLauncher()));

        Assert.True((await updater.PrepareAsync(Offer("1.0.1"), null, Token)).IsReady);
        Assert.Equal(2, Directory.EnumerateFiles(_directory).Count());

        updater.ClearStaging();

        Assert.Equal([_target.InstalledPath], Directory.EnumerateFiles(_directory));
        Assert.False(Directory.Exists(Staging));
        AssertInstalledUntouched();
    }

    [Fact]
    public void Clearing_the_staging_asks_the_platform_to_remove_what_it_readied()
    {
        using var downloads = new FakeDownloads();
        using var updater = Updater(downloads, "1.0.0");

        updater.ClearStaging();

        Assert.Equal(1, _platform.Removed);
    }

    [Fact]
    public async Task Readying_a_later_release_removes_the_earlier_ones_package()
    {
        using var downloads = FakeDownloads.Release(_target, "1.0.1", _package);
        using var updater = Updater(downloads, "1.0.0");
        Assert.True((await updater.PrepareAsync(Offer("1.0.1"), null, Token)).IsReady);

        using var later = FakeDownloads.Release(_target, "1.0.2", _package);
        using var laterUpdater = Updater(later, "1.0.0");
        Assert.True((await laterUpdater.PrepareAsync(Offer("1.0.2"), null, Token)).IsReady);

        Assert.Equal(["1.0.2"], Directory.EnumerateDirectories(Staging).Select(Path.GetFileName));
    }

    [Fact]
    public async Task A_tampered_download_is_refused_and_leaves_the_app_and_no_file()
    {
        using var downloads = FakeDownloads.Release(_target, "1.0.1", _package);
        var tampered = (byte[])_package.Clone();
        tampered[150_000] ^= 0x01;
        downloads.Serve("v1.0.1/keypaste-app-1.0.1-linux-x64.AppImage", tampered);

        using var updater = Updater(downloads, "1.0.0");
        var install = await updater.PrepareAsync(Offer("1.0.1"), null, Token);

        Assert.Equal(UpdateRefusal.ChecksumMismatch, install.Refusal);
        Assert.Empty(_platform.Prepared);
        AssertInstalledUntouched();
        Assert.False(Directory.Exists(Staging));
    }

    [Fact]
    public async Task Preparing_again_after_a_refused_download_fetches_it_afresh_and_takes_a_good_one()
    {
        const string Package = "v1.0.1/keypaste-app-1.0.1-linux-x64.AppImage";
        using var downloads = FakeDownloads.Release(_target, "1.0.1", _package);
        var tampered = (byte[])_package.Clone();
        tampered[150_000] ^= 0x01;
        downloads.Serve(Package, tampered);
        using var updater = Updater(downloads, "1.0.0");
        Assert.Equal(UpdateRefusal.ChecksumMismatch, (await updater.PrepareAsync(Offer("1.0.1"), null, Token)).Refusal);

        downloads.Serve(Package, _package);
        var again = await updater.PrepareAsync(Offer("1.0.1"), null, Token);

        Assert.True(again.IsReady);
        Assert.Equal(2, downloads.Requests.Count(request => request.Uri.AbsolutePath == "/" + Package));
        Assert.Single(_platform.Prepared);
    }

    [Theory]
    [InlineData(UpdateKind.MacBundle, Architecture.Arm64, "keypaste-app-1.0.1-osx-arm64.dmg")]
    [InlineData(UpdateKind.MacBundle, Architecture.X64, "keypaste-app-1.0.1-osx-x64.dmg")]
    [InlineData(UpdateKind.WindowsInstaller, Architecture.X64, "keypaste-app-1.0.1-win-x64.msi")]
    [InlineData(UpdateKind.WindowsInstaller, Architecture.Arm64, "keypaste-app-1.0.1-win-arm64.msi")]
    [InlineData(UpdateKind.LinuxAppImage, Architecture.X64, "keypaste-app-1.0.1-linux-x64.AppImage")]
    [InlineData(UpdateKind.LinuxAppImage, Architecture.Arm64, "keypaste-app-1.0.1-linux-arm64.AppImage")]
    public async Task Each_installed_copy_downloads_the_package_built_for_its_own_cpu(UpdateKind kind, Architecture architecture, string package)
    {
        var target = _target with { Kind = kind, Architecture = architecture };
        using var downloads = FakeDownloads.Release(target, "1.0.1", _package);

        using var updater = Updater(downloads, "1.0.0", target);
        var install = await updater.PrepareAsync(Offer("1.0.1"), null, Token);

        Assert.True(install.IsReady);
        Assert.Equal(package, Path.GetFileName(Assert.Single(_platform.Prepared).Package));
        Assert.Equal(
            ["https://dl.keypaste.com/latest.json", $"https://dl.keypaste.com/v1.0.1/{package}.sha256", $"https://dl.keypaste.com/v1.0.1/{package}"],
            downloads.Requests.Select(request => request.Uri.ToString()));
    }

    [Theory]
    [InlineData(UpdateKind.MacBundle, Architecture.Arm64)]
    [InlineData(UpdateKind.MacBundle, Architecture.X64)]
    [InlineData(UpdateKind.WindowsInstaller, Architecture.X64)]
    [InlineData(UpdateKind.WindowsInstaller, Architecture.Arm64)]
    [InlineData(UpdateKind.LinuxAppImage, Architecture.X64)]
    [InlineData(UpdateKind.LinuxAppImage, Architecture.Arm64)]
    public async Task A_release_that_publishes_only_the_other_cpus_package_is_refused_without_fetching_it(UpdateKind kind, Architecture architecture)
    {
        var target = _target with { Kind = kind, Architecture = architecture };
        var other = target with { Architecture = architecture == Architecture.X64 ? Architecture.Arm64 : Architecture.X64 };
        using var downloads = FakeDownloads.Release(other, "1.0.1", _package);

        using var updater = Updater(downloads, "1.0.0", target);
        var install = await updater.PrepareAsync(Offer("1.0.1"), null, Token);

        Assert.Equal(UpdateRefusal.Unreachable, install.Refusal);
        Assert.DoesNotContain(downloads.Requests, request => request.Uri.AbsolutePath.Contains(other.Rid, StringComparison.Ordinal));
        Assert.Empty(_platform.Prepared);
        AssertInstalledUntouched();
    }

    [Theory]
    [InlineData("{0}  keypaste-app-1.0.1-linux-x64.AppImage.old\n")]
    [InlineData("{0}  keypaste-app-1.0.1-osx-arm64.dmg\n")]
    [InlineData("{0}  keypaste-app-1.0.1-linux-arm64.AppImage\n")]
    [InlineData("{0}  keypaste-app-1.0.2-linux-x64.AppImage\n")]
    [InlineData("{0} keypaste-app-1.0.1-linux-x64.AppImage\n")]
    [InlineData("{0}\n")]
    [InlineData("{0}  keypaste-app-1.0.1-linux-x64.AppImage\n{0}  keypaste-app-1.0.1-linux-x64.AppImage\n")]
    [InlineData("0000000000000000000000000000000000000000000000000000000000000000  keypaste-app-1.0.1-linux-x64.AppImage\n")]
    [InlineData("zz{1}  keypaste-app-1.0.1-linux-x64.AppImage\n")]
    public async Task A_checksum_mismatch_or_a_published_checksum_that_does_not_read_is_refused(string published)
    {
        using var downloads = FakeDownloads.Release(_target, "1.0.1", _package);
        var hash = Convert.ToHexStringLower(SHA256.HashData(_package));
        downloads.Serve("v1.0.1/keypaste-app-1.0.1-linux-x64.AppImage.sha256", string.Format(System.Globalization.CultureInfo.InvariantCulture, published, hash, hash[2..]));

        using var updater = Updater(downloads, "1.0.0");
        var install = await updater.PrepareAsync(Offer("1.0.1"), null, Token);

        Assert.Equal(UpdateRefusal.ChecksumMismatch, install.Refusal);
        Assert.Empty(_platform.Prepared);
        AssertInstalledUntouched();
        Assert.False(Directory.Exists(Staging));
    }

    [Fact]
    public async Task A_release_with_no_published_checksum_is_refused_before_its_package_is_fetched()
    {
        using var downloads = FakeDownloads.Release(_target, "1.0.1", _package);
        downloads.Answer("v1.0.1/keypaste-app-1.0.1-linux-x64.AppImage.sha256", () => new HttpResponseMessage(HttpStatusCode.NotFound));

        using var updater = Updater(downloads, "1.0.0");
        var install = await updater.PrepareAsync(Offer("1.0.1"), null, Token);

        Assert.Equal(UpdateRefusal.Unreachable, install.Refusal);
        Assert.Equal(2, downloads.Requests.Count);
        Assert.DoesNotContain(downloads.Requests, request => request.Uri.AbsolutePath.EndsWith(".AppImage", StringComparison.Ordinal));
        AssertInstalledUntouched();
    }

    [Theory]
    [InlineData("http://dl.keypaste.com/")]
    [InlineData("https://dl.keypaste.com:8443/")]
    [InlineData("https://keypaste.com/")]
    [InlineData("https://dl.keypaste.com.example.net/")]
    [InlineData("https://example.net/")]
    [InlineData("https://user@dl.keypaste.com/")]
    [InlineData("https://dl.keypaste.com/v1.0.1/")]
    [InlineData("https://127.0.0.1/")]
    public void Another_host_scheme_port_or_path_is_refused(string origin)
    {
        using var downloads = new FakeDownloads();

        Assert.Throws<ArgumentException>(() => new UpdateClient(downloads, new Uri(origin), "1.0.0"));
    }

    [Theory]
    [InlineData(HttpStatusCode.MovedPermanently)]
    [InlineData(HttpStatusCode.Found)]
    [InlineData(HttpStatusCode.TemporaryRedirect)]
    [InlineData(HttpStatusCode.PermanentRedirect)]
    public async Task A_redirect_to_another_host_is_not_followed(HttpStatusCode status)
    {
        using var downloads = FakeDownloads.Release(_target, "1.0.1", _package);
        HttpResponseMessage Elsewhere()
        {
            var response = new HttpResponseMessage(status);
            response.Headers.Location = new Uri("https://example.net/evil");
            return response;
        }

        downloads.Answer("latest.json", Elsewhere);
        downloads.Answer("v1.0.1/keypaste-app-1.0.1-linux-x64.AppImage", Elsewhere);
        using var updater = Updater(downloads, "1.0.0");

        Assert.False((await updater.CheckAsync(Token)).Answered);
        Assert.Equal(UpdateRefusal.Unreachable, (await updater.PrepareAsync(Offer("1.0.1"), null, Token)).Refusal);
        Assert.All(downloads.Requests, request => Assert.Equal("dl.keypaste.com", request.Uri.Host));
        Assert.Empty(_platform.Prepared);
        AssertInstalledUntouched();
    }

    [Fact]
    public async Task A_path_cannot_name_another_origin()
    {
        using var downloads = new FakeDownloads();
        var client = new UpdateClient(downloads, UpdateClient.Origin, "1.0.0");

        Assert.Null(await client.ReadAsync("//example.net/latest.json", 100, Token));
        Assert.Empty(downloads.Requests);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(100_000)]
    [InlineData(299_999)]
    public async Task An_interrupted_download_is_refused_and_leaves_the_app_and_no_file(int breakAt)
    {
        using var downloads = FakeDownloads.Release(_target, "1.0.1", _package);
        downloads.Answer("v1.0.1/keypaste-app-1.0.1-linux-x64.AppImage", () => BrokenBody.Response(_package, breakAt));

        using var updater = Updater(downloads, "1.0.0");
        var install = await updater.PrepareAsync(Offer("1.0.1"), null, Token);

        Assert.Equal(UpdateRefusal.Unreachable, install.Refusal);
        Assert.Empty(_platform.Prepared);
        AssertInstalledUntouched();
        Assert.False(Directory.Exists(Staging));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(299_999)]
    public async Task A_download_shorter_than_its_stated_length_is_refused_and_leaves_the_app_and_no_file(int delivered)
    {
        using var downloads = FakeDownloads.Release(_target, "1.0.1", _package);
        downloads.Answer("v1.0.1/keypaste-app-1.0.1-linux-x64.AppImage", () =>
        {
            var content = new ByteArrayContent(_package[..delivered]);
            content.Headers.ContentLength = _package.Length;
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = content };
        });

        using var updater = Updater(downloads, "1.0.0");
        var install = await updater.PrepareAsync(Offer("1.0.1"), null, Token);

        Assert.Equal(UpdateRefusal.Unreachable, install.Refusal);
        Assert.Empty(_platform.Prepared);
        AssertInstalledUntouched();
        Assert.False(Directory.Exists(Staging));
    }

    [Fact]
    public async Task A_cancelled_download_leaves_the_app_and_no_file()
    {
        using var downloads = FakeDownloads.Release(_target, "1.0.1", _package);
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(Token);
        downloads.Answer("v1.0.1/keypaste-app-1.0.1-linux-x64.AppImage", () =>
        {
            cancel.Cancel();
            return BrokenBody.Response(_package, 1000);
        });

        using var updater = Updater(downloads, "1.0.0");
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => updater.PrepareAsync(Offer("1.0.1"), null, cancel.Token));

        Assert.Empty(_platform.Prepared);
        AssertInstalledUntouched();
        Assert.False(Directory.Exists(Staging));
    }

    [Fact]
    public async Task An_install_this_account_may_not_replace_is_refused_before_any_request()
    {
        using var downloads = FakeDownloads.Release(_target, "1.0.1", _package);
        _platform.BeforeDownload = UpdateRefusal.NeedsAdministrator;

        using var updater = Updater(downloads, "1.0.0");
        var install = await updater.PrepareAsync(Offer("1.0.1"), null, Token);

        Assert.Equal(UpdateRefusal.NeedsAdministrator, install.Refusal);
        Assert.Empty(downloads.Requests);
        Assert.Empty(_platform.Prepared);
        AssertInstalledUntouched();
        Assert.False(Directory.Exists(Staging));
    }

    [Fact]
    public async Task A_platform_refusal_leaves_no_file()
    {
        using var downloads = FakeDownloads.Release(_target, "1.0.1", _package);
        _platform.Answer = UpdateRefusal.WrongPublisher;

        using var updater = Updater(downloads, "1.0.0");
        var install = await updater.PrepareAsync(Offer("1.0.1"), null, Token);

        Assert.Equal(UpdateRefusal.WrongPublisher, install.Refusal);
        AssertInstalledUntouched();
        Assert.False(Directory.Exists(Staging));
    }

    [Theory]
    [InlineData("")]
    [InlineData("[]")]
    [InlineData("""{"version":"1.0.1"}""")]
    [InlineData("""{"schema":2,"version":"1.0.1"}""")]
    [InlineData("""{"schema":1,"version":"v1.0.1"}""")]
    [InlineData("""{"schema":1,"version":"1.0"}""")]
    [InlineData("""{"schema":1,"version":"1.0.1+build"}""")]
    [InlineData("""{"schema":1,"version":"01.0.1"}""")]
    [InlineData("""{"schema":1,"version":1.1}""")]
    [InlineData("""{"schema":1,"version":"1.0.1","version":"9.0.0"}""")]
    [InlineData("""{"schema":1,"version":"1.0.1","notes":7}""")]
    public void A_feed_that_is_not_the_published_shape_is_not_read(string json) =>
        Assert.False(UpdateFeed.TryRead(System.Text.Encoding.UTF8.GetBytes(json), out _));

    [Fact]
    public void A_feeds_notes_are_one_safe_line_of_at_most_200_characters()
    {
        Assert.True(UpdateFeed.TryRead(System.Text.Encoding.UTF8.GetBytes($$"""{"schema":1,"version":"1.0.1","notes":"line‮one\nline two {{new string('x', 400)}}"}"""), out var feed));

        Assert.DoesNotContain('\n', feed.Notes!);
        Assert.DoesNotContain('‮', feed.Notes!);
        Assert.True(feed.Notes!.Length <= UpdateFeed.MaximumNotesLength);
        Assert.True(UpdateFeed.TryRead(System.Text.Encoding.UTF8.GetBytes("""{"schema":1,"version":"1.0.1","later":true}"""), out var plain));
        Assert.Null(plain.Notes);
        Assert.False(UpdateFeed.TryRead(new byte[UpdateFeed.MaximumBytes + 1], out _));
    }

    private static UpdateFeed Offer(string version) => new(FakeDownloads.Parse(version), null);

    private Updater Updater(FakeDownloads downloads, string running, UpdateTarget? target = null) =>
        new(new UpdateClient(downloads, UpdateClient.Origin, running), FakeDownloads.Parse(running), target ?? _target, Staging, _platform);

    private void AssertInstalledUntouched() => Assert.Equal(_installed, File.ReadAllBytes(_target.InstalledPath));

    private sealed class RecordingPlatform : IPlatformUpdate
    {
        internal UpdateRefusal? Answer { get; set; }

        internal UpdateRefusal? BeforeDownload { get; set; }

        internal List<(string Package, byte[] Bytes)> Prepared { get; } = [];

        internal int Removed { get; private set; }

        public void RemovePrepared(UpdateTarget target) => Removed++;

        public UpdateRefusal? RefusalBeforeDownload(UpdateTarget target) => BeforeDownload;

        public UpdateInstall Prepare(string package, SemanticVersion version, UpdateTarget target, string staging)
        {
            Prepared.Add((package, File.ReadAllBytes(package)));
            return Answer is { } refusal ? UpdateInstall.Refused(refusal) : UpdateInstall.Ready((_, _) => { });
        }
    }

    private sealed class NoLauncher : IUpdateLauncher
    {
        public void Start(string fileName, IReadOnlyList<string> arguments)
        {
        }
    }

    private sealed class Recorder(List<UpdateProgress> stages) : IProgress<UpdateProgress>
    {
        public void Report(UpdateProgress value) => stages.Add(value);
    }
}
