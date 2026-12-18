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
        Title = TitleOf(report);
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

    /// <summary>Whether the sheet showing the JSON is open.</summary>
    [ObservableProperty]
    internal partial bool IsViewing { get; private set; }

    internal RelayCommand ViewCommand { get; }

    internal RelayCommand CloseViewCommand { get; }

    /// <summary>Whether the row is asking to confirm its delete, which cannot be undone.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Shown))]
    internal partial bool IsConfirming { get; private set; }

    /// <summary>The row's words: what failed, or the question its delete asks.</summary>
    internal string Shown => IsConfirming ? Strings.DeleteThisReportItWontBeSent : Title;

    /// <summary>Asks before deleting the report.</summary>
    internal RelayCommand AskDeleteCommand { get; }

    /// <summary>Takes the question back.</summary>
    internal RelayCommand CancelDeleteCommand { get; }

    /// <summary>Deletes the report without sending it.</summary>
    internal RelayCommand DeleteCommand { get; }

    private static string TitleOf(CrashReport report)
    {
        using var json = JsonDocument.Parse(report.Json);
        var root = json.RootElement;
        var day = root.TryGetProperty("occurred_on", out var on) ? on.GetString() : null;
        var type = root.TryGetProperty("exception", out var exception) && exception.TryGetProperty("type", out var named) ? named.GetString() : null;

        return $"Crash on {day} · {type?[(type.LastIndexOf('.', StringComparison.Ordinal) + 1)..]}";
    }
}
