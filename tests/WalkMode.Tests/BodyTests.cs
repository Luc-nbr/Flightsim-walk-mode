using Xunit;

namespace WalkMode.Tests;

public class BodyTests
{
    private static readonly Settings S = new Settings { HeadBob = 0 }.Normalize();

    private static WalkPath Path(double radius, params Vec3[] points) => new() { Radius = radius, Points = points.ToList() };

    private static Walker Walker(params WalkPath[] paths)
    {
        var w = new Walker(S) { Area = new WalkArea(paths) };
        w.Place(new Vec3(0, -1.2, 0), 0, 0);
        return w;
    }

    private static void Run(Walker w, double seconds, WalkInput input)
    {
        for (double t = 0; t < seconds; t += 1 / 60.0) w.Step(1 / 60.0, input);
    }

    [Fact]
    public void Eye_height_follows_body_length()
    {
        Assert.Equal(1.685, new Settings { BodyHeightCm = 180 }.StandingEyeHeight, 3);
        var w = Walker();
        Assert.Equal(-1.2 + S.StandingEyeHeight, w.Pose.Eye.Y, 6);
    }

    [Theory]
    [InlineData(false, false, 1.3)]
    [InlineData(true, false, 2.8)]
    [InlineData(false, true, 0.7)]
    [InlineData(true, true, 0.7)]
    public void Speed_depends_on_posture(bool run, bool crouch, double expected)
    {
        var w = Walker();
        Run(w, 2, new(Forward: 1, Run: run, Crouch: crouch));
        double z = w.Feet.Z;
        Run(w, 1, new(Forward: 1, Run: run, Crouch: crouch));
        Assert.Equal(expected, w.Feet.Z - z, 1);
    }

    [Fact]
    public void Diagonal_is_not_faster_and_right_is_right()
    {
        var w = Walker();
        w.Look(new(LookYaw: 90));
        Run(w, 3, new(Forward: 1, Right: 1));
        Assert.True(w.Feet.X > 1 && w.Feet.Z < -1);
        Assert.InRange(w.Feet.Length, 0, 3 * 1.3 + 1.3);
    }

    [Fact]
    public void Crouch_lowers_and_restores_the_eyes()
    {
        var w = Walker();
        Run(w, 1, new(Crouch: true));
        Assert.Equal(-1.2 + S.CrouchedEyeHeight, w.Pose.Eye.Y, 2);
        Run(w, 1, default);
        Assert.Equal(-1.2 + S.StandingEyeHeight, w.Pose.Eye.Y, 2);
    }

    [Fact]
    public void Pitch_is_limited_and_yaw_wraps()
    {
        var w = Walker();
        w.Look(new(LookYaw: 270, LookPitch: 200));
        Assert.Equal(-90, w.Yaw, 6);
        Assert.Equal(85, w.Pitch, 6);
    }

    [Fact]
    public void Corridor_stops_and_slides()
    {
        var w = Walker(Path(0.4, new(0, -1.2, 0), new(0, -1.2, 10)));
        w.Look(new(LookYaw: 45));
        Run(w, 4, new(Forward: 1));
        Assert.Equal(0.4, w.Feet.X, 2);
        Assert.True(w.Feet.Z > 2);
        Run(w, 30, new(Forward: 1));
        Assert.InRange(w.Feet.Z, 10, 10.4);
    }

    [Fact]
    public void Stairs_change_the_floor_but_other_decks_are_out_of_reach()
    {
        var stairs = Path(0.4, new(0, -1.2, 0), new(0, -1.2, 1), new(0, 1.3, 4));
        var w = Walker(stairs);
        Run(w, 8, new(Forward: 1));
        Assert.Equal(1.3, w.Feet.Y, 2);

        var decks = Walker(Path(0.4, new(0, -1.2, 0), new(0, -1.2, 1)), Path(0.4, new(0, 1.3, 0), new(0, 1.3, 9)));
        Run(decks, 5, new(Forward: 1));
        Assert.Equal(-1.2, decks.Feet.Y, 6);
        Assert.InRange(decks.Feet.Z, 1, 1.41);
    }

    [Fact]
    public void One_point_sets_the_floor_without_a_fence()
    {
        var w = Walker(Path(0.35, new Vec3(0, -1.0, 0)));
        Assert.Equal(-1.0, w.Feet.Y, 6);
        Run(w, 3, new(Forward: 1));
        Assert.True(w.Feet.Z > 3);
    }

    [Fact]
    public void Projection_puts_right_right_and_up_up()
    {
        var camera = new Pose(new(0, 0, 0), 90, 0);
        var centre = Projection.ToScreen(camera, new(5, 0, 0), 50, false, 1600, 900)!.Value;
        Assert.Equal(800, centre.X, 6);
        Assert.Equal(450, centre.Y, 6);
        var p = Projection.ToScreen(camera, new(5, 1, -1), 50, false, 1600, 900)!.Value;
        Assert.True(p.X > 800 && p.Y < 450);
        Assert.Null(Projection.ToScreen(camera, new(-5, 0, 0), 50, false, 1600, 900));
    }
}
