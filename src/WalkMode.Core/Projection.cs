namespace WalkMode;

public static class Projection
{
    /// <summary>Screen position of a point, or null if it is behind the camera.</summary>
    public static (double X, double Y)? ToScreen(Pose camera, Vec3 point, double fovDegrees, bool fovIsHorizontal,
        double width, double height)
    {
        var d = point - camera.Eye;
        var right = Vec3.Direction(camera.Yaw + 90, 0);
        var up = Vec3.Direction(camera.Yaw, camera.Pitch + 90);
        double depth = d.Dot(camera.Forward);
        if (depth < 0.05) return null;
        double focal = (fovIsHorizontal ? width : height) / 2 / Math.Tan(fovDegrees * Math.PI / 360);
        return (width / 2 + d.Dot(right) / depth * focal, height / 2 - d.Dot(up) / depth * focal);
    }

    /// <summary>The spot closest to the crosshair, within reach and within the given angle.</summary>
    public static Spot? Aim(Pose camera, IEnumerable<Spot> spots, double reach, double maxAngle)
    {
        Spot? best = null;
        double bestCos = Math.Cos(maxAngle * Math.PI / 180);
        foreach (var spot in spots)
        {
            var d = spot.Position - camera.Eye;
            double distance = d.Length;
            if (distance > reach || distance < 1e-6) continue;
            double cos = d.Dot(camera.Forward) / distance;
            if (cos >= bestCos) (best, bestCos) = (spot, cos);
        }
        return best;
    }
}
