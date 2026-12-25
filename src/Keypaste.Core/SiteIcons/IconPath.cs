using System.Diagnostics.CodeAnalysis;
using System.Globalization;

namespace Keypaste.Core.SiteIcons;

/// <summary>What one step of an <see cref="IconPath"/> does.</summary>
public enum IconStepKind
{
    /// <summary>Starts a figure at its point.</summary>
    Move = 0,

    /// <summary>A straight line to its point.</summary>
    Line = 1,

    /// <summary>A cubic curve to its point, by its two control points.</summary>
    Curve = 2,

    /// <summary>Closes the figure.</summary>
    Close = 3,
}

/// <summary>One step of an icon's outline, every point absolute on the 24-unit grid.</summary>
/// <param name="Kind">What it does.</param>
/// <param name="X1">A curve's first control point.</param>
/// <param name="Y1">A curve's first control point.</param>
/// <param name="X2">A curve's second control point.</param>
/// <param name="Y2">A curve's second control point.</param>
/// <param name="X">Where it ends.</param>
/// <param name="Y">Where it ends.</param>
public readonly record struct IconStep(IconStepKind Kind, float X1, float Y1, float X2, float Y2, float X, float Y);

/// <summary>A website icon's outline, read from SVG path data by a parser that takes nothing else.</summary>
/// <remarks>
/// The text comes from the internet, so it is read in one pass under hard limits on its length, its commands and where it may draw;
/// anything outside them, or not path data, is no icon. No picture is ever decoded.
/// </remarks>
public sealed class IconPath
{
    /// <summary>The longest path data read; the library's longest is under half of it.</summary>
    public const int MaximumLength = 8 * 1024;

    /// <summary>The most steps kept, after arcs are turned into curves.</summary>
    public const int MaximumSteps = 2_000;

    // How far outside the 24-unit grid a point may lie, since a curve's control points can.
    private const double _lowest = -24;
    private const double _highest = 48;
    private const double _largestRadius = 1_000;

    private IconPath(IReadOnlyList<IconStep> steps) => Steps = steps;

    /// <summary>The outline's steps, the first a move.</summary>
    public IReadOnlyList<IconStep> Steps { get; }

    /// <summary>Reads path data.</summary>
    /// <param name="text">The text of an SVG path's <c>d</c> attribute.</param>
    /// <param name="path">The outline, when this returns true.</param>
    /// <returns><see langword="false"/> for anything but path data within the limits.</returns>
    public static bool TryParse(ReadOnlySpan<char> text, [NotNullWhen(true)] out IconPath? path)
    {
        path = null;

        if (text.Length is 0 or > MaximumLength)
        {
            return false;
        }

        var reader = new Reader(text);

        if (!reader.Read())
        {
            return false;
        }

        path = new IconPath(reader.Steps);
        return true;
    }

