using Xunit;

namespace WalkMode.Tests;

public class SessionTests : ISimCamera, IViewSwitcher
{
    private readonly Settings _settings = new Settings { HeadBob = 0 }.Normalize();
    private readonly WalkSession _session;
    private readonly List<string> _calls = new(), _messages = new();
    private readonly AircraftProfile _profile = new() { Aircraft = "Test" };
    private Pose _last;
    private bool _chaseWorks = true;

    public SessionTests()
    {
        _session = new(_settings, this, this);
        _session.Message += _messages.Add;
        _session.LoadProfile(_profile);
    }

    public (string Guid, string Name)? CurrentView { get; set; }
    void ISimCamera.Acquire() => _calls.Add("acquire");
    void ISimCamera.RequestPose() => _calls.Add("pose?");
    void ISimCamera.Set(Pose pose, double fov) => _last = pose;
    void ISimCamera.Release() => _calls.Add("release");
    bool IViewSwitcher.Activate(string guid) { _calls.Add("view " + guid); return _chaseWorks; }

    private void Run(double seconds, WalkInput input = default)
    {
        for (double t = 0; t < seconds; t += 0.02) _session.Frame(0.02, input);
    }

    private void Add(Spot spot)
    {
        _profile.Spots.Add(spot);
        _session.ProfileEdited();
    }

    private void Start(GameAction how = GameAction.ToggleWalk, Pose? pose = null)
    {
        _session.Command(how);
        _session.OnCameraStatus(CameraStatus.Acquired, false);
        _session.OnPose(pose ?? new Pose(new(-0.5, 0, 0), 0, 0));
    }

    [Fact]
    public void Stand_up_walk_and_click_back_to_a_view()
    {
        Add(new() { Name = "Co", Position = new(0.5, 0, 0), ViewGuid = "g2" });
        Start();
        Assert.Equal(new[] { "acquire", "pose?" }, _calls);
        Run(0.02);
        Assert.Equal(-0.5, _last.Eye.X, 2);
        Run(1);
        Assert.Equal(WalkState.Walking, _session.State);
        Assert.Equal(-1.2 + _settings.StandingEyeHeight, _last.Eye.Y, 3);

        // Look at the spot: right and slightly down.
        _session.Frame(0.02, new(LookYaw: 90, LookPitch: -26));
        Assert.Equal("Co", _session.Snapshot.Aimed?.Name);
        _session.Command(GameAction.Interact);
        Run(0.69);
        Assert.True((_last.Eye - new Vec3(0.5, 0, 0)).Length < 0.05);
        Run(0.1);
        Assert.Equal(new[] { "acquire", "pose?", "release", "view g2" }, _calls);
        Assert.Equal(WalkState.Idle, _session.State);

        // The shortcut brings the user back to the seat that was left, also without a pose from the sim.
        _session.Command(GameAction.ToggleWalk);
        _session.OnCameraStatus(CameraStatus.Acquired, false);
        Run(0.46);
        Assert.Equal(WalkState.StandingUp, _session.State);
        Assert.Equal(0.5, _last.Eye.X, 2);
    }

    [Fact]
    public void Missing_view_is_reported()
    {
        Add(new() { Name = "Co", Position = new(0, 0.4, 1), ViewGuid = "weg" });
        _chaseWorks = false;
        Start(pose: default(Pose));
        Run(1);
        _session.Command(GameAction.Interact);
        Run(1);
        Assert.Contains(_messages, m => m.Contains("ChasePlane"));
    }

    [Fact]
    public void Outside_camera_starts_in_the_cockpit()
    {
        Start(pose: new Pose(new(30, 5, -20), 120, 0));
        Run(0.02);
        Assert.True(_last.Eye.Length < 0.1);
    }

    [Fact]
    public void Shortcut_ends_walking()
    {
        Start();
        Run(1);
        _session.Command(GameAction.ToggleWalk);
        Assert.Equal("release", _calls[^1]);
        Assert.False(_session.WantsInput);
    }

    [Fact]
    public void Gives_up_when_the_camera_is_not_given()
    {
        _session.Command(GameAction.ToggleWalk);
        _session.OnCameraStatus(CameraStatus.AcquiredByOther, false);
        Run(2.1);
        Assert.Equal(WalkState.Idle, _session.State);
        Assert.Equal("release", _calls[^1]);
        Assert.Single(_messages);
    }

    [Fact]
    public void Stops_when_another_addon_takes_the_camera()
    {
        Start();
        Run(1);
        _session.OnCameraStatus(CameraStatus.AcquiredByOther, false);
        Assert.Equal(WalkState.Idle, _session.State);
        Assert.Equal("release", _calls[^1]);
    }

    [Fact]
    public void Menu_pauses_walking_and_frees_the_mouse()
    {
        Start();
        Run(1);
        _session.OnCameraStatus(CameraStatus.Acquired, true);
        Assert.False(_session.WantsInput);
        var before = _session.Pose;
        Run(1, new(Forward: 1));
        Assert.Equal(before, _session.Pose);
        _session.OnCameraStatus(CameraStatus.Acquired, false);
        Assert.True(_session.WantsInput);
    }

    [Fact]
    public void Editing_records_the_seat_and_the_floor()
    {
        int saves = 0;
        _session.ProfileChanged += _ => saves++;
        CurrentView = ("g1", "Captain");
        Start(GameAction.ToggleEdit);
        Run(0.1);
        _session.Command(GameAction.EditAddSpot);
        _session.Command(GameAction.EditAddSpot);
        var spot = Assert.Single(_profile.Spots);
        Assert.Equal(("g1", "Captain"), (spot.ViewGuid, spot.Name));
        Assert.Equal(-0.5, spot.Position.X, 6);

        Run(1, new(Up: -1));
        _session.Command(GameAction.EditAddPoint);
        Assert.Equal(-1.2 - 0.8, _profile.Paths[0].Points[0].Y, 1);
        Run(2, new(Forward: -1));
        _session.Command(GameAction.EditAddPoint);
        Assert.Equal(2, Assert.Single(_profile.Paths).Points.Count);
        Assert.Equal(4, saves);

        _session.Command(GameAction.ToggleEdit);
        Run(20, new(Right: 1));
        Assert.True(_last.Eye.X < 0); // The recorded corridor now holds the user.
    }
}
