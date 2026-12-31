namespace WalkMode;

public enum CameraStatus { NotAcquired, Acquired, AcquiredByOther, UserDisabled }

/// <summary>The sim's add-on camera. All positions are relative to the pilot eyepoint.</summary>
public interface ISimCamera
{
    void Acquire();
    void RequestPose();
    void Set(Pose pose, double fovDegrees);
    void Release();
}

/// <summary>ChasePlane, as far as walk mode needs it.</summary>
public interface IViewSwitcher
{
    /// <summary>The ChasePlane view in use, if known.</summary>
    (string Guid, string Name)? CurrentView { get; }
    /// <returns>False if the view cannot be opened now.</returns>
    bool Activate(string viewGuid);
}

public enum WalkState { Idle, Acquiring, StandingUp, Walking, SittingDown }

/// <summary>What the overlay needs to draw; immutable, so it can cross threads.</summary>
public sealed record Snapshot(WalkState State, bool Edit, Pose Pose, Spot? Aimed,
    IReadOnlyList<Spot> Spots, IReadOnlyList<Corridor> Paths);

/// <summary>A copy of a floor path that another thread can draw.</summary>
public sealed record Corridor(double Radius, IReadOnlyList<Vec3> Points);

/// <summary>The walk mode state machine. All members are used from the sim thread, except Snapshot.</summary>
public sealed class WalkSession
{
    private const double AcquireTimeout = 2.0, PoseTimeout = 0.4;

    private readonly Settings _settings;
    private readonly ISimCamera _camera;
    private readonly IViewSwitcher _views;
    private readonly Walker _walker;
    private AircraftProfile _profile = new();
    private double _timer, _editFloor;
    private bool _acquired, _gameControlled, _edit, _newPath;
    private Pose _pose, _blendFrom;
    private Spot? _target, _lastSpot;
    private volatile Snapshot _snapshot;
    // Copies for the snapshots; they are only replaced when the profile changes.
    private IReadOnlyList<Spot> _spotList = Array.Empty<Spot>();
    private IReadOnlyList<Corridor> _pathList = Array.Empty<Corridor>();

    public WalkSession(Settings settings, ISimCamera camera, IViewSwitcher views)
    {
        (_settings, _camera, _views, _walker) = (settings, camera, views, new Walker(settings));
        _snapshot = MakeSnapshot(null);
    }

    public event Action<string>? Message;
    public event Action<AircraftProfile>? ProfileChanged;

    public WalkState State { get; private set; }
    public Snapshot Snapshot => _snapshot;
    public bool EditMode => _edit;
    public Pose Pose => _pose;

    /// <summary>False while the sim shows a menu, so that the user gets the mouse back.</summary>
    public bool WantsInput => State >= WalkState.StandingUp && !_gameControlled;

    public void LoadProfile(AircraftProfile profile)
    {
        if (State != WalkState.Idle) Stop();
        _profile = profile;
        _lastSpot = null;
        ProfileEdited(save: false);
    }

    /// <summary>Call after the profile was changed from outside, such as in the settings window.</summary>
    public void ProfileEdited(bool save = true)
    {
        _walker.Area = new WalkArea(_profile.Paths);
        _spotList = _profile.Spots.ToArray();
        _pathList = _profile.Paths.Select(p => new Corridor(p.Radius, p.Points.ToArray())).ToArray();
        _snapshot = MakeSnapshot(null);
        if (save) ProfileChanged?.Invoke(_profile);
    }

    public void Command(GameAction action)
    {
        switch (action)
        {
            case GameAction.ToggleWalk when State == WalkState.Idle: Start(edit: false); break;
            case GameAction.ToggleWalk: Stop(); break;
            case GameAction.ToggleEdit when State == WalkState.Idle: Start(edit: true); break;
            case GameAction.ToggleEdit when State == WalkState.Walking: SetEdit(!_edit); break;
            case GameAction.Interact when State == WalkState.Walking && !_edit: Sit(); break;
            case GameAction.EditAddPoint when Editing: AddPoint(); break;
            case GameAction.EditNewPath when Editing:
                _newPath = true;
                Message?.Invoke("Het volgende punt begint een nieuw looppad");
                break;
            case GameAction.EditAddSpot when Editing: AddSpot(); break;
            case GameAction.EditDelete when Editing: Delete(); break;
        }
    }

