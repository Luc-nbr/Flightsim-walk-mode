using System.Globalization;
using System.Windows;
using System.Windows.Media;

namespace WalkMode.App;

/// <summary>Top view of the recorded floor paths and clickspots, nose up and to scale.</summary>
internal sealed class AircraftMap : FrameworkElement
{
    private IReadOnlyList<Spot> _spots = Array.Empty<Spot>();
    private IReadOnlyList<(double Radius, Vec3[] Points)> _paths = Array.Empty<(double, Vec3[])>();
    private Spot? _highlight;
    private Pose? _person;

    public AircraftMap() => ClipToBounds = true;

    public void Show(AircraftProfile profile)
    {
        _spots = profile.Spots.ToArray();
        _paths = profile.Paths.Select(p => (p.Radius, p.Points.ToArray())).ToArray();
        InvalidateVisual();
    }

    public Spot? Highlight { set { if (_highlight != value) { _highlight = value; InvalidateVisual(); } } }

    /// <summary>Where the user walks now, or null.</summary>
    public Pose? Person { set { if (_person != value) { _person = value; InvalidateVisual(); } } }

    protected override void OnRender(DrawingContext g)
    {
        var all = _spots.Select(s => (s.Position, R: 0.3)).Concat(_paths.SelectMany(p => p.Points.Select(v => (v, R: p.Radius)))).ToList();
        if (all.Count == 0 || ActualWidth < 60 || ActualHeight < 60) return;

        double left = all.Min(p => p.Item1.X - p.R), right = all.Max(p => p.Item1.X + p.R);
        double aft = all.Min(p => p.Item1.Z - p.R), fore = all.Max(p => p.Item1.Z + p.R);
        // Room for names on both sides; short cockpits are not blown up without limit.
        double scale = Math.Min(Math.Min((ActualWidth - 220) / (right - left), (ActualHeight - 90) / (fore - aft)), 130);
        scale = Math.Max(scale, 4);
        double cx = (left + right) / 2, cz = (fore + aft) / 2, midY = (ActualHeight - 24) / 2;
        Point P(Vec3 v) => new(ActualWidth / 2 + (v.X - cx) * scale, midY - (v.Z - cz) * scale);

        foreach (var (radius, points) in _paths)
        {
            if (points.Length == 0) continue;
            var floor = new Pen(this.Brush("Line"), Math.Max(3, 2 * radius * scale))
                { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
            for (int i = 0; i < points.Length; i++) g.DrawLine(floor, P(points[Math.Max(0, i - 1)]), P(points[i]) + new Vector(0, 0.01));
        }
        var centre = new Pen(this.Brush("Edge"), 1.5) { DashStyle = new DashStyle(new double[] { 4, 3 }, 0) };
        foreach (var (_, points) in _paths)
        {
            for (int i = 1; i < points.Length; i++) g.DrawLine(centre, P(points[i - 1]), P(points[i]));
            foreach (var point in points) g.DrawEllipse(this.Brush("Edge"), null, P(point), 3, 3);
        }

        var edge = new Pen(this.Brush("Ink"), 2);
        double lastLeft = double.MinValue, lastRight = double.MinValue;
        foreach (var spot in _spots.OrderByDescending(s => s.Position.Z))
        {
            bool strong = spot == _highlight;
            var p = P(spot.Position);
            g.DrawEllipse(this.Brush("Spot"), edge, p, strong ? 10 : 7, strong ? 10 : 7);
            bool toLeft = spot.Position.X < cx - 0.05;
            var name = BodyFigure.Text(spot.Name, 13, this.Brush("Ink"), this, strong);
            name.MaxTextWidth = Math.Max(40, (toLeft ? p.X : ActualWidth - p.X) - 16);
            name.MaxLineCount = 1;
            name.Trimming = TextTrimming.CharacterEllipsis;
            // Names go outward and never over the one before on that side.
            double y = Math.Max(p.Y - name.Height / 2, (toLeft ? lastLeft : lastRight) + name.Height);
            if (toLeft) lastLeft = y; else lastRight = y;
            g.DrawText(name, new(toLeft ? p.X - 16 - name.Width : p.X + 16, y));
        }

        if (_person is { } person)
        {
            var p = P(person.Eye);
            g.PushTransform(new RotateTransform(person.Yaw, p.X, p.Y));
            g.DrawGeometry(this.Brush("Accent"), new Pen(this.Brush("Ground"), 2),
                Geometry.Parse(FormattableString.Invariant($"M{p.X},{p.Y - 13} L{p.X + 9},{p.Y + 9} L{p.X},{p.Y + 4} L{p.X - 9},{p.Y + 9} Z")));
            g.Pop();
        }

        double metres = new[] { 0.5, 1, 2, 5, 10 }.FirstOrDefault(m => m * scale >= 40, 10);
        var ruler = new Pen(this.Brush("Muted"), 1.5);
        double bottom = ActualHeight - 8, w = metres * scale;
        g.DrawLine(ruler, new(2, bottom), new(2 + w, bottom));
        g.DrawLine(ruler, new(2, bottom - 5), new(2, bottom + 1));
        g.DrawLine(ruler, new(2 + w, bottom - 5), new(2 + w, bottom + 1));
        g.DrawText(BodyFigure.Text(metres.ToString("0.#", CultureInfo.GetCultureInfo("nl-NL")) + " m", 12, this.Brush("Muted"), this), new(8 + w, bottom - 13));
        var nose = BodyFigure.Text("neus", 12, this.Brush("Muted"), this);
        g.DrawText(nose, new((ActualWidth - nose.Width) / 2, 0));
        g.DrawGeometry(null, ruler, Geometry.Parse(FormattableString.Invariant(
            $"M{ActualWidth / 2 - 5},{nose.Height + 7} L{ActualWidth / 2},{nose.Height + 2} L{ActualWidth / 2 + 5},{nose.Height + 7}")));
    }
}
