using System.Text.RegularExpressions;

namespace Keypaste.Core;

/// <summary>
/// The settings whose name and value together say they are not secret, such as <c>PORT</c> holding <c>3000</c>. The name is one of these nine, spelled
/// exactly, and the whole value is one the setting takes, so a secret put under the name stays one.
/// </summary>
internal static partial class KnownPlainSettings
{
    private const int _highestPort = 65535;

    private static readonly string[] _logLevels = ["trace", "debug", "info", "warn", "warning", "error", "fatal", "off"];

    /// <summary>Whether the name is one of the settings and the whole value, with no spaces around it, one it takes.</summary>
    /// <param name="name">The field's name.</param>
    /// <param name="value">Its value, untrimmed.</param>
    /// <returns><see langword="true"/> when both fit.</returns>
    internal static bool Fits(string name, string value) => name switch
    {
        "NODE_ENV" => value is "development" or "test" or "production",
        "APP_ENV" or "RAILS_ENV" or "RACK_ENV" => value is "development" or "test" or "staging" or "production",
        "PORT" => IsPort(value),
        "LOG_LEVEL" => _logLevels.Contains(value, StringComparer.OrdinalIgnoreCase),
        "TZ" => KnownTimeZones.IsKnown(value),
        "AWS_REGION" or "AWS_DEFAULT_REGION" => AwsRegionPattern().IsMatch(value),
        _ => false,
    };

    private static bool IsPort(string value) =>
        value.Length is > 0 and <= 5
        && value[0] != '0'
        && value.All(char.IsAsciiDigit)
        && int.Parse(value, CultureInfo.InvariantCulture) <= _highestPort;

    [GeneratedRegex(@"\A(us|eu|ap|ca|sa|me|af|il|mx|cn)(-gov|-iso|-isob)?-(north|south|east|west|central|northeast|northwest|southeast|southwest)-[1-9]\z", RegexOptions.CultureInvariant)]
    private static partial Regex AwsRegionPattern();
}
