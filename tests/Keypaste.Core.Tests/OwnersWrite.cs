using Keypaste.Core.Agents;

namespace Keypaste.Core.Tests;

/// <summary>The write a vault's owner gives <see cref="Keypaste.Core.Ownership.SessionServerOptions.WriteEdit"/>, over a vault only the test edits.</summary>
internal static class OwnersWrite
{
    /// <summary>Makes a change and saves it, merging a save another program made meanwhile, as the app's write does.</summary>
    /// <param name="vault">The open vault.</param>
    /// <param name="apply">The change, answering whether there is something to save.</param>
    /// <param name="swap">Puts the merged copy in the open one's place.</param>
    /// <returns>What happened.</returns>
    internal static AgentSave Merging(Vault vault, Func<Vault, bool> apply, Action<Vault> swap)
    {
        if (!apply(vault))
        {
            return AgentSave.Unchanged;
        }

        try
        {
            vault.Save();
        }
        catch (VaultChangedOnDiskException)
        {
            swap(vault.MergeAnotherSave().Copy!);
        }

        return AgentSave.Saved;
    }

    /// <summary>Makes a change and saves it, taking back whatever it did not save, as the app's write does.</summary>
    /// <param name="vault">The open vault.</param>
    /// <param name="apply">The change, answering whether there is something to save.</param>
    /// <param name="fails">What the save fails with instead of saving, or null.</param>
    /// <returns>What happened.</returns>
    internal static AgentSave To(Vault vault, Func<Vault, bool> apply, AgentSave? fails = null)
    {
        var before = vault.Checkpoint();
        var saved = false;

        try
        {
            if (!apply(vault))
            {
                return AgentSave.Unchanged;
            }

            if (fails is not null)
            {
                return fails;
            }

            vault.Save();
            saved = true;
            return AgentSave.Saved;
        }
        catch (VaultNotSavedException refused)
        {
            return new AgentSave(AgentSaveOutcome.Failed, refused.Why);
        }
        finally
        {
            if (!saved && vault.HasChangedSince(before))
            {
                vault.Restore(before);
            }
        }
    }
}
