using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.InteropServices;
using static WalkMode.App.SimConnectNative;

namespace WalkMode.App;

internal enum SimState { Waiting, Connected, NoLibrary, Failed }

/// <summary>Owns the SimConnect connection and the thread on which the walk session runs.</summary>
internal sealed unsafe class SimClient : ISimCamera, IProbeSim, IDisposable
{
    private const uint FrameEvent = 1, TitleDefinition = 1, TitleRequest = 1, ProbeBase = 10;

    private static readonly (ProbeData Kind, uint Object, (string Name, string Unit)[] Values)[] ProbeValues =
    {
        (ProbeData.Aircraft, 0, new[]
        {
            ("PLANE LATITUDE", "degrees"), ("PLANE LONGITUDE", "degrees"), ("PLANE ALTITUDE", "meters"),
            ("PLANE HEADING DEGREES TRUE", "degrees"), ("PLANE PITCH DEGREES", "degrees"), ("PLANE BANK DEGREES", "degrees"),
            ("SIM ON GROUND", "bool"), ("GROUND VELOCITY", "knots"),
        }),
        (ProbeData.State, 0, new[] { ("CAMERA STATE", "enum"), ("CAMERA SUBSTATE", "enum") }),
        (ProbeData.Doors, 0, Enumerable.Range(0, 8).Select(i => ("EXIT OPEN:" + i, "percent")).ToArray()),
        (ProbeData.IsAvatar, 0, new[] { ("IS AVATAR", "bool") }),
        (ProbeData.Avatar, ObjectAvatar, new[]
        {
            ("PLANE LATITUDE", "degrees"), ("PLANE LONGITUDE", "degrees"), ("PLANE ALTITUDE", "meters"),
            ("PLANE HEADING DEGREES TRUE", "degrees"),
        }),
    };

    private readonly Settings _settings;
    private readonly InputRouter _input;
    private readonly ConcurrentQueue<Action> _work = new();
    private readonly AutoResetEvent _wake = new(false);
    private readonly Thread _thread;
    private volatile bool _stop;
    private nint _handle;
    private readonly Dictionary<uint, string> _packets = new();
    private bool _probeDefined;
    private long _nextAvatar;
    private string _status = "";

    public SimClient(Settings settings, InputRouter input, IViewSwitcher views)
    {
        (_settings, _input) = (settings, input);
        Session = new WalkSession(settings, this, views);
        Probe = new SimProbe(this);
        _thread = new Thread(Run) { IsBackground = true, Name = "SimConnect" };
    }

    public WalkSession Session { get; }
    public SimProbe Probe { get; }

    /// <summary>These events are raised on the sim thread.</summary>
    public event Action<string>? AircraftChanged;
    public event Action<SimState, string>? StatusChanged;
    public event Action<string>? Log;

    public void Start() => _thread.Start();

    /// <summary>Runs work on the sim thread, the only thread that may touch the session.</summary>
    public void Post(Action work)
    {
        _work.Enqueue(work);
        _wake.Set();
    }

    public void Dispose()
    {
        _stop = true;
        _wake.Set();
        if (_thread.IsAlive) _thread.Join(3000);
    }

    void ISimCamera.Acquire() => Check(SimConnect_CameraAcquire(_handle, "WalkMode"));

    void ISimCamera.RequestPose()
    {
        // Keep doors and switches clickable while walking.
        Check(SimConnect_CameraEnableFlag(_handle, FlagInteraction));
        Check(SimConnect_CameraGet(_handle, ReferentialEyepoint));
    }

    void ISimCamera.Set(Pose pose, double fovDegrees)
    {
        var target = pose.Eye + pose.Forward * 10;
        Check(SimConnect_CameraSet(_handle, new CameraData
        {
            Position = new() { X = pose.Eye.X, Y = pose.Eye.Y, Z = pose.Eye.Z },
            PositionReferential = ReferentialEyepoint,
            Target = new() { X = target.X, Y = target.Y, Z = target.Z },
            RotationReferential = ReferentialEyepoint,
            Fov = fovDegrees * Math.PI / 180,
        }, MaskPosition | MaskTargeted | MaskFov));
    }

    void ISimCamera.Release() => Check(SimConnect_CameraRelease(_handle, ""));

    /// <summary>Starts the measurement. The values are only requested now, so walking does not depend on them.</summary>
    public void StartProbe(string aircraft) => Post(() =>
    {
        if (_handle == 0 || Probe.Running) return;
        Session.Stop();
        Probe.Start(aircraft, _settings.FovDegrees);
        for (uint i = 0; i < ProbeValues.Length; i++)
        {
            var (_, target, values) = ProbeValues[i];
            if (!_probeDefined)
                foreach (var (name, unit) in values)
                {
                    Check(SimConnect_AddToDataDefinition(_handle, ProbeBase + i, name, unit, DatatypeFloat64, 0, Unused));
                    NamePacket(name);
                }
            RequestProbe(i, PeriodSimFrame);
        }
        _probeDefined = true;
    });

