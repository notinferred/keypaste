using System.Globalization;

namespace Keypaste.Core.Tests;

/// <summary>
/// Scales a test's fixed repetition count by the positive number <c>KEYPASTE_TEST_SCALE</c> names, such as <c>0.25</c>
/// or <c>4</c>, so one run can trade a probabilistic test's confidence for time. Unset, every count is the test's own.
/// </summary>
internal static class TestScale
{
    internal const string Variable = "KEYPASTE_TEST_SCALE";

    /// <summary><paramref name="count"/> scaled, and never below one.</summary>
    internal static int Of(int count)
    {
        if (Environment.GetEnvironmentVariable(Variable) is not { Length: > 0 } value)
        {
            return count;
        }

        // Invariant, so "0.5" means one half under every culture the reruns set.
        if (!double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var scale) || !double.IsFinite(scale) || scale <= 0)
        {
            throw new InvalidOperationException($"{Variable} must be a positive number, such as 0.25 or 4, not '{value}'.");
        }

        return (int)Math.Max(1, Math.Min(int.MaxValue, Math.Round(count * scale)));
    }
}
