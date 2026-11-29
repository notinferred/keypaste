using Keypaste.Core.Account;
using Keypaste.Core.Audit;

namespace Keypaste.Core.Health;

/// <summary>Which keypaste account this computer is signed in to, read from <c>account.json</c> alone; the service is not asked.</summary>
public static class AccountReading
{
    private const string _subject = "account";

    /// <summary>What doctor says of the sign-in: the address, or that share links on keypaste.com need one.</summary>
    /// <param name="home"><c>KEYPASTE_HOME</c>, or null for the default home.</param>
    /// <returns>The finding.</returns>
    public static HealthFinding Read(string? home)
    {
        var store = new AccountStore(KeypasteHome.Resolve(home));

        if (store.ReadAsIs() is { } account)
        {
            return new HealthFinding(HealthArea.Account, _subject, HealthStatus.Ok, $"signed in as {account.Email}");
        }

        return File.Exists(store.Path)
            ? new HealthFinding(HealthArea.Account, _subject, HealthStatus.Note, "account.json does not read as a sign-in, so this computer is signed out")
            {
                Where = store.Path,
                Fix = "run `keypaste account login`, which replaces it",
            }
            : new HealthFinding(HealthArea.Account, _subject, HealthStatus.Note, "not signed in; share links on keypaste.com need a free keypaste account")
            {
                Fix = "run `keypaste account login`",
            };
    }
}