    public void OnCameraStatus(CameraStatus status, bool gameControlled)
    {
        _gameControlled = gameControlled;
        bool had = _acquired;
        _acquired = status == CameraStatus.Acquired;
        if (State == WalkState.Idle) return;

        if (status == CameraStatus.UserDisabled)
        {
            Message?.Invoke("De add-on camera staat uit in de camera-instellingen van MSFS");
            Reset();
        }
        else if (State == WalkState.Acquiring)
        {
            if (!_acquired || had) return;
            _timer = 0;
            _camera.RequestPose();
        }
        else if (!_acquired)
        {
            // Leave the queue as well; otherwise the sim hands the camera back to us later on.
            if (status == CameraStatus.AcquiredByOther) _camera.Release();
            Message?.Invoke("Loopmodus gestopt: de camera is overgenomen");
            Reset();
        }
    }

    public void OnPose(Pose? pose)
    {
        if (State == WalkState.Acquiring && _acquired) Begin(pose);
    }

    public void Frame(double dt, WalkInput input)
    {
        dt = Math.Clamp(dt, 0, 0.1);
        switch (State)
        {
            case WalkState.Idle: return;
            case WalkState.Acquiring:
                _timer += dt;
                if (_acquired && _timer > PoseTimeout) Begin(null);
                else if (!_acquired && _timer > AcquireTimeout)
                {
                    Message?.Invoke("MSFS geeft de camera niet vrij");
                    _camera.Release();
                    Reset();
                }
                return;
        }
        if (_gameControlled) return;

        switch (State)
        {
            case WalkState.StandingUp:
                _walker.Look(input);
                if (Blend(dt, _walker.Pose)) State = WalkState.Walking;
                break;
            case WalkState.SittingDown:
                if (Blend(dt, new(_target!.Position, _target.Yaw, _target.Pitch))) { FinishSit(); return; }
                break;
            case WalkState.Walking when _edit: Fly(dt, input); break;
            case WalkState.Walking:
                _walker.Step(dt, input);
                _pose = _walker.Pose;
                break;
        }
        _camera.Set(_pose, _settings.FovDegrees);
        _snapshot = MakeSnapshot(State == WalkState.Walking
            ? Projection.Aim(_pose, _profile.Spots, _edit ? 20 : _settings.SpotReach, _settings.SpotAngle)
            : null);
    }

    public void Stop()
    {
        if (State == WalkState.Idle) return;
        _camera.Release();
        Reset();
    }

    /// <summary>The connection to the sim is gone; there is nothing left to release.</summary>
    public void Disconnected() => Reset();

    private bool Editing => _edit && State == WalkState.Walking;

    private void Start(bool edit)
    {
        _edit = edit;
        _newPath = _acquired = false;
        _timer = 0;
        State = WalkState.Acquiring;
        _camera.Acquire();
    }

    private void Begin(Pose? reported)
    {
        var view = _views.CurrentView;
        var spot = _profile.Spots.Find(s => view != null && s.ViewGuid == view.Value.Guid) ?? _lastSpot;
        Pose start = reported is { } p && IsInside(p.Eye) ? p
            : spot != null ? new(spot.Position, spot.Yaw, spot.Pitch)
            : default;

        _walker.Place(start.Eye with { Y = start.Eye.Y - _settings.SeatedEyeHeight }, start.Yaw, 0);
        _pose = _blendFrom = start;
        _editFloor = _walker.Feet.Y;
        _timer = 0;
        State = _edit ? WalkState.Walking : WalkState.StandingUp;
        if (_edit) Message?.Invoke("Toestel inrichten");
    }

    /// <summary>Rejects a pose from an outside view; walking should start in the cockpit then.</summary>
    private static bool IsInside(Vec3 eye) =>
        eye.IsFinite && Math.Abs(eye.X) < 4 && eye.Y is > -6 and < 4 && eye.Z is > -90 and < 10;

