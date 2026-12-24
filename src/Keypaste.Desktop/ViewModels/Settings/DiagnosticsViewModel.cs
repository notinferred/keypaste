using System.Collections.ObjectModel;
using System.Globalization;
using Keypaste.Core;
using Keypaste.Core.Home;
using Keypaste.Desktop.Clipboard;
using Keypaste.Desktop.Resources;
using Keypaste.Desktop.Session;
using Keypaste.Desktop.ViewModels.Shell;

namespace Keypaste.Desktop.ViewModels.Settings;

/// <summary>
/// Settings › About › Diagnostics: the paths and version this app is using, and crash reports: whether they are sent, and those waiting.
/// </summary>
/// <remarks>
/// The cheapest support tool this project will ever build. Nearly every "it can't find my vault" is
/// answered by showing which paths are actually in use and whether an environment variable is
/// overriding them.
/// </remarks>
internal sealed partial class DiagnosticsViewModel : ObservableObject
{
    private readonly AppVaultSession _session;
    private readonly string? _home;
    private readonly CrashReporting? _crashes;
    private readonly AppAuthority? _authority;
    private readonly ClipboardCountdown? _clipboard;

    internal DiagnosticsViewModel(AppVaultSession session, string? home, CrashReporting? crashes = null, AppAuthority? authority = null, ClipboardCountdown? clipboard = null)
    {
        ArgumentNullException.ThrowIfNull(session);

        _authority = authority;
        _clipboard = clipboard;

        _session = session;
        _home = home;
        _crashes = crashes;
        CopyCommand = new AsyncRelayCommand(CopyAsync, () => _clipboard is not null);
        ReadReports();
    }

    /// <summary>The vault that is open.</summary>
    internal string VaultPath => _session.VaultPath ?? "none";

    /// <summary>Where the machine-local files live.</summary>
    internal string HomePath => KeypasteHome.Resolve(_home);

    /// <summary>Whether <c>KEYPASTE_HOME</c> chose that folder, said under it only when it did.</summary>
    internal bool HomeIsOverridden => !string.IsNullOrEmpty(_home);

    /// <summary>Whether an unlock of this app answers agents, in words; which process and unlock is the tooltip, for a support request.</summary>
    internal string AnsweringAgents => _authority?.Status is AuthorityStatus.Serving ? Strings.Yes : Strings.No;

    internal string AnsweringAgentsDetail => _authority?.Status is AuthorityStatus.Serving serving
        ? string.Create(CultureInfo.InvariantCulture, $"process {serving.Owner.ProcessId} · unlock {serving.Session}")
        : string.Empty;

    /// <summary>The app's version as a release names it, for a bug report.</summary>
#pragma warning disable CA1822
    internal string Version => CoreInfo.Version;
#pragma warning restore CA1822

    /// <summary>Copies every row above as text, for a support request.</summary>
    internal AsyncRelayCommand CopyCommand { get; }

    /// <summary>Whether the app composed crash reports, so their group is shown.</summary>
    internal bool HasCrashReports => _crashes is not null;

    /// <summary>Whether crash reports are sent; turning it off deletes the reports waiting.</summary>
    internal bool SendCrashReports
    {
        get => _crashes?.IsOn == true;
        set
        {
            if (_crashes is not { } crashes || value == crashes.IsOn)
            {
                return;
            }

            var why = crashes.SetSending(value);
            OnPropertyChanged();
            ReadReports();
            if (why is not null)
            {
                Toast?.Invoke(why, ToastTone.Warning);
                ShowAgain?.Invoke();
            }
        }
    }

    /// <summary>Shows Diagnostics anew after a change wasn't kept, since the switch shows what was pressed; set by the shell.</summary>
    internal Action? ShowAgain { get; init; }

    /// <summary>Where a setting that could not be kept is said: the window's floating notice.</summary>
    internal Action<string, ToastTone>? Toast { get; init; }

    /// <summary>The crash reports waiting to be sent, oldest first.</summary>
    internal ObservableCollection<CrashReportRow> Reports { get; } = [];

    internal bool HasReports => Reports.Count > 0;

    /// <summary>How many reports wait, and what becomes of them.</summary>
    internal string ReportsSummary => _crashes switch
    {
        null => string.Empty,
        { IsOn: false } when Reports.Count == 0 => "Send crash reports is off, so none are kept.",
        _ when Reports.Count == 0 => "No crash reports are waiting to be sent.",
        _ => UseText.CrashReportsWaiting(Reports.Count) + Where(),
    };

    private string Where() => _crashes switch
    {
        { IsOn: false } => " Send crash reports is off, so none of them is sent.",
        { Endpoint: null } => " This copy of keypaste was not built as one of its packages, so it sends none of them.",
        _ => string.Empty,
    };

    private async Task CopyAsync()
    {
        if (_clipboard is null)
        {
            return;
        }

        var text = string.Join(
            Environment.NewLine,
            $"{Strings.Version}: {Version}",
            $"{Strings.Vault}: {VaultPath}",
            $"{Strings.KeypasteHome}: {HomePath}{(HomeIsOverridden ? $" ({Strings.SetByKeypasteHome})" : string.Empty)}",
            $"{Strings.AnsweringAgents}: {AnsweringAgents}{(AnsweringAgentsDetail.Length > 0 ? $" ({AnsweringAgentsDetail})" : string.Empty)}");

        await _clipboard.CopyPlainAsync(text, Strings.Diagnostics).ConfigureAwait(true);
    }

    private void ReadReports()
    {
        Reports.Clear();

        foreach (var report in _crashes?.Waiting() ?? [])
        {
            Reports.Add(new CrashReportRow(report, Delete));
        }

        OnPropertyChanged(nameof(ReportsSummary));
        OnPropertyChanged(nameof(HasReports));
    }

    private void Delete(CrashReportRow row)
    {
        _crashes?.Delete(row.Report);
        ReadReports();
    }
}
