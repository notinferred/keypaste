using Keypaste.Core.Browser;
using Keypaste.Desktop.ViewModels.Shell;

namespace Keypaste.Desktop.ViewModels.Settings;

/// <summary>
/// Settings › Browser's browsers: Turn on writes the manifest each browser reads to start keypaste for keypaste's
/// extension, and Turn off removes keypaste's own; every change reads all six again.
/// </summary>
/// <remarks>Turning on over another program's manifest asks first, since that program's cannot be put back.</remarks>
internal sealed partial class BrowserHostsViewModel : ObservableObject
{
    private readonly BrowserHosts? _hosts;

    /// <param name="hosts">The hosts, naming the keypaste a terminal finds; null when there is none to name.</param>
    /// <param name="unavailable">Why there is none, shown in place of the browsers.</param>
    internal BrowserHostsViewModel(BrowserHosts? hosts, string unavailable)
    {
        _hosts = hosts;
        UnavailableText = hosts is null ? $"keypaste can't be set up in browsers: {unavailable.TrimEnd('.')}." : string.Empty;

        ChangeCommand = new RelayCommand<BrowserHostRow>(Change, row => row is not null && _hosts is not null);
        CancelReplaceCommand = new RelayCommand<BrowserHostRow>(row => row!.IsConfirmingReplace = false, row => row is not null);
        ReplaceCommand = new RelayCommand<BrowserHostRow>(row => TurnOn(row!, replace: true), row => row is { ReplacesAnother: true } && _hosts is not null);

        Rows = Read();
        IsOpen = Rows.Any(row => row.NeedsAttention);
    }

    /// <summary>Whether the Browsers disclosure is open; it starts open while any browser needs attention.</summary>
    [ObservableProperty]
    internal partial bool IsOpen { get; set; }

    /// <summary>Turns a browser off when keypaste answers it, else on, asking first over another program.</summary>
    internal RelayCommand<BrowserHostRow> ChangeCommand { get; }

    internal RelayCommand<BrowserHostRow> CancelReplaceCommand { get; }

    /// <summary>Turns a browser on over another program's manifest, having been confirmed.</summary>
    internal RelayCommand<BrowserHostRow> ReplaceCommand { get; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Installed), nameof(HasInstalled), nameof(HasNoneInstalled), nameof(SharedText), nameof(HasSharedText))]
    internal partial IReadOnlyList<BrowserHostRow> Rows { get; private set; } = [];

    /// <summary>The browsers on this computer, the only ones listed, since one that isn't here has nothing to switch.</summary>
    internal IReadOnlyList<BrowserHostRow> Installed => [.. Rows.Where(row => row.IsInstalled)];

    internal bool HasInstalled => Rows.Any(row => row.IsInstalled);

    internal bool HasNoneInstalled => IsAvailable && !HasInstalled;

    internal bool IsAvailable => _hosts is not null;

    internal string UnavailableText { get; }

    /// <summary>Each group of browsers here that read one manifest, said once: LibreWolf with Firefox, and Brave with Chrome on Windows and macOS.</summary>
    internal string SharedText => string.Join(
        " ",
        Installed.Select(row => Installed.Select(other => other.Browser).Where(other => other == row.Browser || row.SharesWith.Contains(other)).Order().ToList())
            .Where(together => together.Count > 1)
            .Select(together => Names(together))
            .Distinct(StringComparer.Ordinal)
            .Select(names => $"{names} read one setting, so they turn on and off together."));

    internal bool HasSharedText => SharedText.Length > 0;

    /// <summary>Where what a change did is said: the window's floating notice.</summary>
    internal Action<string, ToastTone>? Toast { get; init; }

    private void Change(BrowserHostRow? row)
    {
        if (row is null || _hosts is null)
        {
            return;
        }

        if (row.IsOn)
        {
            Said(_hosts.TurnOff(row.Browser, waits: false), "off");
        }
        else if (row.ReplacesAnother)
        {
            row.IsConfirmingReplace = true;
        }
        else
        {
            TurnOn(row, replace: false);
        }
    }

    /// <summary>Reads the browsers again after the app's own check changed something, unless a replacement waits on its answer.</summary>
    internal void Refresh()
    {
        if (_hosts is not null && !Rows.Any(row => row.IsConfirmingReplace))
        {
            Rows = Read();
        }
    }

    // A replacement replaces only the program the person saw in the prompt; another one there since is left.
    private void TurnOn(BrowserHostRow row, bool replace) => Said(_hosts!.TurnOn(row.Browser, replace, replace ? row.Program : null, waits: false), "on");

    private void Said(HostChange change, string word)
    {
        var browser = change.Browser;
        var together = Rows.Single(row => row.Browser == browser).SharesWith;
        var with = together.Count switch
        {
            0 => string.Empty,
            1 => $" {together[0]} reads the same setting, so it is {word} too.",
            _ => $" {Names(together)} read the same setting, so they are {word} too.",
        };

        Toast?.Invoke(change switch
        {
            { Outcome: HostOutcome.On, Replaced: { } replaced } => $"{browser} now starts keypaste at {_hosts!.Program}, in place of {replaced}.{with}",
            { Outcome: HostOutcome.On } => $"{browser} now starts keypaste at {_hosts!.Program}.{with}",
            { Outcome: HostOutcome.Off } => $"{browser} no longer starts keypaste.{with}",
            { Outcome: HostOutcome.LeftOther } => $"{browser} starts another program, {change.Replaced}, which keypaste leaves as it is.",
            { Outcome: HostOutcome.Failed } => $"{browser} was not turned {word}: {change.Reason?.TrimEnd('.')}. Try again.",
            _ => $"{browser} is already {word}.",
        }, change.Outcome switch
        {
            HostOutcome.On or HostOutcome.Off => ToastTone.Success,
            HostOutcome.Failed => ToastTone.Warning,
            _ => ToastTone.Information,
        });

        Rows = Read();
    }

    private static string Names(IEnumerable<HostBrowser> browsers) => string.Join(" and ", browsers);

    private IReadOnlyList<BrowserHostRow> Read() => _hosts is null ? [] : [.. _hosts.Read().Select(status => new BrowserHostRow(status))];
}