    private bool Blend(double dt, Pose to)
    {
        _timer += dt;
        double t = _settings.TransitionSeconds <= 0 ? 1 : _timer / _settings.TransitionSeconds;
        _pose = Pose.Blend(_blendFrom, to, t);
        return t >= 1;
    }

    private void Sit()
    {
        _target = _snapshot.Aimed;
        if (_target == null) return;
        _blendFrom = _pose;
        _timer = 0;
        State = WalkState.SittingDown;
    }

    private void FinishSit()
    {
        var spot = _target!;
        _camera.Release();
        Reset();
        _lastSpot = spot;
        if (spot.ViewGuid.Length == 0)
            Message?.Invoke($"'{spot.Name}' is nog niet aan een ChasePlane-view gekoppeld");
        else if (!_views.Activate(spot.ViewGuid))
            Message?.Invoke($"ChasePlane kan de view van '{spot.Name}' nu niet openen");
    }

    private void SetEdit(bool on)
    {
        _edit = on;
        if (on) _editFloor = _walker.Feet.Y;
        else _walker.Place(EditFeet, _pose.Yaw, _pose.Pitch);
        Message?.Invoke(on ? "Toestel inrichten" : "Lopen");
    }

    /// <summary>The floor under the camera. It is known from the seat or path where editing began
    /// and moves with the up and down keys, so points need no exact camera height.</summary>
    private Vec3 EditFeet => _pose.Eye with { Y = _editFloor };

    /// <summary>Edit mode moves freely through walls; Run is faster, Crouch is precise.</summary>
    private void Fly(double dt, WalkInput input)
    {
        _walker.Look(input);
        double speed = (input.Crouch ? 0.15 : input.Run ? 3 : 0.8) * dt;
        _pose = new(_pose.Eye + Vec3.Direction(_walker.Yaw, 0) * (input.Forward * speed)
            + Vec3.Direction(_walker.Yaw + 90, 0) * (input.Right * speed)
            + new Vec3(0, input.Up * speed, 0), _walker.Yaw, _walker.Pitch);
        _editFloor += input.Up * speed;
    }

    private void AddPoint()
    {
        if (_newPath || _profile.Paths.Count == 0) _profile.Paths.Add(new());
        _newPath = false;
        _profile.Paths[^1].Points.Add(EditFeet);
        ProfileEdited();
        Message?.Invoke($"Punt {_profile.Paths[^1].Points.Count} van looppad {_profile.Paths.Count} vastgelegd");
    }

    private void AddSpot()
    {
        var view = _views.CurrentView;
        var spot = view == null ? null : _profile.Spots.Find(s => s.ViewGuid == view.Value.Guid);
        if (spot == null)
        {
            spot = new() { Name = view?.Name ?? $"Plek {_profile.Spots.Count + 1}" };
            _profile.Spots.Add(spot);
        }
        (spot.Position, spot.Yaw, spot.Pitch) = (_pose.Eye, _pose.Yaw, _pose.Pitch);
        (spot.ViewGuid, spot.ViewName) = (view?.Guid ?? "", view?.Name ?? "");
        ProfileEdited();
        Message?.Invoke(view == null
            ? $"'{spot.Name}' vastgelegd; kies de ChasePlane-view in het WalkMode-venster"
            : $"'{spot.Name}' vastgelegd");
    }

    private void Delete()
    {
        if (_snapshot.Aimed is { } spot)
        {
            _profile.Spots.Remove(spot);
            Message?.Invoke($"'{spot.Name}' verwijderd");
        }
        else if (_profile.Paths.Count > 0)
        {
            var points = _profile.Paths[^1].Points;
            if (points.Count > 0) points.RemoveAt(points.Count - 1);
            if (points.Count == 0) _profile.Paths.RemoveAt(_profile.Paths.Count - 1);
            Message?.Invoke("Laatste punt verwijderd");
        }
        else return;
        ProfileEdited();
    }

    private void Reset()
    {
        State = WalkState.Idle;
        _edit = _acquired = false;
        _target = null;
        _snapshot = MakeSnapshot(null);
    }

    private Snapshot MakeSnapshot(Spot? aimed) => new(State, _edit, _pose, aimed, _spotList,
        _edit ? _pathList : Array.Empty<Corridor>());
}
