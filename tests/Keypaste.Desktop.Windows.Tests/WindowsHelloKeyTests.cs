using Keypaste.Core.Removal;
using Keypaste.Desktop.Session;
using Windows.Security.Credentials;
using Xunit;

namespace Keypaste.Desktop.Windows.Tests;

/// <summary>
/// The app's Windows build reads what Windows Hello answered about keypaste's key as whether it is there, without calling
/// Windows Hello, whose key only a person can make.
/// </summary>
[Trait("Level", "Unit")]
public sealed class WindowsHelloKeyTests
{
    [Fact]
    public void The_Windows_build_reaches_keypastes_key_only_on_Windows()
    {
        Assert.Equal(OperatingSystem.IsWindowsVersionAtLeast(10, 0, 19041), WindowsHelloKeys.ForThisProcess() is WindowsHelloKey);
    }

    [Fact]
    public void A_key_Windows_opened_is_there_one_it_did_not_find_is_not_and_any_other_answer_is_unknown()
    {
        Assert.Equal(new WindowsHelloKeyReading(WindowsHelloKeyPresence.Present), WindowsHelloKey.Reading(KeyCredentialStatus.Success));
        Assert.Equal(new WindowsHelloKeyReading(WindowsHelloKeyPresence.Absent), WindowsHelloKey.Reading(KeyCredentialStatus.NotFound));

        foreach (var status in new[] { KeyCredentialStatus.UnknownError, KeyCredentialStatus.SecurityDeviceLocked, KeyCredentialStatus.UserCanceled })
        {
            Assert.Equal(new WindowsHelloKeyReading(WindowsHelloKeyPresence.Unknown, $"Windows Hello answered {status}"), WindowsHelloKey.Reading(status));
        }
    }
}
