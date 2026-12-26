using Keypaste.Core.Home;
using Keypaste.Core.Recent;
using Keypaste.Core.SiteIcons;

namespace Keypaste.Core.Settings;

/// <summary>
/// Every list on this computer that names a vault by its file: <c>recent.toml</c>, and the local account, the chosen vault and the vaults
/// whose quick unlock was turned on or off in <c>app.toml</c>. Removing a vault or finding where it moved changes them all at once, so none of them offers it again.
/// </summary>
public static class RememberedVaults
{
    /// <summary>
    /// Forgets a vault everywhere it is listed, and deletes the website icons saved for it. When it was the chosen vault, the most recently opened vault still there is
    /// chosen instead, then one the account holds, else none.
    /// </summary>
    /// <param name="home">The value of <c>KEYPASTE_HOME</c>, or null.</param>
    /// <param name="vaultPath">The vault, whose file stays where it is.</param>
    /// <returns>Whether every list was written; false when one could not be read or written.</returns>
    /// <exception cref="ArgumentException"><paramref name="vaultPath"/> is null or empty.</exception>
    public static bool Forget(string? home, string vaultPath)
    {
        ArgumentException.ThrowIfNullOrEmpty(vaultPath);

        SavedSiteIcons.Delete(KeypasteHome.Resolve(home), Identity(home, vaultPath));

        var recentPath = KeypasteHome.RecentPath(home);
        var recent = RecentVaults.Load(recentPath);
        var keptRecent = RecentVaults.Forget(recent, vaultPath);
        var recentWritten = keptRecent.Count == recent.Count || RecentVaults.Save(recentPath, keptRecent);

        var settingsPath = KeypasteHome.SettingsPath(home);
        using var turn = AppSettings.Writing.EnterScope();

        if (!AppSettings.TryLoad(settingsPath, out var settings))
        {
            return false;
        }

        List<string> held = [.. settings.AccountVaults.Where(path => !ChosenVault.Same(path, vaultPath))];
        var chosen = ChosenVault.Same(settings.Vault, vaultPath)
            ? keptRecent.Select(vault => vault.Path).Concat(held).FirstOrDefault(File.Exists)
            : settings.Vault;

        var choices = settings.WithQuickUnlock(Identity(home, vaultPath), null).QuickUnlock;

        if (held.Count == settings.AccountVaults.Count && chosen == settings.Vault && choices.Count == settings.QuickUnlock.Count)
        {
            return recentWritten;
        }

        return AppSettings.Save(settingsPath, settings with { AccountVaults = held, Vault = chosen, QuickUnlock = choices }) && recentWritten;
    }

    /// <summary>
    /// Points every list that names a vault's old file at where the person found it: its recent entry keeps its key file and
    /// YubiKey slot, and the account and the chosen vault name the new file in its place.
    /// </summary>
    /// <param name="home">The value of <c>KEYPASTE_HOME</c>, or null.</param>
    /// <param name="from">The file the lists name, which is gone.</param>
    /// <param name="to">Where the vault is now.</param>
    /// <returns>Whether every list was written; false when one could not be read or written.</returns>
    /// <exception cref="ArgumentException"><paramref name="from"/> or <paramref name="to"/> is null or empty.</exception>
    public static bool Relocate(string? home, string from, string to)
    {
        ArgumentException.ThrowIfNullOrEmpty(from);
        ArgumentException.ThrowIfNullOrEmpty(to);

        var full = Path.GetFullPath(to);
        var recentPath = KeypasteHome.RecentPath(home);
        var recent = RecentVaults.Load(recentPath);
        var listsBoth = recent.Any(vault => ChosenVault.Same(vault.Path, full));
        IReadOnlyList<RecentVault> moved = [.. recent
            .Where(vault => !(listsBoth && ChosenVault.Same(vault.Path, from)))
            .Select(vault => ChosenVault.Same(vault.Path, from) ? vault with { Path = full } : vault)];
        // Its identity goes with its path, so what was saved under the old one would never be read again.
        SavedSiteIcons.Delete(KeypasteHome.Resolve(home), Identity(home, from));

        var recentWritten = !recent.Any(vault => ChosenVault.Same(vault.Path, from)) || RecentVaults.Save(recentPath, moved);

        var settingsPath = KeypasteHome.SettingsPath(home);
        using var turn = AppSettings.Writing.EnterScope();

        if (!AppSettings.TryLoad(settingsPath, out var settings))
        {
            return false;
        }

        var holdsBoth = settings.AccountVaults.Any(path => ChosenVault.Same(path, full));
        List<string> held = [.. settings.AccountVaults
            .Where(path => !(holdsBoth && ChosenVault.Same(path, from)))
            .Select(path => ChosenVault.Same(path, from) ? full : path)];
        var chosen = ChosenVault.Same(settings.Vault, from) ? full : settings.Vault;

        var choices = settings.WithQuickUnlockMoved(Identity(home, from), Identity(home, full)).QuickUnlock;

        if (held.SequenceEqual(settings.AccountVaults, StringComparer.Ordinal) && chosen == settings.Vault
            && choices.SequenceEqual(settings.QuickUnlock))
        {
            return recentWritten;
        }

        return AppSettings.Save(settingsPath, settings with { AccountVaults = held, Vault = chosen, QuickUnlock = choices }) && recentWritten;
    }

    /// <summary>Empties the recent vaults, and deletes the website icons saved for every vault.</summary>
    /// <param name="home">The value of <c>KEYPASTE_HOME</c>, or null.</param>
    public static void ClearRecent(string? home)
    {
        RecentVaults.Save(KeypasteHome.RecentPath(home), []);
        SavedSiteIcons.DeleteAll(KeypasteHome.Resolve(home));
    }

    /// <summary>Forgets what was chosen for a vault's quick unlock alone, so it is off and may be suggested again.</summary>
    /// <param name="home">From <see cref="KeypasteHome.Resolve"/>.</param>
    /// <param name="vault">The vault.</param>
    internal static void ForgetQuickUnlock(string home, VaultIdentity vault)
    {
        var settingsPath = KeypasteHome.SettingsPath(home);
        using var turn = AppSettings.Writing.EnterScope();

        if (AppSettings.TryLoad(settingsPath, out var settings) && settings.QuickUnlockChoiceFor(vault) is not null)
        {
            AppSettings.Save(settingsPath, settings.WithQuickUnlock(vault, null));
        }
    }

    private static VaultIdentity Identity(string? home, string vaultPath) => VaultIdentity.Of(KeypasteHome.Resolve(home), vaultPath);
}
