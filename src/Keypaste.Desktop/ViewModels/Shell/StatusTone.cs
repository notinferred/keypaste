namespace Keypaste.Desktop.ViewModels.Shell;

/// <summary>
/// The main window once a vault is open: a titlebar, a sidebar, a content region and a toast.
/// </summary>
/// <remarks>
/// <para>
/// <b>Everything here is disposed on lock.</b> The whole shell leaves the visual tree rather than
/// being hidden, so "locked" has exactly one meaning and nothing that was derived from an open
/// vault can survive it. The sidebar's counts and project names are derived from the vault too,
/// and go with it.
/// </para>
/// <para>
/// <b>The sidebar reads names and counts, never values.</b> A count comes from the entry list the
/// Items screen reads or from the project catalog, and is dropped the moment it is counted.
/// </para>
/// </remarks>
/// <summary>How a status dot is drawn.</summary>
internal enum StatusTone
{
    /// <summary>All is as it should be.</summary>
    Ok = 0,

    /// <summary>Saving or merging is still to come: drawn idle, since the view's one amber is its primary action.</summary>
    Pending = 1,

    /// <summary>Something is wrong.</summary>
    Danger = 2,

    /// <summary>Nothing to report.</summary>
    Muted = 3,
}
