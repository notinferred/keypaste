using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using Keypaste.Core.CrashReports;
using Keypaste.Desktop.Resources;

namespace Keypaste.Desktop.ViewModels.Settings;

/// <summary>A crash report waiting to be sent: a row naming when and what failed, whose View shows all of what would be sent.</summary>
internal sealed partial class CrashReportRow : ObservableObject
{
    // The report's own encoder, so every value reads as it is sent.
    private static readonly JsonWriterOptions _setOut = new() { Indented = true, NewLine = "\n", Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    internal CrashReportRow(CrashReport report, Action<CrashReportRow> delete)
    {
        ArgumentNullException.ThrowIfNull(report);
        ArgumentNullException.ThrowIfNull(delete);

        Report = report;
        (Day, Kind) = Parts(report);
        Json = SetOut(report);
        Title = $"Crash on {Day} · {Kind}";
        AskDeleteCommand = new RelayCommand(() => IsConfirming = true);
        CancelDeleteCommand = new RelayCommand(() => IsConfirming = false);
        DeleteCommand = new RelayCommand(() => delete(this));
        ViewCommand = new RelayCommand(() => IsViewing = true);
        CloseViewCommand = new RelayCommand(() => IsViewing = false);
    }

    internal CrashReport Report { get; }

    /// <summary>What the request carries, whole, set out one value a line.</summary>
    internal string Json { get; }

    /// <summary>What a reader hears a report's View named by, two reports of one day apart: Crash on 15 Dec 2026 · InvalidOperationException.</summary>
    internal string Title { get; }

    /// <summary>The row's name: Crash on 15 Dec 2026, or the question its delete asks.</summary>
    internal string Named => IsConfirming ? Strings.DeleteThisReportItWontBeSent : Heading;

    /// <summary>The name of the sheet View opens: Crash on 15 Dec 2026.</summary>
    internal string Heading => $"Crash on {Day}";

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

    private static string SetOut(CrashReport report)
    {
        using var json = JsonDocument.Parse(report.Json);
        using var lines = new MemoryStream();

        using (var writer = new Utf8JsonWriter(lines, _setOut))
        {
            json.WriteTo(writer);
        }

        return Encoding.UTF8.GetString(lines.ToArray());
    }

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
