namespace WalkMode;

/// <summary>Input for one frame. Look deltas are in degrees.</summary>
public readonly record struct WalkInput(
    double Forward = 0, double Right = 0, double Up = 0,
    bool Run = false, bool Crouch = false,
    double LookYaw = 0, double LookPitch = 0);

/// <summary>First-person body: speed, posture, stairs and head movement.</summary>
public sealed class Walker
{
    private const double MaxPitch = 85;
    private readonly Settings _settings;
    private double _velocityX, _velocityZ, _eyeHeight, _smoothFloor, _stride, _bobAmount;

    public Walker(Settings settings) => _settings = settings;

    public WalkArea Area { get; set; } = new(Array.Empty<WalkPath>());
    public Vec3 Feet { get; private set; }
    public double Yaw { get; private set; }
    public double Pitch { get; private set; }

    public Pose Pose
    {
        get
        {
            double yaw = Yaw * Math.PI / 180;
            double sway = Math.Sin(_stride * Math.PI) * 0.012 * _bobAmount;
            double bob = -Math.Abs(Math.Cos(_stride * Math.PI)) * 0.028 * _bobAmount;
            return new(new Vec3(Feet.X + Math.Cos(yaw) * sway, _smoothFloor + _eyeHeight + bob,
                Feet.Z - Math.Sin(yaw) * sway), Yaw, Pitch);
        }
    }

    public void Place(Vec3 feet, double yaw, double pitch)
    {
        Feet = Area.Enter(feet);
        (Yaw, Pitch) = (Pose.WrapDegrees(yaw), Math.Clamp(pitch, -MaxPitch, MaxPitch));
        _smoothFloor = Feet.Y;
        _eyeHeight = _settings.StandingEyeHeight;
        _velocityX = _velocityZ = _stride = _bobAmount = 0;
    }

    public void Look(WalkInput input)
    {
        Yaw = Pose.WrapDegrees(Yaw + input.LookYaw);
        Pitch = Math.Clamp(Pitch + input.LookPitch, -MaxPitch, MaxPitch);
    }

    public void Step(double dt, WalkInput input)
    {
        Look(input);
        if (dt <= 0) return;

        double speed = input.Crouch ? _settings.CrouchSpeed
            : input.Run && input.Forward > 0 ? _settings.RunSpeed
            : _settings.WalkSpeed;
        double f = input.Forward, r = input.Right, length = Math.Sqrt(f * f + r * r);
        if (length > 1) { f /= length; r /= length; }

        double yaw = Yaw * Math.PI / 180, blend = Ease(dt, 0.10);
        _velocityX += ((Math.Sin(yaw) * f + Math.Cos(yaw) * r) * speed - _velocityX) * blend;
        _velocityZ += ((Math.Cos(yaw) * f - Math.Sin(yaw) * r) * speed - _velocityZ) * blend;

        var before = Feet;
        Feet = Area.Move(Feet, Feet.X + _velocityX * dt, Feet.Z + _velocityZ * dt);
        // Keep only the speed that was really made, so a wall also stops the head movement.
        _velocityX = (Feet.X - before.X) / dt;
        _velocityZ = (Feet.Z - before.Z) / dt;

        double moved = Math.Sqrt(_velocityX * _velocityX + _velocityZ * _velocityZ);
        _stride = (_stride + moved * dt / (0.45 + 0.22 * moved)) % 2;
        _bobAmount += (Math.Min(moved / 1.3, 1.6) * _settings.HeadBob - _bobAmount) * Ease(dt, 0.15);
        _smoothFloor += (Feet.Y - _smoothFloor) * Ease(dt, 0.08);
        double target = input.Crouch ? _settings.CrouchedEyeHeight : _settings.StandingEyeHeight;
        _eyeHeight += (target - _eyeHeight) * Ease(dt, 0.12);
    }

    private static double Ease(double dt, double time) => 1 - Math.Exp(-dt / time);
}
