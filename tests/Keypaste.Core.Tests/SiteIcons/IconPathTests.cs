using System.Diagnostics;
using Keypaste.Core.SiteIcons;
using Xunit;

namespace Keypaste.Core.Tests.SiteIcons;

/// <summary>An icon's path data comes from the internet, so anything but plain path data within the limits is no icon.</summary>
[Trait("Level", "Unit")]
public sealed class IconPathTests
{
    [Fact]
    public void Every_command_the_library_uses_is_read_absolute_and_relative()
    {
        Assert.Equal(["M 2 2", "L 22 2", "L 22 22", "L 2 22", "Z 2 2"], Steps("M2 2H22V22L2,22Z"));
        Assert.Equal(["M 2 2", "L 22 2", "L 22 22", "L 2 22", "Z 2 2"], Steps("m2 2h20v20l-20 0z"));
        Assert.Equal(["M 1 1", "L 3 3", "L 5 5"], Steps("M1 1 3 3 5 5"));
        Assert.Equal(["M 1 1", "L 3 3", "L 4 4"], Steps("m1 1 2 2 1 1"));
        Assert.Equal(["M 1 1", "C 1 2 3 4 5 6", "C 7 8 9 9 8 8"], Steps("M1 1C1 2 3 4 5 6S9 9 8 8"));
        Assert.Equal(["M 1 1", "C 1 2 3 4 5 6", "C 7 8 9 9 8 8"], Steps("M1 1c0 1 2 3 4 5s4 3 3 2"));
        Assert.Equal(["M 0 0", "C 2 2 4 2 6 0", "C 8 -2 10 -2 12 0"], Steps("M0 0Q3 3 6 0T12 0"));
        Assert.Equal(["M 1 1", "L 5 1", "Z 1 1", "M 1 1", "L 1 5"], Steps("M1 1H5ZV5"));
    }

    [Fact]
    public void Numbers_run_together_as_the_library_writes_them()
    {
        Assert.Equal(["M 0.5 0.5", "L 1.5 -0.5"], Steps("M.5.5L1.5-.5"));
        Assert.Equal(Steps("M4 4A2 2 0 0 1 6 6"), Steps("M4 4a2 2 0 012 2"));
    }

    [Fact]
    public void An_arc_becomes_curves_through_its_circle()
    {
        Assert.True(IconPath.TryParse("M12 2A10 10 0 1 1 11.99 2Z", out var circle));
        Assert.Equal([IconStepKind.Move, IconStepKind.Curve, IconStepKind.Curve, IconStepKind.Curve, IconStepKind.Curve, IconStepKind.Close], circle.Steps.Select(step => step.Kind));

        foreach (var step in circle.Steps.Take(5))
        {
            Assert.Equal(10, Math.Sqrt(Math.Pow(step.X - 12, 2) + Math.Pow(step.Y - 12, 2)), 1);
        }

        // Too small to reach, so it grows to a half circle; the sweep decides the side.
        Assert.True(IconPath.TryParse("M2 12A1 1 0 0 1 22 12", out var grown));
        Assert.Equal((12, 2), (MathF.Round(grown.Steps[1].X, 2), MathF.Round(grown.Steps[1].Y, 2)));
        Assert.Equal(["M 1 1", "L 5 5"], Steps("M1 1A0 3 0 0 1 5 5"));
        Assert.Equal(["M 1 1", "L 1 1"], Steps("M1 1A3 3 0 0 1 1 1"));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("M1 1")]
    [InlineData("L1 1 2 2")]
    [InlineData("M1 1L2")]
    [InlineData("M1 1L2 x")]
    [InlineData("M1 1X2 2")]
    [InlineData("M1 1L2,,2")]
    [InlineData("M1 1L- 2")]
    [InlineData("M1 1L. 2")]
    [InlineData("M1 1L1e3 2")]
    [InlineData("M1 1L1e-3 2")]
    [InlineData("M1 1LNaN 2")]
    [InlineData("M1 1LInfinity 2")]
    [InlineData("M1 1L٣ 2")]
    [InlineData("M1 1L49 2")]
    [InlineData("M1 1L-25 2")]
    [InlineData("M1 1C99999999999999999999 1 2 2 3 3")]
    [InlineData("M1 1L00000000000000000000000000000000000001 2")]
    [InlineData("M1 1A2 2 0 2 1 5 5")]
    [InlineData("M1 1A2 2 0 1 5 5")]
    [InlineData("M1 1A9999 9999 0 0 1 5 5")]
    [InlineData("M1 1A2 2 999 0 1 5 5")]
    [InlineData("M1 1ZZ<script>")]
    [InlineData("<svg xmlns=\"http://www.w3.org/2000/svg\"><path d=\"M1 1L2 2\"/></svg>")]
    [InlineData("<!DOCTYPE html>")]
    [InlineData("url(https://evil.example)")]
    [InlineData("M1 1L2 2\0")]
    public void Anything_else_is_no_icon(string text) => Assert.False(IconPath.TryParse(text, out _));

