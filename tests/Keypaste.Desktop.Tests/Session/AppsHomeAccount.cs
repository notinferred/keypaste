using Keypaste.Core.Home;
using Keypaste.Core.Online;
using Keypaste.Core.Tests;
using Xunit;

namespace Keypaste.Desktop.Tests.Session;

/// <summary>The account of the process's home (<see cref="IsolatedHome"/>), which an app a test launches reads, forgotten once the test is over so the next app finds none.</summary>
/// <remarks>A test that uses it is in <see cref="ProcessHomeAccount"/>.</remarks>
internal sealed class AppsHomeAccount : IDisposable
{
    private AppsHomeAccount()
    {
    }

    internal static string Home => KeypasteHome.Resolve(Environment.GetEnvironmentVariable(KeypasteHome.EnvironmentVariable));

    internal static AppsHomeAccount SignedIn()
    {
        TestAccount.SignIn(Home);
        return new AppsHomeAccount();
    }

    /// <summary>No account yet, for a test that signs in through the app.</summary>
    internal static AppsHomeAccount SignedOut()
    {
        new AccountStore(Home).Forget();
        return new AppsHomeAccount();
    }

    public void Dispose() => new AccountStore(Home).Forget();
}

// An app a test launches signs in, and opens shares as, this one home's account, so tests that rely on it take turns.
[CollectionDefinition(nameof(ProcessHomeAccount))]
public sealed class ProcessHomeAccount;
