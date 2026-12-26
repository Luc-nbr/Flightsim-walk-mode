namespace WalkMode;

/// <summary>
/// The sim does not expose cabin collision to add-ons, so the walkable floor is a union of corridors
/// the user recorded. With fewer than two points in total nothing is enclosed and walking is free.
/// </summary>
public sealed class WalkArea
{
    /// <summary>Largest floor height difference that can be stepped over between corridors.</summary>
    public const double MaxStep = 0.45;

    private readonly record struct Segment(Vec3 A, Vec3 B, double Radius)
    {
        public Vec3 Closest(Vec3 p)
        {
            double dx = B.X - A.X, dz = B.Z - A.Z, len2 = dx * dx + dz * dz;
            double t = len2 < 1e-9 ? 0 : Math.Clamp(((p.X - A.X) * dx + (p.Z - A.Z) * dz) / len2, 0, 1);
            return Vec3.Lerp(A, B, t);
        }
    }

    private readonly List<Segment> _segments = new();
    private readonly double? _singleFloor;

    public WalkArea(IEnumerable<WalkPath> paths)
    {
        int points = 0;
        foreach (var path in paths)
        {
            double r = Math.Max(0.05, path.Radius);
            for (int i = 0; i < path.Points.Count; i++)
            {
                points++;
                _singleFloor ??= path.Points[i].Y;
                if (i > 0) _segments.Add(new(path.Points[i - 1], path.Points[i], r));
                else if (path.Points.Count == 1) _segments.Add(new(path.Points[0], path.Points[0], r));
            }
        }
        if (points < 2) _segments.Clear();
        else _singleFloor = null;
    }

    public bool IsBounded => _segments.Count > 0;

    /// <summary>Puts a person whose feet are near <paramref name="feet"/> on the closest walkable floor.</summary>
    public Vec3 Enter(Vec3 feet)
    {
        if (!IsBounded) return feet with { Y = _singleFloor ?? feet.Y };
        Vec3 best = default;
        double bestDistance = double.MaxValue;
        foreach (var s in _segments)
        {
            var p = Clamp(s, feet);
            double d = (p - feet).Length;
            if (d < bestDistance) (best, bestDistance) = (p, d);
        }
        return best;
    }

    /// <summary>Moves feet towards a target, sliding along corridor edges and following stairs.</summary>
    public Vec3 Move(Vec3 from, double x, double z)
    {
        var to = new Vec3(x, from.Y, z);
        if (!IsBounded) return to;
        var best = from;
        double bestOutside = double.MaxValue, bestCentre = double.MaxValue;
        foreach (var s in _segments)
        {
            var p = Clamp(s, to);
            if (Math.Abs(p.Y - from.Y) > MaxStep) continue;
            double outside = Horizontal(p, to), centre = Horizontal(s.Closest(to), to);
            if (outside < bestOutside - 1e-9 || (outside < bestOutside + 1e-9 && centre < bestCentre))
                (best, bestOutside, bestCentre) = (p, outside, centre);
        }
        return best;
    }

    private static Vec3 Clamp(Segment s, Vec3 p)
    {
        var c = s.Closest(p);
        double d = Horizontal(c, p);
        if (d <= s.Radius) return p with { Y = c.Y };
        double k = s.Radius / d;
        return new(c.X + (p.X - c.X) * k, c.Y, c.Z + (p.Z - c.Z) * k);
    }

    private static double Horizontal(Vec3 a, Vec3 b)
    {
        double dx = a.X - b.X, dz = a.Z - b.Z;
        return Math.Sqrt(dx * dx + dz * dz);
    }
}
