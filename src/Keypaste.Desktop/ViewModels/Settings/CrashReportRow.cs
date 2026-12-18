using System.Globalization;
using System.Text.Json;
using Keypaste.Core.CrashReports;
using Keypaste.Desktop.Resources;

namespace Keypaste.Desktop.ViewModels.Settings;

/// <summary>A crash report waiting to be sent: a row naming when and what failed, whose View shows the exact bytes that would be sent.</summary>
internal sealed partial class CrashReportRow : ObservableObject
{
    internal CrashReportRow(CrashReport report, Action<CrashReportRow> delete)
    {
        ArgumentNullException.ThrowIfNull(report);
        ArgumentNullException.ThrowIfNull(delete);

        Report = report;
        (Day, Kind) = Parts(report);
        Title = $"Crash on {Day} · {Kind}";
        AskDeleteCommand = new RelayCommand(() => IsConfirming = true);
        CancelDeleteCommand = new RelayCommand(() => IsConfirming = false);
        DeleteCommand = new RelayCommand(() => delete(this));
        ViewCommand = new RelayCommand(() => IsViewing = true);
        CloseViewCommand = new RelayCommand(() => IsViewing = false);
    }

    internal CrashReport Report { get; }

    /// <summary>The report's JSON, byte for byte what the request carries.</summary>
    internal string Json => Report.Text;

    /// <summary>When and what failed: Crash on 2026-11-19 · InvalidOperationException.</summary>
    internal string Title { get; }

    /// <summary>The row's name: Crash on 15 Dec 2026, or the question its delete asks.</summary>
    internal string Named => IsConfirming ? Strings.DeleteThisReportItWontBeSent : $"Crash on {Day}";

    /// <summary>What failed, the row's value: InvalidOperationException.</summary>
    internal string Kind { get; }

    private string Day { get; }

    /// <summary>Whether the sheet showing the JSON is open.</summary>
    [ObservableProperty]
    internal partial bool IsViewing { get; private set; }

    internal RelayCommand ViewCommand { get; }

    internal RelayCommand CloseViewCommand { get; }

    /// <summary>Whether the row is asking to confirm its delete, which cannot be undone.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Shown), nameof(Named))]
    internal partial bool IsConfirming { get; private set; }

    /// <summary>The row's words: what failed, or the question its delete asks.</summary>
    internal string Shown => IsConfirming ? Strings.DeleteThisReportItWontBeSent : Title;

    /// <summary>Asks before deleting the report.</summary>
    internal RelayCommand AskDeleteCommand { get; }

    /// <summary>Takes the question back.</summary>
    internal RelayCommand CancelDeleteCommand { get; }

    /// <summary>Deletes the report without sending it.</summary>
    internal RelayCommand DeleteCommand { get; }

    // The day as the design writes it, 15 Dec 2026, and the exception's type without its namespace.
    private static (string Day, string Kind) Parts(CrashReport report)
    {
        using var json = JsonDocument.Parse(report.Json);
        var root = json.RootElement;
        var day = root.TryGetProperty("occurred_on", out var on) ? on.GetString() : null;
        var type = root.TryGetProperty("exception", out var exception) && exception.TryGetProperty("type", out var named) ? named.GetString() : null;
        var shown = DateOnly.TryParseExact(day, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date)
            ? date.ToString("d MMM yyyy", CultureInfo.CurrentCulture)
            : day ?? string.Empty;

        return (shown, type?[(type.LastIndexOf('.', StringComparison.Ordinal) + 1)..] ?? string.Empty);
    }
}