    private ref struct Reader(ReadOnlySpan<char> text)
    {
        private readonly ReadOnlySpan<char> _text = text;
        private int _at;
        private double _x;
        private double _y;
        private double _startX;
        private double _startY;
        private double _controlX;
        private double _controlY;
        private char _previous;

        internal List<IconStep> Steps { get; } = [];

        internal bool Read()
        {
            Skip(commas: false);

            while (_at < _text.Length)
            {
                var command = _text[_at++];

                if (Steps.Count == 0 && command is not ('M' or 'm'))
                {
                    return false;
                }

                if (command is 'Z' or 'z')
                {
                    (_x, _y) = (_startX, _startY);
                    Steps.Add(new IconStep(IconStepKind.Close, 0, 0, 0, 0, (float)_x, (float)_y));
                    _previous = 'Z';
                    Skip(commas: false);
                }
                else if (!Command(command))
                {
                    return false;
                }

                if (Steps.Count > MaximumSteps)
                {
                    return false;
                }
            }

            return Steps.Count > 1;
        }

        /// <summary>One command letter and every set of numbers after it.</summary>
        private bool Command(char letter)
        {
            var relative = char.IsAsciiLetterLower(letter);
            var command = relative ? (char)(letter - 32) : letter;
            var first = true;

            do
            {
                var (fromX, fromY) = relative ? (_x, _y) : (0d, 0d);

                if (!One(first || command != 'M' ? command : 'L', fromX, fromY) || Steps.Count > MaximumSteps)
                {
                    return false;
                }

                first = false;
                Skip(commas: true);
            }
            while (_at < _text.Length && !char.IsAsciiLetter(_text[_at]));

            return true;
        }

        private bool One(char command, double fromX, double fromY)
        {
            // Steps after a close start a new figure where the closed one began.
            if (command != 'M' && _previous == 'Z' && !Add(IconStepKind.Move, 0, 0, 0, 0, _x, _y))
            {
                return false;
            }

            double x1, y1, x2, y2, x, y;

            switch (command)
            {
                case 'M':
                    if (!Point(fromX, fromY, out x, out y) || !Add(IconStepKind.Move, 0, 0, 0, 0, x, y))
                    {
                        return false;
                    }

                    (_startX, _startY) = (x, y);
                    break;

                case 'L':
                    if (!Point(fromX, fromY, out x, out y) || !Add(IconStepKind.Line, 0, 0, 0, 0, x, y))
                    {
                        return false;
                    }

                    break;

                case 'H':
                    if (!Number(out x) || !Add(IconStepKind.Line, 0, 0, 0, 0, fromX + x, _y))
                    {
                        return false;
                    }

                    break;

                case 'V':
                    if (!Number(out y) || !Add(IconStepKind.Line, 0, 0, 0, 0, _x, fromY + y))
                    {
                        return false;
                    }

                    break;

                case 'C' or 'S':
                    (x1, y1) = _previous is 'C' or 'S' ? ((2 * _x) - _controlX, (2 * _y) - _controlY) : (_x, _y);

                    if ((command == 'C' && !Point(fromX, fromY, out x1, out y1))
                        || !Point(fromX, fromY, out x2, out y2)
                        || !Point(fromX, fromY, out x, out y)
                        || !Add(IconStepKind.Curve, x1, y1, x2, y2, x, y))
                    {
                        return false;
                    }

                    (_controlX, _controlY) = (x2, y2);
                    break;

                case 'Q' or 'T':
                    (x1, y1) = _previous is 'Q' or 'T' ? ((2 * _x) - _controlX, (2 * _y) - _controlY) : (_x, _y);
                    var (startX, startY) = (_x, _y);

                    if ((command == 'Q' && !Point(fromX, fromY, out x1, out y1))
                        || !Point(fromX, fromY, out x, out y)
                        || !Add(
                            IconStepKind.Curve,
                            startX + (2 * (x1 - startX) / 3), startY + (2 * (y1 - startY) / 3),
                            x + (2 * (x1 - x) / 3), y + (2 * (y1 - y) / 3),
                            x, y))
                    {
                        return false;
                    }

                    (_controlX, _controlY) = (x1, y1);
                    break;

                case 'A':
                    if (!Number(out var radiusX) || !Number(out var radiusY) || !Number(out var turn)
                        || !Flag(out var large) || !Flag(out var sweep)
                        || !Point(fromX, fromY, out x, out y)
                        || !Arc(Math.Abs(radiusX), Math.Abs(radiusY), turn, large, sweep, x, y))
                    {
                        return false;
                    }

                    break;

                default:
                    return false;
            }

            _previous = command;
            return true;
        }

        /// <summary>An arc as curves of a quarter turn or less, by SVG's own conversion from its ends to its centre.</summary>
        private bool Arc(double radiusX, double radiusY, double turn, bool large, bool sweep, double x, double y)
        {
            if (radiusX > _largestRadius || radiusY > _largestRadius || Math.Abs(turn) > 360)
            {
                return false;
            }

            if (radiusX == 0 || radiusY == 0 || (x == _x && y == _y))
            {
                return Add(IconStepKind.Line, 0, 0, 0, 0, x, y);
            }

            var (sin, cos) = Math.SinCos(turn * Math.PI / 180);
            var (halfX, halfY) = ((_x - x) / 2, (_y - y) / 2);
            var (px, py) = ((cos * halfX) + (sin * halfY), (cos * halfY) - (sin * halfX));
            var short1 = (px * px / (radiusX * radiusX)) + (py * py / (radiusY * radiusY));

            if (short1 > 1)
            {
                (radiusX, radiusY) = (radiusX * Math.Sqrt(short1), radiusY * Math.Sqrt(short1));
            }

            var (rx2, ry2) = (radiusX * radiusX, radiusY * radiusY);
            var across = (rx2 * py * py) + (ry2 * px * px);
            var root = Math.Sqrt(Math.Max(0, ((rx2 * ry2) - across) / across)) * (large == sweep ? -1 : 1);
            var (cx, cy) = (root * radiusX * py / radiusY, -root * radiusY * px / radiusX);
            var (centreX, centreY) = ((cos * cx) - (sin * cy) + ((_x + x) / 2), (sin * cx) + (cos * cy) + ((_y + y) / 2));
            var from = Math.Atan2((py - cy) / radiusY, (px - cx) / radiusX);
            var by = Math.Atan2((-py - cy) / radiusY, (-px - cx) / radiusX) - from;

            if (sweep && by < 0)
            {
                by += 2 * Math.PI;
            }
            else if (!sweep && by > 0)
            {
                by -= 2 * Math.PI;
            }

            var parts = Math.Clamp((int)Math.Ceiling(Math.Abs(by) / (Math.PI / 2) - 1e-9), 1, 4);
            var part = by / parts;
            var reach = 4 * Math.Tan(part / 4) / 3;

            for (var i = 0; i < parts; i++)
            {
                var (sin1, cos1) = Math.SinCos(from + (i * part));
                var (sin2, cos2) = Math.SinCos(from + ((i + 1) * part));
                var (ax, ay) = On(cos1 - (reach * sin1), sin1 + (reach * cos1));
                var (bx, by2) = On(cos2 + (reach * sin2), sin2 - (reach * cos2));
                var (endX, endY) = i == parts - 1 ? (x, y) : On(cos2, sin2);

                if (!Add(IconStepKind.Curve, ax, ay, bx, by2, endX, endY))
                {
                    return false;
                }
            }

            return true;

            (double X, double Y) On(double unitX, double unitY) =>
                (centreX + (cos * radiusX * unitX) - (sin * radiusY * unitY), centreY + (sin * radiusX * unitX) + (cos * radiusY * unitY));
        }

        private bool Add(IconStepKind kind, double x1, double y1, double x2, double y2, double x, double y)
        {
            if (!Near(x1) || !Near(y1) || !Near(x2) || !Near(y2) || !Near(x) || !Near(y))
            {
                return false;
            }

            Steps.Add(new IconStep(kind, (float)x1, (float)y1, (float)x2, (float)y2, (float)x, (float)y));
            (_x, _y) = (x, y);
            return true;
        }

        // False for a number that is not one, too.
        private static bool Near(double value) => value is >= _lowest and <= _highest;

        private bool Point(double fromX, double fromY, out double x, out double y)
        {
            y = 0;

            if (!Number(out x) || !Number(out y))
            {
                return false;
            }

            (x, y) = (fromX + x, fromY + y);
            return true;
        }

        private bool Flag(out bool set)
        {
            Skip(commas: true);
            set = _at < _text.Length && _text[_at] == '1';
            return _at < _text.Length && _text[_at++] is '0' or '1';
        }

        private bool Number(out double value)
        {
            Skip(commas: true);
            var from = _at;

            if (_at < _text.Length && _text[_at] is '-' or '+')
            {
                _at++;
            }

            var digits = Digits();

            if (_at < _text.Length && _text[_at] == '.')
            {
                _at++;
                digits += Digits();
            }

            value = 0;
            return digits is > 0 and <= 32 && double.TryParse(_text[from.._at], NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out value);
        }

        private int Digits()
        {
            var from = _at;

            while (_at < _text.Length && char.IsAsciiDigit(_text[_at]))
            {
                _at++;
            }

            return _at - from;
        }

        /// <summary>Passes over spaces, and one comma among them where numbers are parted.</summary>
        private void Skip(bool commas)
        {
            while (_at < _text.Length && (_text[_at] is ' ' or '\n' or '\r' or '\t' || (commas && _text[_at] == ',')))
            {
                commas &= _text[_at] != ',';
                _at++;
            }
        }
    }
}
