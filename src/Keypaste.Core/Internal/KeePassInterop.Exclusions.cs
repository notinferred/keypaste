extern alias KeePass;

using KeePass::KeePassLib;

namespace Keypaste.Core.Internal;

internal sealed partial class KeePassInterop
{
    /// <summary>Whether the one entry with this name is left out of Security's checks and hidden from browser fill by its own marks, or null when no entry has that name.</summary>
    /// <exception cref="VaultException">More than one entry answers to that name.</exception>
    internal ItemExclusions? ReadExclusions(EntryName name)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        return Locate(name) is { } found
            ? new ItemExclusions(IsLeftOutOfChecks(found.Entry), found.Entry.CustomData.Get(_browserHideEntry) == "true") { HiddenByFolder = HidesItsEntries(found.Group) }
            : null;
    }

    /// <summary>Whether a group's <c>BrowserHideEntry</c>, as KeePassXC resolves it from the root down, hides the entries in it.</summary>
    private static bool HidesItsEntries(PwGroup group)
    {
        List<PwGroup> line = [];

        for (PwGroup? current = group; current is not null; current = current.ParentGroup)
        {
            line.Add(current);
        }

        line.Reverse();
        return line.Aggregate(BrowserGroupSettings.Unset, (settings, each) => BrowserGroupSettings.Of(each, settings)).Hide == true;
    }

    /// <summary>Leaves the entry out of Security's checks, as KDBX 4.1's <c>QualityCheck</c> off, or puts it back, as one edit with one history revision.</summary>
    /// <returns>0 when there is no such entry or it is already so, otherwise 1.</returns>
    /// <remarks>Putting it back also drops KeePassXC 2.6's <c>KnownBad</c>, which leaves it out as well.</remarks>
    /// <exception cref="VaultException">More than one entry answers to that name.</exception>
    internal int SetLeftOutOfChecks(EntryName name, bool leftOut)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        if (Locate(name) is not { } found || IsLeftOutOfChecks(found.Entry) == leftOut)
        {
            return 0;
        }

        KeepRevision(found.Entry);
        found.Entry.QualityCheck = !leftOut;

        if (!leftOut)
        {
            found.Entry.CustomData.Remove(_excludedFromReports);
        }

        MarkEdited(found.Entry);
        return 1;
    }

    /// <summary>Hides the entry from browser fill, as KeePassXC's <c>BrowserHideEntry</c>, or offers it again, as one edit with one history revision.</summary>
    /// <returns>0 when there is no such entry or its own mark already says so, otherwise 1.</returns>
    /// <remarks>Offering it again removes the entry's own mark; a group above that hides it still does.</remarks>
    /// <exception cref="VaultException">More than one entry answers to that name.</exception>
    internal int SetHiddenFromBrowsers(EntryName name, bool hidden)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        if (Locate(name) is not { } found || (found.Entry.CustomData.Get(_browserHideEntry) == "true") == hidden)
        {
            return 0;
        }

        KeepRevision(found.Entry);

        if (hidden)
        {
            found.Entry.CustomData.Set(_browserHideEntry, "true");
        }
        else
        {
            found.Entry.CustomData.Remove(_browserHideEntry);
        }

        MarkEdited(found.Entry);
        return 1;
    }

    private static bool IsLeftOutOfChecks(PwEntry entry) => !entry.QualityCheck || entry.CustomData.Get(_excludedFromReports) == "true";
}