    private void RequestProbe(uint i, uint period)
    {
        Check(SimConnect_RequestDataOnSimObject(_handle, ProbeBase + i, ProbeBase + i, ProbeValues[i].Object, period,
            RequestFlagChanged, 0, 0, 0));
        NamePacket("opvragen " + ProbeValues[i].Kind);
    }

    /// <summary>An exception only has the number of the packet that caused it.</summary>
    private void NamePacket(string name)
    {
        if (SimConnect_GetLastSentPacketID(_handle, out uint id) >= 0) _packets[id] = name;
    }

    /// <summary>The avatar only exists in the walkaround, so a request made before may be refused.</summary>
    private void RetryAvatar()
    {
        if (!Probe.Running || Environment.TickCount64 < _nextAvatar) return;
        _nextAvatar = Environment.TickCount64 + 1000;
        RequestProbe((uint)ProbeValues.Length - 1, PeriodSimFrame);
    }

    bool IProbeSim.Focused => InputHook.SimIsActive;
    void IProbeSim.Acquire() => ((ISimCamera)this).Acquire();
    void IProbeSim.Release() => ((ISimCamera)this).Release();
    void IProbeSim.Get(CameraFrame frame)
    {
        Check(SimConnect_CameraGet(_handle, (uint)frame));
        NamePacket("camera opvragen " + frame);
    }

    void IProbeSim.PressCharacterKey() => _ = InputHook.PressShiftC();

    void IProbeSim.Set(Vec3 position, Vec3 target, bool avatar, double fovDegrees)
    {
        uint referential = avatar ? ReferentialSimObject : ReferentialEyepoint, id = avatar ? ObjectAvatar : 0;
        Check(SimConnect_CameraSet(_handle, new CameraData
        {
            Position = new() { X = position.X, Y = position.Y, Z = position.Z },
            PositionReferential = referential, PositionObjectId = id,
            Target = new() { X = target.X, Y = target.Y, Z = target.Z },
            RotationReferential = referential, RotationObjectId = id,
            Fov = fovDegrees * Math.PI / 180,
        }, MaskPosition | MaskTargeted | MaskFov));
    }

    void IProbeSim.SetAvatar(double[] place)
    {
        fixed (double* data = place)
            Check(SimConnect_SetDataOnSimObject(_handle, ProbeBase + (uint)ProbeValues.Length - 1, ObjectAvatar, 0, 0,
                (uint)(place.Length * sizeof(double)), data));
        NamePacket("avatar verplaatsen");
    }

    private void Run()
    {
        while (!_stop)
        {
            try
            {
                if (Load(_settings.SimConnectDll) is { } error) SetStatus(SimState.NoLibrary, error);
                else if (Connect())
                {
                    SetStatus(SimState.Connected, "Verbonden met MSFS");
                    Pump();
                }
                else SetStatus(SimState.Waiting, "Wacht op MSFS 2024");
            }
            catch (Exception e)
            {
                Log?.Invoke("SimConnect: " + e);
                SetStatus(SimState.Failed, "SimConnect-fout: " + e.Message);
            }
            Close();
            // Commands given without a connection have no meaning later on.
            for (var until = Stopwatch.StartNew(); !_stop && until.ElapsedMilliseconds < 3000; _wake.WaitOne(500))
                _work.Clear();
        }
    }

    private bool Connect()
    {
        if (SimConnect_Open(out _handle, "WalkMode", 0, 0, _wake.SafeWaitHandle.DangerousGetHandle(), 0) < 0)
        {
            _handle = 0;
            return false;
        }
        Check(SimConnect_AddToDataDefinition(_handle, TitleDefinition, "TITLE", null, DatatypeString256, 0, Unused));
        Check(SimConnect_RequestDataOnSimObject(_handle, TitleRequest, TitleDefinition, 0, PeriodSecond,
            RequestFlagChanged, 0, 0, 0));
        Check(SimConnect_SubscribeToSystemEvent(_handle, FrameEvent, "Frame"));
        Check(SimConnect_SubscribeToCameraStatusUpdate(_handle));
        return true;
    }

    private void Close()
    {
        Probe.Disconnected();
        if (_handle != 0) SimConnect_Close(_handle);
        _handle = 0;
        _probeDefined = false;
        Session.Disconnected();
        _input.Captured = false;
    }

