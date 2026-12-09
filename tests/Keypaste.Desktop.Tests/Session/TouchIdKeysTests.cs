using System.Runtime.Versioning;
using Keypaste.Desktop.Session;
using Xunit;

namespace Keypaste.Desktop.Tests.Session;

/// <summary>
/// Help › Uninstall keypaste… finds and deletes Touch ID's keys under every home and nothing else the keychain holds, through
/// a keychain that answers as each test decides, so no test reaches the real one.
/// </summary>
[SupportedOSPlatform("macos")]
[Trait("Level", "Unit")]
public sealed class TouchIdKeysTests
{
    private static readonly string _thisHome = TouchId.ServicePrefix + "0123456789abcdef";
    private static readonly string _otherHome = TouchId.ServicePrefix + "fedcba9876543210";
    private const string _notTouchIds = "com.keypaste.app.something-else";

    [Fact]
    public void Keys_under_any_home_are_found_and_each_homes_are_deleted_leaving_every_other_item()
    {
        Assert.SkipUnless(OperatingSystem.IsMacOS(), "Touch ID is macOS's.");

        var keychain = new FakeKeychain { Services = [_thisHome, _notTouchIds, _otherHome] };
        var keys = new TouchIdKeys(keychain);

        Assert.True(keys.Any(out var reason));
        Assert.Null(reason);

        Assert.Null(keys.DeleteAll());

        Assert.Equal([_thisHome, _otherHome], keychain.Deleted);
        Assert.Equal([_notTouchIds], keychain.Services);
        Assert.False(keys.Any(out _));
    }

    [Theory]
    [InlineData(TouchId.ItemNotFound)]
    [InlineData(TouchId.MissingEntitlement)]
    public void A_keychain_holding_none_or_not_admitting_this_build_holds_no_key_and_deletes_nothing(int status)
    {
        Assert.SkipUnless(OperatingSystem.IsMacOS(), "Touch ID is macOS's.");

        var keychain = new FakeKeychain { ListStatus = status };
        var keys = new TouchIdKeys(keychain);

        Assert.False(keys.Any(out var reason));
        Assert.Null(reason);
        Assert.Null(keys.DeleteAll());
        Assert.Empty(keychain.Deleted);
    }

    [Fact]
    public void Asked_for_keypaste_uninstall_a_keychain_not_admitting_this_build_could_not_be_checked_and_deletes_nothing()
    {
        Assert.SkipUnless(OperatingSystem.IsMacOS(), "Touch ID is macOS's.");

        var keychain = new FakeKeychain { Services = [_thisHome], ListStatus = TouchId.MissingEntitlement };
        var keys = new TouchIdKeys(keychain, unadmittedHoldsNone: false);

        Assert.False(keys.Any(out var reason));
        Assert.Equal("the keychain did not admit this copy of keypaste-app, status -34018", reason);
        Assert.Equal(reason, keys.DeleteAll());
        Assert.Empty(keychain.Deleted);

        using var stderr = new StringWriter();
        Assert.True(TouchIdKeysCommand.TryRun(["--touch-id-keys", "read"], keys, stderr, out var exitCode));
        Assert.Equal(Core.Removal.KeyThroughApp.Failed, exitCode);
        Assert.Equal(reason, stderr.ToString().Trim());
    }

    [Fact]
    public void Only_other_items_in_the_keychain_is_no_key()
    {
        Assert.SkipUnless(OperatingSystem.IsMacOS(), "Touch ID is macOS's.");

        Assert.False(new TouchIdKeys(new FakeKeychain { Services = [_notTouchIds] }).Any(out var reason));
        Assert.Null(reason);
    }

    [Fact]
    public void A_keychain_that_could_not_be_read_says_so_and_deletes_nothing()
    {
        Assert.SkipUnless(OperatingSystem.IsMacOS(), "Touch ID is macOS's.");

        var keychain = new FakeKeychain { Services = [_thisHome], ListStatus = TouchId.NotAvailable };
        var keys = new TouchIdKeys(keychain);

        Assert.False(keys.Any(out var reason));
        Assert.Equal("the keychain refused, status -25291", reason);
        Assert.Equal("the keychain refused, status -25291", keys.DeleteAll());
        Assert.Empty(keychain.Deleted);
    }

    [Fact]
    public void A_refused_delete_says_why_and_every_other_home_is_still_deleted_and_a_key_already_gone_counts_as_deleted()
    {
        Assert.SkipUnless(OperatingSystem.IsMacOS(), "Touch ID is macOS's.");

        var keychain = new FakeKeychain { Services = [_thisHome, _otherHome], DeleteStatus = { [_thisHome] = TouchId.InteractionNotAllowed, [_otherHome] = TouchId.ItemNotFound } };

        Assert.Equal("the keychain refused, status -25308", new TouchIdKeys(keychain).DeleteAll());
        Assert.Equal([_thisHome, _otherHome], keychain.Deleted);
    }

    [Fact]
    public void A_failure_to_reach_the_system_is_reported_and_reads_as_a_keychain_that_is_not_there()
    {
        Assert.SkipUnless(OperatingSystem.IsMacOS(), "Touch ID is macOS's.");

        var reported = new List<string>();
        var keys = new TouchIdKeys(new FakeKeychain { Throws = true }, (_, site) => reported.Add(site));

        Assert.False(keys.Any(out var reason));
        Assert.Equal("the keychain refused, status -25291", reason);
        Assert.Equal([CrashReporting.TouchIdSite], reported);
    }

    /// <summary>A keychain of services in memory that records each delete.</summary>
    private sealed class FakeKeychain : ITouchIdKeychain
    {
        internal List<string> Services { get; init; } = [];

        internal int ListStatus { get; init; } = TouchId.Succeeded;

        internal Dictionary<string, int> DeleteStatus { get; } = [];

        internal List<string> Deleted { get; } = [];

        internal bool Throws { get; init; }

        public int ListServices(out IReadOnlyList<string> services)
        {
            if (Throws)
            {
                throw new DllNotFoundException("Security.framework");
            }

            services = ListStatus == TouchId.Succeeded ? [.. Services] : [];
            return Services.Count == 0 && ListStatus == TouchId.Succeeded ? TouchId.ItemNotFound : ListStatus;
        }

        public int DeleteService(string service)
        {
            Deleted.Add(service);

            if (DeleteStatus.TryGetValue(service, out var status))
            {
                return status;
            }

            Services.Remove(service);
            return TouchId.Succeeded;
        }
    }
}
