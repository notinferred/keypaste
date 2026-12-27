using Keypaste.Core.Install;
using Keypaste.Core.Login;

namespace Keypaste.Desktop.Preferences;

/// <summary>The desktop's one login item. Startup, Settings and removal take turns so a late registration can't undo a choice.</summary>
/// <param name="home">The user's keypaste folder, shared by copies with the same system login item.</param>
/// <param name="item">The system's entry, which alone says whether Open at login is on.</param>
internal sealed class LoginPreference(string home, ILoginItem item)
{
    private bool _refused;

    internal ILoginItem Item { get; } = item;

    /// <summary>What an uninstall waits for before looking for the entry.</summary>
    internal Task Work { get; private set; } = Task.CompletedTask;

    /// <summary>Whether to tell the person about a newly enabled entry at the next unlock.</summary>
    internal Task<bool> StartAsync(InstallRoute route, bool atLogin, bool settingsReadable) => Run(() =>
    {
        var change = LoginDefault.Apply(home, route, Item, atLogin, settingsReadable);
        _refused = change == LoginChange.Refused;
        return change == LoginChange.Added && Item.IsEnabled;
    });

    /// <summary>Reads the switch and its note together, after any change Settings asked for.</summary>
    internal Task<(bool On, bool Pending, bool Refused, bool Done)> ReadAsync(bool? change = null) => Run(() =>
    {
        var done = true;
        if (change is { } enable)
        {
            // A failed attempt from a disk image leaves the installed app its first start.
            if (!enable || !Item.RunsFromTemporaryLocation)
            {
                LoginDefault.Remember(home);
            }

            done = enable ? Item.Enable() : Item.Disable();
            _refused = false;
        }

        var pending = Item.AwaitsApproval;
        var on = pending || Item.IsEnabled;
        return (on, pending, !on && _refused, done);
    });

    // The window queues the work, but even a status read can take 200 ms on macOS.
    private Task<T> Run<T>(Func<T> work)
    {
        var preceding = Work;
        var next = Task.Run(async () =>
        {
            await preceding.ConfigureAwait(false);
            return work();
        });
        Work = next;
        return next;
    }
}
