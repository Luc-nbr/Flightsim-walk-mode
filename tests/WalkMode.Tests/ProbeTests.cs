using Xunit;

namespace WalkMode.Tests;

public class ProbeTests : IProbeSim
{
    private readonly SimProbe _probe;
    private readonly List<string> _calls = new();
    private bool _refuse;
    private string _report = "";
    private bool? _complete;
    private Vec3 _position, _target;

    public ProbeTests()
    {
        _probe = new(this);
        _probe.Finished += (report, complete) => (_report, _complete) = (report, complete);
    }

    public bool Focused { get; set; } = true;
    void IProbeSim.Acquire() { _calls.Add("acquire"); if (!_refuse) _probe.OnCameraStatus(CameraStatus.Acquired, false); }
    void IProbeSim.Release() { _calls.Add("release"); _probe.OnCameraStatus(CameraStatus.NotAcquired, false); }
    void IProbeSim.Set(Vec3 position, Vec3 target, bool avatar, double fov) => (_position, _target) = (position, target);
    void IProbeSim.Get(CameraFrame frame) => _probe.OnCamera((uint)frame, (uint)frame, _position, _target, 0, 0, 0, 0.8);
    void IProbeSim.PressCharacterKey() { _calls.Add("key"); _probe.OnData(ProbeData.Avatar, new[] { 52.0, 4, 1, 90 }); }
    void IProbeSim.SetAvatar(double[] place) => _calls.Add("avatar");

    private void Start(double onGround = 1)
    {
        _probe.Start("Test", 50);
        _probe.OnData(ProbeData.Aircraft, new[] { 52.0, 4, 0, 90, 0, 0, onGround, 0 });
    }

    private void Run(double seconds, Func<ProbeKey>? answer = null)
    {
        for (double t = 0; t < seconds && _probe.Running; t += 0.02)
        {
            _probe.Tick(0.02);
            if (_probe.Waiting && answer != null) _probe.Answer(answer());
        }
    }

    private ProbeKey Sees() => _probe.Prompt[1].Contains("links") ? ProbeKey.Right : ProbeKey.Up;

    [Fact]
    public void Full_run_goes_out_and_back_and_returns_the_camera()
    {
        Start();
        Run(200, Sees);
        Assert.True(_complete);
        Assert.Equal(new[] { "acquire", "key", "avatar", "avatar", "release", "acquire", "key", "release", "release", "release" }, _calls);
        Assert.Contains("ANTWOORD doel +X: Right", _report);
        Assert.Contains("ANTWOORD terug in de stoel: Up", _report);
        Assert.Empty(_probe.Prompt);
    }

    [Fact]
    public void Does_not_press_the_key_again_when_the_user_never_got_outside()
    {
        Start();
        Run(200, () => _probe.Prompt[1].Contains("links") ? ProbeKey.Left : ProbeKey.Down);
        Assert.True(_complete);
        Assert.Single(_calls, "key");
    }

    [Fact]
    public void Ignores_an_arrow_that_does_not_fit_the_question()
    {
        Start();
        Run(30, () => ProbeKey.Left);
        Assert.DoesNotContain("ANTWOORD", _report);
        Assert.True(_probe.Waiting);
    }

    [Fact]
    public void Cancel_gives_the_camera_back()
    {
        Start();
        Run(6);
        _probe.Answer(ProbeKey.Cancel);
        Run(1);
        Assert.False(_complete);
        Assert.Equal("release", _calls[^1]);
    }

    [Theory]
    [InlineData(0, false)]
    [InlineData(1, true)]
    public void Stops_in_the_air_or_without_the_camera(double onGround, bool refuse)
    {
        _refuse = refuse;
        Start(onGround);
        Run(30, Sees);
        Assert.False(_complete);
        Assert.DoesNotContain("key", _calls);
    }

    [Fact]
    public void Waits_until_the_sim_is_the_active_window()
    {
        Focused = false;
        Start();
        Run(20);
        Assert.Empty(_calls);
    }
}