    [Fact]
    public void Its_length_and_its_steps_have_a_limit()
    {
        Assert.False(IconPath.TryParse("M1 1L2 2" + new string(' ', IconPath.MaximumLength), out _));
        Assert.False(IconPath.TryParse("M1 1" + string.Concat(Enumerable.Repeat("h1", IconPath.MaximumSteps)), out _));
        Assert.False(IconPath.TryParse("M1 1h" + string.Concat(Enumerable.Repeat("0 ", IconPath.MaximumSteps + 1)), out _));
        Assert.False(IconPath.TryParse("M1 1" + new string('z', IconPath.MaximumSteps + 1), out _));
        Assert.True(IconPath.TryParse("M1 1" + string.Concat(Enumerable.Repeat("h0", IconPath.MaximumSteps - 1)), out var most));
        Assert.Equal(IconPath.MaximumSteps, most.Steps.Count);
    }

    /// <summary>The worst text within the limits, and random text, is read in far less than a frame and never throws.</summary>
    [Fact]
    public void Hostile_text_is_read_quickly_and_never_throws()
    {
        const string letters = "MmLlHhVvCcSsQqTtAaZz0123456789.-+ ,\neExX<\0";
        var random = new Random(20261223);
        List<string> texts =
        [
            "M1 1" + string.Concat(Enumerable.Repeat("a1 1 0 111 1", 700)),
            "M1 1L" + new string('9', IconPath.MaximumLength - 5),
            "M" + new string(' ', IconPath.MaximumLength - 1),
            "M1 1L" + string.Concat(Enumerable.Repeat("1-", 4_000)),
        ];

        for (var i = 0; i < 2_000; i++)
        {
            texts.Add("M1 1" + string.Concat(Enumerable.Range(0, random.Next(400)).Select(_ => letters[random.Next(letters.Length)])));
        }

        var clock = Stopwatch.StartNew();

        foreach (var text in texts)
        {
            if (IconPath.TryParse(text, out var icon))
            {
                Assert.All(icon.Steps, step => Assert.True(float.IsFinite(step.X) && float.IsFinite(step.Y) && float.IsFinite(step.X1) && float.IsFinite(step.Y1) && float.IsFinite(step.X2) && float.IsFinite(step.Y2)));
            }
        }

        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(5), $"{texts.Count} texts took {clock.Elapsed}");
    }

    private static List<string> Steps(string text)
    {
        Assert.True(IconPath.TryParse(text, out var icon), text);

        return [.. icon.Steps.Select(step => step.Kind switch
        {
            IconStepKind.Curve => string.Create(System.Globalization.CultureInfo.InvariantCulture, $"C {Near(step.X1)} {Near(step.Y1)} {Near(step.X2)} {Near(step.Y2)} {Near(step.X)} {Near(step.Y)}"),
            IconStepKind.Line => string.Create(System.Globalization.CultureInfo.InvariantCulture, $"L {Near(step.X)} {Near(step.Y)}"),
            IconStepKind.Close => string.Create(System.Globalization.CultureInfo.InvariantCulture, $"Z {Near(step.X)} {Near(step.Y)}"),
            _ => string.Create(System.Globalization.CultureInfo.InvariantCulture, $"M {Near(step.X)} {Near(step.Y)}"),
        })];

        static double Near(float value) => Math.Round(value, 3) + 0.0;
    }
}
