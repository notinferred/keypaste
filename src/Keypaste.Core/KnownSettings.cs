using System.Globalization;
using System.Text.RegularExpressions;

namespace Keypaste.Core;

/// <summary>
/// The nine settings most projects have whose values are not secret, each shown only while its name is spelled exactly and its whole value is
/// one such a setting takes, so a token under one of these names stays hidden.
/// </summary>
/// <remarks>The owner recorded these nine names, and a name joins them only by a recorded decision.</remarks>
internal static partial class KnownSettings
{
    private static readonly HashSet<string> _environments = new(StringComparer.OrdinalIgnoreCase)
    {
        "development", "dev", "local", "test", "testing", "ci", "qa", "uat", "staging", "stage", "preview", "sandbox", "demo", "production", "prod",
    };

    private static readonly HashSet<string> _logLevels = new(StringComparer.OrdinalIgnoreCase)
    {
        "all", "trace", "silly", "verbose", "debug", "http", "info", "information", "notice", "warn", "warning", "err", "error", "critical", "crit", "alert", "emerg", "emergency", "fatal", "panic", "silent", "none", "off",
    };

    private static readonly Dictionary<string, Func<string, bool>> _settings = new(StringComparer.Ordinal)
    {
        ["NODE_ENV"] = _environments.Contains,
        ["APP_ENV"] = _environments.Contains,
        ["RAILS_ENV"] = _environments.Contains,
        ["RACK_ENV"] = _environments.Contains,
        ["LOG_LEVEL"] = _logLevels.Contains,
        ["PORT"] = value => PortPattern().IsMatch(value) && int.Parse(value, NumberStyles.None, CultureInfo.InvariantCulture) <= ushort.MaxValue,
        ["TZ"] = TimeZonePattern().IsMatch,
        ["AWS_REGION"] = RegionPattern().IsMatch,
        ["AWS_DEFAULT_REGION"] = RegionPattern().IsMatch,
    };

    /// <summary>The nine names.</summary>
    internal static IReadOnlyCollection<string> Names => _settings.Keys;

    /// <summary>Whether the name is one of the nine and the whole value one it takes.</summary>
    internal static bool Fits(string name, string value) => _settings.TryGetValue(name, out var takes) && takes(value);

    [GeneratedRegex(@"\A[1-9][0-9]{0,4}\z", RegexOptions.CultureInvariant)]
    private static partial Regex PortPattern();

    [GeneratedRegex(@"\A(UTC|GMT|Etc/(UTC|GMT|GMT[+\-][0-9]{1,2})|(Africa|America|Antarctica|Arctic|Asia|Atlantic|Australia|Europe|Indian|Pacific)(/[A-Z][A-Za-z_\-]{1,19}){1,2})\z", RegexOptions.CultureInvariant)]
    private static partial Regex TimeZonePattern();

    [GeneratedRegex(@"\A(us|us-gov|eu|ap|ca|sa|me|af|il|mx|cn)-(north|south|east|west|central|northeast|northwest|southeast|southwest)-[1-9]\z", RegexOptions.CultureInvariant)]
    private static partial Regex RegionPattern();
}
