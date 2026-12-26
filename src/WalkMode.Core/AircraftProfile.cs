namespace WalkMode;

/// <summary>A place in the aircraft that opens a ChasePlane view when clicked.</summary>
public sealed class Spot
{
    public string Name { get; set; } = "";
    public Vec3 Position { get; set; }
    public double Yaw { get; set; }
    public double Pitch { get; set; }
    public string ViewGuid { get; set; } = "";
    public string ViewName { get; set; } = "";
}

/// <summary>A walkable corridor: points on the floor, joined in order. A slope between points is a stair or ramp.</summary>
public sealed class WalkPath
{
    public double Radius { get; set; } = 0.35;
    public List<Vec3> Points { get; set; } = new();
}

public sealed class AircraftProfile
{
    public string Aircraft { get; set; } = "";
    public List<Spot> Spots { get; set; } = new();
    public List<WalkPath> Paths { get; set; } = new();

    public static string FileNameFor(string aircraft)
    {
        var bad = "<>:\"/\\|?*";
        var name = new string(aircraft.Select(c => c < ' ' || bad.Contains(c) ? '_' : c).ToArray()).Trim(' ', '.');
        return (name.Length == 0 ? "onbekend" : name) + ".json";
    }
}
