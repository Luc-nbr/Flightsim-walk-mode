using System.Text.Json;
using System.Text.Json.Serialization;

namespace WalkMode;

public enum GameAction
{
    ToggleWalk, ToggleEdit,
    Forward, Back, Left, Right, Run, Crouch, Interact, FreeCursor,
    EditUp, EditDown, EditAddPoint, EditNewPath, EditAddSpot, EditDelete,
}

public sealed class Settings
{
    // Body
    public double BodyHeightCm { get; set; } = 180;
    public double CrouchPercent { get; set; } = 60;
    public double SeatedEyeHeight { get; set; } = 1.20;

    // Movement
    public double WalkSpeed { get; set; } = 1.3;
    public double RunSpeed { get; set; } = 2.8;
    public double CrouchSpeed { get; set; } = 0.7;
    public double HeadBob { get; set; } = 1.0;
    public bool RunIsToggle { get; set; }
    public bool CrouchIsToggle { get; set; }

    // View
    public double MouseSensitivity { get; set; } = 0.10;
    public bool InvertMouse { get; set; }
    public double FovDegrees { get; set; } = 50;
    public bool FovIsHorizontal { get; set; }

    // Clickspots
    public double SpotReach { get; set; } = 2.5;
    public double SpotAngle { get; set; } = 10;
    public double TransitionSeconds { get; set; } = 0.7;
    public bool ShowOverlay { get; set; } = true;

    public string ChasePlaneUrl { get; set; } = "ws://127.0.0.1:8652/";
    public string SimConnectDll { get; set; } = "";

    public Dictionary<GameAction, string> Keys { get; set; } = new();

    public static readonly IReadOnlyDictionary<GameAction, string> DefaultKeys = new Dictionary<GameAction, string>
    {
        [GameAction.ToggleWalk] = "Ctrl+Alt+W",
        [GameAction.ToggleEdit] = "Ctrl+Alt+E",
        [GameAction.Forward] = "W",
        [GameAction.Back] = "S",
        [GameAction.Left] = "A",
        [GameAction.Right] = "D",
        [GameAction.Run] = "Shift",
        [GameAction.Crouch] = "Ctrl",
        [GameAction.Interact] = "E",
        [GameAction.FreeCursor] = "Alt",
        [GameAction.EditUp] = "PageUp",
        [GameAction.EditDown] = "PageDown",
        [GameAction.EditAddPoint] = "P",
        [GameAction.EditNewPath] = "N",
        [GameAction.EditAddSpot] = "O",
        [GameAction.EditDelete] = "Delete",
    };

    /// <summary>Eyes sit about 6.4% of body length below the crown.</summary>
    [JsonIgnore] public double StandingEyeHeight => BodyHeightCm / 100 * 0.936;
    [JsonIgnore] public double CrouchedEyeHeight => StandingEyeHeight * CrouchPercent / 100;

    /// <summary>Repairs hand-edited files: out-of-range numbers are clamped, unknown keys get their default.</summary>
    public Settings Normalize()
    {
        BodyHeightCm = Clamp(BodyHeightCm, 100, 230, 180);
        CrouchPercent = Clamp(CrouchPercent, 30, 95, 60);
        SeatedEyeHeight = Clamp(SeatedEyeHeight, 0.5, 2, 1.2);
        WalkSpeed = Clamp(WalkSpeed, 0.2, 5, 1.3);
        RunSpeed = Clamp(RunSpeed, 0.2, 10, 2.8);
        CrouchSpeed = Clamp(CrouchSpeed, 0.1, 5, 0.7);
        HeadBob = Clamp(HeadBob, 0, 3, 1);
        MouseSensitivity = Clamp(MouseSensitivity, 0.01, 1, 0.1);
        FovDegrees = Clamp(FovDegrees, 10, 120, 50);
        SpotReach = Clamp(SpotReach, 0.5, 20, 2.5);
        SpotAngle = Clamp(SpotAngle, 1, 45, 10);
        TransitionSeconds = Clamp(TransitionSeconds, 0, 5, 0.7);
        Keys ??= new();
        foreach (var (action, key) in DefaultKeys)
            if (!Keys.TryGetValue(action, out var value) || !Chord.TryParse(value, out _))
                Keys[action] = key;
        return this;
    }

    private static double Clamp(double v, double min, double max, double fallback) =>
        double.IsFinite(v) ? Math.Clamp(v, min, max) : fallback;
}

public static class JsonFile
{
    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping, // "Ctrl+W", not "Ctrl\u002BW"
        Converters = { new JsonStringEnumConverter() },
    };

    /// <summary>Returns a new object if the file is missing. A damaged file is kept next to it as .bak.</summary>
    public static T Load<T>(string path) where T : new()
    {
        if (!File.Exists(path)) return new T();
        try
        {
            return JsonSerializer.Deserialize<T>(File.ReadAllText(path), Options) ?? new T();
        }
        catch (JsonException)
        {
            File.Copy(path, path + ".bak", true);
            return new T();
        }
    }

    public static void Save<T>(string path, T value)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temp = path + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(value, Options));
        File.Move(temp, path, true);
    }
}
