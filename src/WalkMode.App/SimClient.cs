using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.InteropServices;
using static WalkMode.App.SimConnectNative;

namespace WalkMode.App;

internal enum SimState { Waiting, Connected, NoLibrary, Failed }

/// <summary>Owns the SimConnect connection and the thread on which the walk session runs.</summary>
internal sealed unsafe class SimClient : ISimCamera, IDisposable
{
    private const uint FrameEvent = 1, TitleDefinition = 1, TitleRequest = 1;

    private readonly Settings _settings;
    private readonly InputRouter _input;
    private readonly ConcurrentQueue<Action> _work = new();
    private readonly AutoResetEvent _wake = new(false);
    private readonly Thread _thread;
    private volatile bool _stop;
    private nint _handle;
    private string _status = "";

    public SimClient(Settings settings, InputRouter input, IViewSwitcher views)
    {
        (_settings, _input) = (settings, input);
        Session = new WalkSession(settings, this, views);
        _thread = new Thread(Run) { IsBackground = true, Name = "SimConnect" };
    }

    public WalkSession Session { get; }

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
        if (_handle != 0) SimConnect_Close(_handle);
        _handle = 0;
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
                Session.Frame(now - last, _input.Take());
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
            Session.OnCameraStatus((CameraStatus)status->AcquiredState, status->GameControlled != 0);
        }
        else if (data->Id is >= 40 and <= 42 && data->Size == sizeof(RecvCameraData))
        {
            var camera = ((RecvCameraData*)data)->Camera;
            Log?.Invoke($"Startpositie camera: {camera.Position.X:F2} {camera.Position.Y:F2} {camera.Position.Z:F2}, " +
                $"koers {camera.Heading:F1}, referentie {camera.PositionReferential}/{camera.RotationReferential}");
            if (camera.PositionReferential != ReferentialEyepoint) Session.OnPose(null);
            else Session.OnPose(new Pose(new(camera.Position.X, camera.Position.Y, camera.Position.Z),
                camera.RotationReferential == ReferentialEyepoint && float.IsFinite(camera.Heading)
                    ? Pose.WrapDegrees(camera.Heading) : 0, 0));
        }
        else if (data->Id == RecvSimobjectData)
        {
            var title = Marshal.PtrToStringUTF8((nint)data + SimobjectDataOffset) ?? "";
            if (title.Length > 0) AircraftChanged?.Invoke(title);
        }
        else if (data->Id == RecvException)
        {
            var e = (RecvExceptionData*)data;
            Log?.Invoke($"SimConnect-uitzondering {e->Exception} (parameter {e->Index})");
        }
    }

    private void Check(int result, [System.Runtime.CompilerServices.CallerArgumentExpression(nameof(result))] string call = "")
    {
        if (result < 0) Log?.Invoke($"0x{result:X8} bij {call}");
    }

    private void SetStatus(SimState state, string status)
    {
        if (_status == status) return;
        _status = status;
        StatusChanged?.Invoke(state, status);
    }
}
