using System.Globalization;
using System.Windows;
using System.Windows.Media;

namespace WalkMode.App;

internal enum Posture { Standing, Crouching, Sitting }

/// <summary>A line figure, to scale, that shows where the eyes are in one posture.</summary>
internal sealed class BodyFigure : FrameworkElement
{
    private const double MetresHigh = 2.35;
    private readonly Settings _settings;
    private readonly Posture _posture;

    public BodyFigure(Settings settings, Posture posture)
    {
        (_settings, _posture) = (settings, posture);
        Height = 200;
    }

    private double EyeHeight => _posture switch
    {
        Posture.Standing => _settings.StandingEyeHeight,
        Posture.Crouching => _settings.CrouchedEyeHeight,
        _ => _settings.SeatedEyeHeight,
    };

    protected override void OnRender(DrawingContext g)
    {
        double scale = (ActualHeight - 6) / MetresHigh, body = _settings.BodyHeightCm / 100, eye = EyeHeight;
        double floor = ActualHeight - 4, middle = ActualWidth * 0.36;
        Point P(double x, double y) => new(middle + x * scale, floor - y * scale);
        Pen Line(string brush, double width) => new(this.Brush(brush), width)
            { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round, LineJoin = PenLineJoin.Round };

        var ink = Line("Ink", 0.085 * body * scale);
        var limb = Line("Ink", 0.06 * body * scale);

        // Joints in metres, facing right.
        double headX = _posture == Posture.Crouching ? 0.07 * body : 0;
        var neck = new Point(headX - 0.015 * body, eye - 0.125 * body);
        var ankle = new Point(_posture == Posture.Sitting ? 0.27 * body : 0, 0.045 * body);
        var hip = _posture switch
        {
            Posture.Standing => new Point(-0.01 * body, 0.54 * body),
            Posture.Crouching => new Point(-0.10 * body, Math.Max(0.12 * body, neck.Y - 0.25 * body)),
            _ => new Point(-0.03 * body, Math.Max(0.12 * body, neck.Y - 0.31 * body)),
        };
        var knee = Joint(hip, ankle, 0.25 * body, 0.245 * body);

        if (_posture == Posture.Sitting)
        {
            double under = hip.Y - 0.075 * body, back = hip.X - 0.11 * body;
            var seat = Line("Edge", 5);
            g.DrawLine(seat, P(back, under), P(back + 0.30 * body, under));
            g.DrawLine(seat, P(back, under), P(back - 0.05 * body, under + 0.42 * body));
            g.DrawLine(seat, P(back + 0.12 * body, under), P(back + 0.12 * body, 0.02));
        }
        g.DrawLine(new Pen(this.Brush("Edge"), 2), new(0, floor + 2), new(ActualWidth, floor + 2));

        Chain(g, limb, P(hip.X, hip.Y), P(knee.X, knee.Y), P(ankle.X, ankle.Y), P(ankle.X + 0.09 * body, 0.03 * body));
        g.DrawLine(ink, P(neck.X, neck.Y - 0.03 * body), P(hip.X, hip.Y));
        var hand = _posture switch
        {
            Posture.Standing => new Point(0.02 * body, 0.47 * body),
            Posture.Crouching => new Point(knee.X + 0.05 * body, knee.Y + 0.03 * body),
            _ => new Point(knee.X - 0.03, knee.Y + 0.05 * body),
        };
        var shoulder = new Point(neck.X, neck.Y - 0.05 * body);
        var elbow = Joint(hand, shoulder, 0.15 * body, 0.15 * body);
        Chain(g, Line("Ink", 0.042 * body * scale), P(shoulder.X, shoulder.Y), P(elbow.X, elbow.Y), P(hand.X, hand.Y));
        g.DrawEllipse(this.Brush("Ink"), null, P(headX, eye), 0.062 * body * scale, 0.068 * body * scale);

        var level = new Pen(this.Brush("Accent"), 2) { DashStyle = new DashStyle(new double[] { 3, 2 }, 0) };
        double from = P(headX + 0.09 * body, 0).X;
        g.DrawLine(level, new(from, P(0, eye).Y), new(ActualWidth, P(0, eye).Y));
        var text = Text($"ogen op {eye.ToString("0.00", CultureInfo.GetCultureInfo("nl-NL"))} m", 13, this.Brush("Accent"), this);
        g.DrawText(text, new(ActualWidth - text.Width, P(0, eye).Y - text.Height - 4));
    }

    /// <summary>The bend between two joints, such as a knee, pointing forward.</summary>
    private static Point Joint(Point a, Point b, double first, double second)
    {
        var d = b - a;
        double length = Math.Clamp(d.Length, 0.01, (first + second) * 0.999);
        double along = (first * first - second * second + length * length) / (2 * length);
        double out_ = Math.Sqrt(Math.Max(0, first * first - along * along));
        d.Normalize();
        return a + d * along + new Vector(-d.Y, d.X) * out_;
    }

    private static void Chain(DrawingContext g, Pen pen, params Point[] points)
    {
        var shape = new StreamGeometry();
        using (var c = shape.Open())
        {
            c.BeginFigure(points[0], false, false);
            c.PolyLineTo(points[1..], true, true);
        }
        g.DrawGeometry(null, pen, shape);
    }

    public static FormattedText Text(string text, double size, Brush brush, FrameworkElement owner, bool bold = false) => new(
        text, CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
        new Typeface((FontFamily)Application.Current.FindResource("B612"), FontStyles.Normal,
            bold ? FontWeights.Bold : FontWeights.Normal, FontStretches.Normal),
        size, brush, VisualTreeHelper.GetDpi(owner).PixelsPerDip);
}
