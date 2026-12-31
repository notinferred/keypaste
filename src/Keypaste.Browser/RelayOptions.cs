using System.Diagnostics.CodeAnalysis;
using System.IO.Pipes;
using Keypaste.Core;
using Keypaste.Core.Browser;
using Keypaste.Core.Home;
using Keypaste.Core.Ownership;
using Keypaste.Core.Settings;
using Keypaste.Messages.Ipc;

namespace Keypaste.Browser;

/// <summary>One vault whose owner the relay may reach: the vault, its owner's pipe and where the app locked on it listens.</summary>
/// <param name="Path">The vault, which every attach names.</param>
/// <param name="PipeName">Its owner's pipe.</param>
/// <param name="LockedAppName">Where the app listens while it is open and locked on the vault.</param>
/// <param name="UnlockName">Where the app locked on the vault listens for a paired browser's request to unlock and finish it.</param>
internal sealed record RelayVault(string Path, string PipeName, string LockedAppName, string UnlockName);

/// <summary>Who started the relay, and how it finds the vaults whose owners it may reach.</summary>
/// <param name="Identity">The KeePassXC-Browser build the browser named.</param>
/// <param name="Vaults">
/// The vaults to try, found again each time the relay attaches, because a browser keeps one relay running while the app opens,
/// closes and swaps vaults; none when no vault is held, chosen or in the account, which answers every request as locked.
/// </param>
/// <remarks>
/// One owner answers for every vault unlocked in its process, so the relay needs one that is unlocked, whichever: the app's
/// list spans its unlocked vaults and names its locked ones, and releases each login from its own vault. Trying each vault's pipe
/// in turn is what keeps one locked vault from making the extension say keypaste is locked.
/// </remarks>
internal sealed record RelayOptions(BrowserIdentity Identity, Func<IReadOnlyList<RelayVault>> Vaults)
{
    /// <summary>Starts the app installed with the relay when the person's click, in a paired browser or one not paired yet, finds keypaste closed; null starts nothing, as a command installed alone.</summary>
    internal ClosedApp? ClosedApp { get; init; }

    /// <summary>Lets the locked app at the other end of a connection come in front with its unlock, since the person pressed for it in the browser, which has the keyboard.</summary>
    internal Action<NamedPipeClientStream> PassForeground { get; init; } = ForegroundRight.PassTo;

    /// <summary>The clock the relay's own waits run on: its polls for an unlock, their deadline and its bound on an owner's answer; each pipe's connect is timed by the system.</summary>
    internal TimeProvider Clock { get; init; } = TimeProvider.System;

    /// <summary>
    /// Finds, at each attach, the vaults the app has unlocked now, then the vault from
    /// <c>KEYPASTE_VAULT</c> or chosen in <c>app.toml</c>, then the local account's others, and their pipes; a browser passes
    /// no flags. A set <c>KEYPASTE_APPROVER</c> names one owner's pipe, so it is the chosen vault's alone.
    /// </summary>
    /// <param name="identity">The build the browser named.</param>
    /// <param name="environment">Reads an environment variable.</param>
    /// <param name="options">The options, when the environment names nothing malformed.</param>
    /// <param name="problem">Why not, otherwise.</param>
    /// <returns>Whether the relay may start.</returns>
    internal static bool TryResolve(
        BrowserIdentity identity,
        Func<string, string?> environment,
        [NotNullWhen(true)] out RelayOptions? options,
        out string problem)
    {
        options = null;
        problem = string.Empty;

        var home = environment(KeypasteHome.EnvironmentVariable);
        var approver = environment(ApproverEndpoint.EnvironmentVariable);
        var named = environment(VaultLocation.EnvironmentVariable);

        try
        {
            // Checked before any vault is found, so a malformed name never waits for one.
            _ = ApproverEndpoint.Resolve(null, approver, null);
        }
        catch (ArgumentException ex)
        {
            problem = $"{ApproverEndpoint.EnvironmentVariable}: {ex.Message}";
            return false;
        }

        options = new RelayOptions(identity, () => Find(home, approver, named)) { ClosedApp = ClosedApp.ForThisProcess(KeypasteHome.Resolve(home)) };
        return true;
    }

    private static List<RelayVault> Find(string? home, string? approver, string? named)
    {
        var resolvedHome = KeypasteHome.Resolve(home);
        List<string> paths = [];

        void Add(string path)
        {
            if (!paths.Any(listed => ChosenVault.Same(listed, path)))
            {
                paths.Add(path);
            }
        }

        var anyOwner = approver is not { Length: > 0 };

        if (anyOwner)
        {
            foreach (var holder in VaultClaim.Holders(resolvedHome).Where(holder => holder.Kind is OwnerKind.DesktopApp))
            {
                Add(holder.VaultPath);
            }
        }

        // No vault is not fatal, as it is not for the bridge: each request is answered as locked, which the extension shows.
        if (VaultLocation.TryResolve(null, named, ChosenVault.Read(home), out var chosen, out _))
        {
            Add(chosen);
        }

        if (anyOwner)
        {
            foreach (var held in LocalAccount.Vaults(home))
            {
                Add(held);
            }
        }

        return [.. paths.Select(path => Vault(resolvedHome, approver, path)).OfType<RelayVault>()];
    }

    /// <summary>The vault with its pipes, or null for a path no vault can be named by, which is skipped rather than ending the relay.</summary>
    private static RelayVault? Vault(string home, string? approver, string path)
    {
        try
        {
            var vault = VaultIdentity.Of(home, path);
            return new RelayVault(path, ApproverEndpoint.Resolve(null, approver, vault.Key)!, LockedAppEndpoint.NameFor(vault), BrowserUnlockEndpoint.NameFor(vault));
        }
        catch (ArgumentException)
        {
            return null;
        }
    }
}