    private void Pump()
    {
        var clock = Stopwatch.StartNew();
        double last = 0;
        while (!_stop)
        {
            _wake.WaitOne(20);
            bool frame = false;
            int result;
            while ((result = SimConnect_GetNextDispatch(_handle, out var data, out _)) >= 0 && data != null)
            {
                if (data->Id == RecvQuit) return;
                frame |= data->Id == RecvEventFrame;
                Dispatch(data);
            }
            // E_FAIL only means that the queue is empty.
            if (result < 0 && result != EFail) return;

            while (_work.TryDequeue(out var work)) work();

            double now = clock.Elapsed.TotalSeconds;
            // One step per rendered frame; the time limit keeps time-outs running without frames.
            if (frame || now - last > 0.05)
            {
                if (Probe.Running)
                {
                    RetryAvatar();
                    Probe.Tick(now - last);
                    if (!Probe.Running) for (uint i = 0; i < ProbeValues.Length; i++) RequestProbe(i, PeriodNever);
                }
                else Session.Frame(now - last, _input.Take());
                last = now;
            }
            _input.EditMode = Session.EditMode;
            _input.Aiming = Session.Snapshot.Aimed != null && !Session.EditMode;
            _input.Captured = Session.WantsInput;
        }
        Session.Stop();
        _input.Captured = false;
    }

    private void Dispatch(Recv* data)
    {
        // The camera messages are recognised by size: their ids differ between SDK header variants.
        if (data->Id is >= 40 and <= 42 && data->Size == sizeof(RecvCameraStatus))
        {
            var status = (RecvCameraStatus*)data;
            if (Probe.Running) Probe.OnCameraStatus((CameraStatus)status->AcquiredState, status->GameControlled != 0);
            else Session.OnCameraStatus((CameraStatus)status->AcquiredState, status->GameControlled != 0);
        }
        else if (data->Id is >= 40 and <= 42 && data->Size == sizeof(RecvCameraData))
        {
            var camera = ((RecvCameraData*)data)->Camera;
            if (Probe.Running)
            {
                Probe.OnCamera(camera.PositionReferential, camera.RotationReferential,
                    new(camera.Position.X, camera.Position.Y, camera.Position.Z), new(camera.Target.X, camera.Target.Y, camera.Target.Z),
                    camera.Pitch, camera.Bank, camera.Heading, camera.Fov);
                return;
            }
            Log?.Invoke($"Startpositie camera: {camera.Position.X:F2} {camera.Position.Y:F2} {camera.Position.Z:F2}, " +
                $"koers {camera.Heading:F1}, referentie {camera.PositionReferential}/{camera.RotationReferential}");
            if (camera.PositionReferential != ReferentialEyepoint) Session.OnPose(null);
            else Session.OnPose(new Pose(new(camera.Position.X, camera.Position.Y, camera.Position.Z),
                camera.RotationReferential == ReferentialEyepoint && float.IsFinite(camera.Heading)
                    ? Pose.WrapDegrees(camera.Heading) : 0, 0));
        }
        else if (data->Id == RecvSimobjectData)
        {
            uint request = ((uint*)data)[3];
            if (request >= ProbeBase)
            {
                if (request - ProbeBase >= ProbeValues.Length) return;
                // Only what was sent: the sim leaves out values it does not know.
                var values = new double[(data->Size - SimobjectDataOffset) / sizeof(double)];
                for (int i = 0; i < values.Length; i++) values[i] = ((double*)((nint)data + SimobjectDataOffset))[i];
                Probe.OnData(ProbeValues[request - ProbeBase].Kind, values);
                return;
            }
            var title = Marshal.PtrToStringUTF8((nint)data + SimobjectDataOffset) ?? "";
            if (title.Length > 0) AircraftChanged?.Invoke(title);
        }
        else if (data->Id == RecvException)
        {
            var e = (RecvExceptionData*)data;
            Probe.OnError($"SimConnect-uitzondering {e->Exception} bij {_packets.GetValueOrDefault(e->SendId, "iets anders")} (parameter {e->Index})");
            if (!Probe.Running) Log?.Invoke($"SimConnect-uitzondering {e->Exception} (parameter {e->Index})");
        }
    }

    private void Check(int result, [System.Runtime.CompilerServices.CallerArgumentExpression(nameof(result))] string call = "")
    {
        if (result >= 0) return;
        Log?.Invoke($"0x{result:X8} bij {call}");
        Probe.OnError($"0x{result:X8} bij {call}");
    }

    private void SetStatus(SimState state, string status)
    {
        if (_status == status) return;
        _status = status;
        StatusChanged?.Invoke(state, status);
    }
}
