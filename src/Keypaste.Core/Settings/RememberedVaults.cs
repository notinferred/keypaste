using Keypaste.Core.Home;
using Keypaste.Core.Recent;

namespace Keypaste.Core.Settings;

/// <summary>
/// Every list on this computer that names a vault by its file: <c>recent.toml</c>, and the local account, the chosen vault, the kinds New
/// item made last and the vaults whose quick unlock is off in <c>app.toml</c>. Removing a vault or finding where it moved changes them all at once, so none of them offers it again.
/// </summary>
public static class RememberedVaults
{
    /// <summary>
    /// Forgets a vault everywhere it is listed. When it was the chosen vault, the most recently opened vault still there is
    /// chosen instead, then one the account holds, else none.
    /// </summary>
    /// <param name="home">The value of <c>KEYPASTE_HOME</c>, or null.</param>
    /// <param name="vaultPath">The vault, whose file stays where it is.</param>
    /// <returns>Whether every list was written; false when one could not be read or written.</returns>
    /// <exception cref="ArgumentException"><paramref name="vaultPath"/> is null or empty.</exception>
    public static bool Forget(string? home, string vaultPath)
    {
        ArgumentException.ThrowIfNullOrEmpty(vaultPath);

        var recentPath = KeypasteHome.RecentPath(home);
        var recent = RecentVaults.Load(recentPath);
        var keptRecent = RecentVaults.Forget(recent, vaultPath);
        var recentWritten = keptRecent.Count == recent.Count || RecentVaults.Save(recentPath, keptRecent);

        var settingsPath = KeypasteHome.SettingsPath(home);

        if (!AppSettings.TryLoad(settingsPath, out var settings))
        {
            return false;
        }

        List<string> held = [.. settings.AccountVaults.Where(path => !ChosenVault.Same(path, vaultPath))];
        var chosen = ChosenVault.Same(settings.Vault, vaultPath)
            ? keptRecent.Select(vault => vault.Path).Concat(held).FirstOrDefault(File.Exists)
            : settings.Vault;

        var kinds = settings.WithoutKindsIn(vaultPath).KindsUsed;
        var off = settings.WithQuickUnlockOff(vaultPath, false).QuickUnlockOff;

        if (held.Count == settings.AccountVaults.Count && chosen == settings.Vault && kinds.Count == settings.KindsUsed.Count && off.Count == settings.QuickUnlockOff.Count)
        {
            return recentWritten;
        }

        return AppSettings.Save(settingsPath, settings with { AccountVaults = held, Vault = chosen, KindsUsed = kinds, QuickUnlockOff = off }) && recentWritten;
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
        var recentWritten = !recent.Any(vault => ChosenVault.Same(vault.Path, from)) || RecentVaults.Save(recentPath, moved);

        var settingsPath = KeypasteHome.SettingsPath(home);

        if (!AppSettings.TryLoad(settingsPath, out var settings))
        {
            return false;
        }

        var holdsBoth = settings.AccountVaults.Any(path => ChosenVault.Same(path, full));
        List<string> held = [.. settings.AccountVaults
            .Where(path => !(holdsBoth && ChosenVault.Same(path, from)))
            .Select(path => ChosenVault.Same(path, from) ? full : path)];
        var chosen = ChosenVault.Same(settings.Vault, from) ? full : settings.Vault;

        var kinds = settings.WithKindsMoved(from, full).KindsUsed;
        var off = settings.WithQuickUnlockOffMoved(from, full).QuickUnlockOff;

        if (held.SequenceEqual(settings.AccountVaults, StringComparer.Ordinal) && chosen == settings.Vault && kinds.SequenceEqual(settings.KindsUsed)
            && off.SequenceEqual(settings.QuickUnlockOff, StringComparer.Ordinal))
        {
            return recentWritten;
        }

        return AppSettings.Save(settingsPath, settings with { AccountVaults = held, Vault = chosen, KindsUsed = kinds, QuickUnlockOff = off }) && recentWritten;
    }
}
