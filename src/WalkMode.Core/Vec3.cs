using System.Text.Json.Serialization;

namespace WalkMode;

/// <summary>Metres in the aircraft frame, relative to the pilot eyepoint: X right, Y up, Z forward.</summary>
public readonly record struct Vec3(double X, double Y, double Z)
{
    public static Vec3 operator +(Vec3 a, Vec3 b) => new(a.X + b.X, a.Y + b.Y, a.Z + b.Z);
    public static Vec3 operator -(Vec3 a, Vec3 b) => new(a.X - b.X, a.Y - b.Y, a.Z - b.Z);
    public static Vec3 operator *(Vec3 a, double s) => new(a.X * s, a.Y * s, a.Z * s);

    [JsonIgnore] public double Length => Math.Sqrt(Dot(this));
    public double Dot(Vec3 o) => X * o.X + Y * o.Y + Z * o.Z;
    [JsonIgnore] public bool IsFinite => double.IsFinite(X) && double.IsFinite(Y) && double.IsFinite(Z);

    /// <summary>View direction. Yaw in degrees, positive right; pitch in degrees, positive up.</summary>
    public static Vec3 Direction(double yaw, double pitch)
    {
        double y = yaw * Math.PI / 180, p = pitch * Math.PI / 180;
        return new(Math.Sin(y) * Math.Cos(p), Math.Sin(p), Math.Cos(y) * Math.Cos(p));
    }

    public static Vec3 Lerp(Vec3 a, Vec3 b, double t) => a + (b - a) * t;
}

public readonly record struct Pose(Vec3 Eye, double Yaw, double Pitch)
{
    public Vec3 Forward => Vec3.Direction(Yaw, Pitch);

    public static double WrapDegrees(double a)
    {
        a %= 360;
        return a > 180 ? a - 360 : a <= -180 ? a + 360 : a;
    }

    /// <summary>Eased blend that turns the short way round.</summary>
    public static Pose Blend(Pose a, Pose b, double t)
    {
        t = Math.Clamp(t, 0, 1);
        t = t * t * (3 - 2 * t);
        return new(Vec3.Lerp(a.Eye, b.Eye, t),
            WrapDegrees(a.Yaw + WrapDegrees(b.Yaw - a.Yaw) * t),
            a.Pitch + (b.Pitch - a.Pitch) * t);
    }
}
