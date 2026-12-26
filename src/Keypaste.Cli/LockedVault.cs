using Keypaste.Core.Home;
using Keypaste.Core.Ownership;

namespace Keypaste.Cli;

/// <summary>
/// What <c>keypaste lock</c> asks an app locked on a vault.
/// </summary>
/// <remarks>Nothing here opens the vault or reads a password: the password is typed only into keypaste's own window (THREATS.md T-7).</remarks>
internal static class LockedVault
{
    /// <summary>Whether the app takes connections for <paramref name="vaultPath"/> while locked on it.</summary>
    /// <param name="vaultPath">The vault.</param>
    /// <param name="context">The terminal.</param>
    /// <param name="cancellationToken">Ends the attempt.</param>
    internal static ValueTask<bool> AppAnswersAsync(string vaultPath, CliContext context, CancellationToken cancellationToken) =>
        VaultConnection.LockedAppAnswersAsync(KeypasteHome.Resolve(context.Environment.Get(KeypasteHome.EnvironmentVariable)), vaultPath, cancellationToken);

    /// <summary>Ends an unlock of <paramref name="vaultPath"/> under way in the app, for <c>keypaste lock</c>.</summary>
    /// <param name="vaultPath">The vault.</param>
    /// <param name="context">The terminal.</param>
    /// <param name="outOfReach">Told when an app is there and this process could not reach it.</param>
    /// <param name="cancellationToken">Ends the exchange.</param>
    /// <returns>As <see cref="LockedAppEndpoint.LockAsync"/> says.</returns>
    internal static Task<bool?> EndUnlockAsync(string vaultPath, CliContext context, Action outOfReach, CancellationToken cancellationToken) =>
        LockedAppEndpoint.LockAsync(NameFor(vaultPath, context), cancellationToken, outOfReach);

    private static string NameFor(string vaultPath, CliContext context) =>
        LockedAppEndpoint.NameFor(VaultIdentity.Of(Home(context), vaultPath));

    private static string Home(CliContext context) => KeypasteHome.Resolve(context.Environment.Get(KeypasteHome.EnvironmentVariable));
}
