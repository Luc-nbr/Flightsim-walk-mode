using System.Runtime.InteropServices;

namespace WalkMode.App;

/// <summary>
/// The part of SimConnect.dll (MSFS 2024 SDK 1.6.6 or later) that walk mode uses.
/// The DLL belongs to the SDK and is not part of this repository.
/// </summary>
internal static unsafe class SimConnectNative
{
    private const string Dll = "SimConnect";
    public const int EFail = unchecked((int)0x80004005);

    public const uint RecvException = 1, RecvQuit = 3, RecvEventFrame = 7, RecvSimobjectData = 8;
    public const uint DatatypeFloat64 = 4, DatatypeString256 = 9, PeriodNever = 0, PeriodSimFrame = 3, PeriodSecond = 4, RequestFlagChanged = 1, Unused = uint.MaxValue;
    public const uint ReferentialSimObject = 1, ReferentialEyepoint = 3;
    /// <summary>Stands for the user's character in the walkaround.</summary>
    public const uint ObjectAvatar = uint.MaxValue - 128 + 1;
    // TARGETED rather than ROTATION: a look-at point has no undocumented sign conventions.
    public const uint MaskPosition = 1, MaskTargeted = 4, MaskFov = 8;
    public const uint FlagInteraction = 1;

    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    public struct Recv { public uint Size, Version, Id; }

    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    public struct RecvExceptionData { public Recv Header; public uint Exception, SendId, Index; }

    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    public struct RecvCameraStatus { public Recv Header; public uint AcquiredState; public int GameControlled; }

    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    public struct CameraData
    {
        public Vec3Native Position;
        public uint PositionReferential, PositionObjectId;
        public Vec3Native Target;
        public float Pitch, Bank, Heading;
        public uint RotationReferential, RotationObjectId;
        public double Fov;
    }

    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    public struct Vec3Native { public double X, Y, Z; }

    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    public struct RecvCameraData { public Recv Header; public CameraData Camera; }

    /// <summary>Offset of the values in SIMCONNECT_RECV_SIMOBJECT_DATA.</summary>
    public const int SimobjectDataOffset = 40;

    [DllImport(Dll)] public static extern int SimConnect_Open(out nint handle, [MarshalAs(UnmanagedType.LPStr)] string name,
        nint window, uint userEvent, nint eventHandle, uint configIndex);
    [DllImport(Dll)] public static extern int SimConnect_Close(nint handle);
    [DllImport(Dll)] public static extern int SimConnect_GetNextDispatch(nint handle, out Recv* data, out uint size);
    [DllImport(Dll)] public static extern int SimConnect_SubscribeToSystemEvent(nint handle, uint eventId,
        [MarshalAs(UnmanagedType.LPStr)] string name);
    [DllImport(Dll)] public static extern int SimConnect_AddToDataDefinition(nint handle, uint defineId,
        [MarshalAs(UnmanagedType.LPStr)] string datum, [MarshalAs(UnmanagedType.LPStr)] string? units,
        uint type, float epsilon, uint datumId);
    [DllImport(Dll)] public static extern int SimConnect_RequestDataOnSimObject(nint handle, uint requestId, uint defineId,
        uint objectId, uint period, uint flags, uint origin, uint interval, uint limit);
    [DllImport(Dll)] public static extern int SimConnect_GetLastSentPacketID(nint handle, out uint id);
    [DllImport(Dll)] public static extern int SimConnect_SetDataOnSimObject(nint handle, uint defineId, uint objectId,
        uint flags, uint count, uint unitSize, double* data);
    [DllImport(Dll)] public static extern int SimConnect_CameraAcquire(nint handle, [MarshalAs(UnmanagedType.LPStr)] string client);
    [DllImport(Dll)] public static extern int SimConnect_CameraRelease(nint handle, [MarshalAs(UnmanagedType.LPStr)] string definition);
    [DllImport(Dll)] public static extern int SimConnect_CameraGet(nint handle, uint referential);
    [DllImport(Dll)] public static extern int SimConnect_CameraSet(nint handle, CameraData data, uint mask);
    [DllImport(Dll)] public static extern int SimConnect_CameraEnableFlag(nint handle, uint flag);
    [DllImport(Dll)] public static extern int SimConnect_SubscribeToCameraStatusUpdate(nint handle);

    /// <summary>Finds a SimConnect.dll with the Camera API and binds the imports to it.</summary>
    /// <returns>An error text, or null when ready.</returns>
    public static string? Load(string configured)
    {
        if (_library != 0) return null;
        bool foundOld = false;
        foreach (var path in Candidates(configured))
        {
            if (!File.Exists(path) || !NativeLibrary.TryLoad(path, out var library)) continue;
            if (NativeLibrary.TryGetExport(library, "SimConnect_CameraAcquire", out _))
            {
                _library = library;
                NativeLibrary.SetDllImportResolver(typeof(SimConnectNative).Assembly,
                    (name, _, _) => name == Dll ? _library : 0);
                return null;
            }
            foundOld = true;
            NativeLibrary.Free(library);
        }
        return foundOld
            ? "SimConnect.dll is te oud. Nodig is de versie uit SDK 1.6.6 of nieuwer."
            : "SimConnect.dll is niet gevonden. Je vindt hem in de MSFS 2024 SDK, onder SimConnect SDK in de map lib.";
    }

    private static nint _library;

    private static IEnumerable<string> Candidates(string configured)
    {
        if (configured.Length > 0) yield return configured;
        yield return Path.Combine(Path.GetDirectoryName(Environment.ProcessPath)!, "SimConnect.dll");
        const string inSdk = @"SimConnect SDK\lib\SimConnect.dll";
        foreach (var variable in new[] { "MSFS2024_SDK", "MSFS_SDK" })
            if (Environment.GetEnvironmentVariable(variable) is { Length: > 0 } sdk)
                yield return Path.Combine(sdk, inSdk);
        yield return Path.Combine(@"C:\MSFS 2024 SDK", inSdk);
    }
}
