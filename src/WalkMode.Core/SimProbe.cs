using System.Globalization;
using System.Text;

namespace WalkMode;

public enum ProbeKey { Up, Down, Left, Right, Repeat, Cancel }
public enum CameraFrame : uint { SimObject = 1, World = 2, Eyepoint = 3 }
public enum ProbeData { Aircraft, State, Doors, IsAvatar, Avatar }

/// <summary>What the measurement asks of the sim. Answers come back through the On… methods.</summary>
public interface IProbeSim
{
    bool Focused { get; }
    void Acquire();
    void Release();
    /// <summary>Position and look-at point, relative to the pilot eyepoint or to the user's avatar.</summary>
    void Set(Vec3 position, Vec3 target, bool avatar, double fovDegrees);
    void Get(CameraFrame frame);
    /// <summary>Presses the sim's own key for "take control of character" (Shift+C).</summary>
    void PressCharacterKey();
    /// <summary>Latitude, longitude, altitude in metres, true heading.</summary>
    void SetAvatar(double[] place);
}

/// <summary>
/// A guided measurement of sim behaviour the SDK does not document: the camera axes and the change to and from
/// the walkaround. The report has the values of the sim next to what the user saw.
/// All members are used from the sim thread, except Running, Waiting and Prompt.
/// </summary>
public sealed class SimProbe
{
    private readonly IProbeSim _sim;
    private readonly StringBuilder _report = new();
    private readonly Dictionary<ProbeData, double[]> _data = new();
    private readonly HashSet<string> _errors = new();
    private IEnumerator<Func<bool>>? _script;
    private Func<bool> _until = () => true;
    private double _clock, _fov;
    private bool _acquired, _avatarFrame;
    private (Vec3 Position, Vec3 Target)? _hold;
    private ProbeKey? _answer;
    private volatile string[] _prompt = Array.Empty<string>();
    private volatile bool _running, _waiting;

    public SimProbe(IProbeSim sim) => _sim = sim;

    /// <summary>The report, and whether the measurement was completed.</summary>
    public event Action<string, bool>? Finished;

    public bool Running => _running;
    /// <summary>True while the arrow keys answer a question.</summary>
    public bool Waiting => _waiting;
    public IReadOnlyList<string> Prompt => _prompt;

    public void Start(string aircraft, double fovDegrees)
    {
        if (_running) return;
        _report.Clear();
        _clock = 0;
        _fov = fovDegrees;
        _hold = null;
        _answer = null;
        _acquired = _avatarFrame = false;
        _until = () => true;
        _running = true;
        Write($"WalkMode-meting 1, toestel: {aircraft}");
        _script = Script();
    }

    public void Tick(double dt)
    {
        if (!_running) return;
        _clock += dt;
        if (_answer == ProbeKey.Cancel) { End("Gestopt met Esc", false); return; }
        if (_hold is { } h && _acquired) _sim.Set(h.Position, h.Target, _avatarFrame, _fov);
        if (!_until()) return;
        if (_script!.MoveNext()) _until = _script.Current;
        else End("Klaar", true);
    }

    public void Answer(ProbeKey key)
    {
        if (_running) _answer = key;
    }

    public void OnCameraStatus(CameraStatus status, bool gameControlled)
    {
        _acquired = status == CameraStatus.Acquired;
        Write($"camerastatus {status}, sim bestuurt: {gameControlled}");
    }

    public void OnCamera(uint positionFrame, uint rotationFrame, Vec3 position, Vec3 target, double pitch, double bank, double heading, double fov) =>
        Write(FormattableString.Invariant($"camera pos({positionFrame}) {position.X:F7} {position.Y:F7} {position.Z:F3}  doel({rotationFrame}) {target.X:F7} {target.Y:F7} {target.Z:F3}  pbh {pitch:F2} {bank:F2} {heading:F2}  fov {fov:F3}"));

    /// <summary>Only changes are written, so standing still does not fill the report.</summary>
    public void OnData(ProbeData kind, double[] values)
    {
        bool changed = !_data.TryGetValue(kind, out var old) || old.Length != values.Length
            || values.Where((v, i) => Math.Abs(v - old[i]) > 1e-7).Any();
        _data[kind] = values;
        if (_running && changed) Write($"{kind}: {Numbers(values)}");
    }

    /// <summary>The same error is written once per part of the measurement.</summary>
    public void OnError(string text) { if (_running && _errors.Add(text)) Write("FOUT " + text); }

    public void Disconnected() { if (_running) End("Verbinding met MSFS verbroken", false); }

    private IEnumerable<Func<bool>> Begin()
    {
        Say("Klik in MSFS om de meting te beginnen", "Esc stopt");
        yield return () => _sim.Focused && _data.ContainsKey(ProbeData.Aircraft);
        foreach (var (kind, values) in _data) Write($"{kind}: {Numbers(values)}");
        Say("De meting begint", "Laat muis en toetsen even los");
        yield return Seconds(1.5);
        foreach (var wait in Read()) yield return wait;
        Write("camera aanvragen");
        _sim.Acquire();
        yield return Either(() => _acquired, 4);
    }

    private IEnumerator<Func<bool>> Script()
    {
        foreach (var wait in Begin()) yield return wait;
        var a = _data[ProbeData.Aircraft];
        if (a.Length < 8 || a[6] < 0.5 || Math.Abs(a[7]) > 0.5)
        {
            Say("Zet het toestel eerst stil op de grond.");
            yield return Seconds(4);
            End("Toestel staat niet stil op de grond", false);
            yield break;
        }
        if (!_acquired)
        {
            Say("MSFS geeft de camera niet vrij", "Sluit menu's en probeer het opnieuw.");
            yield return Seconds(4);
            End("Camera niet gekregen", false);
            yield break;
        }

        Vec3 zero = default, ahead = new(0, 0, 10);
        _hold = (zero, ahead);
        yield return Seconds(1.5);
        foreach (var wait in Read()) yield return wait;
        foreach (var wait in Ask("neus of staart", "Waar kijk je naartoe?", "Pijl omhoog: neus    Pijl omlaag: staart", null)) yield return wait;

        var moves = new (string Name, string Question, string Keys, Vec3 Position, Vec3 Target)[]
        {
            ("doel +X", "Welke kant draaide het beeld op?", "Pijl links    Pijl rechts", zero, new(4, 0, 10)),
            ("doel +Y", "Welke kant kantelde het beeld op?", "Pijl omhoog    Pijl omlaag", zero, new(0, 4, 10)),
            ("positie +X", "Welke kant schoof je op?", "Pijl links    Pijl rechts", new(0.35, 0, 0), new(0.35, 0, 10)),
            ("positie +Y", "Ging je omhoog of omlaag?", "Pijl omhoog    Pijl omlaag", new(0, 0.25, 0), new(0, 0.25, 10)),
            ("positie -Z", "Ging je vooruit of achteruit?", "Pijl omhoog: vooruit    Pijl omlaag: achteruit", new(0, 0, -0.6), new(0, 0, 9.4)),
        };
        foreach (var move in moves)
        {
            Write("-- " + move.Name);
            foreach (var wait in Ask(move.Name, move.Question, move.Keys, () => Move((zero, ahead), (move.Position, move.Target))))
                yield return wait;
            foreach (var wait in Read()) yield return wait;
            _hold = (zero, ahead);
            yield return Seconds(0.6);
        }

        foreach (var wait in Walkaround((zero, ahead))) yield return wait;
        _hold = null;
        _sim.Release();
        yield return Seconds(1);
    }

    private IEnumerable<Func<bool>> Walkaround((Vec3, Vec3) seat)
    {
        Write("-- walkaround: Shift+C met onze camera actief");
        foreach (var wait in PressKey()) yield return wait;
        foreach (var wait in Ask("beeld bleef staan", "Bleef het beeld al die tijd op dezelfde plek?", YesNo, null)) yield return wait;

        bool hasAvatar = _data.TryGetValue(ProbeData.Avatar, out var place) && place.Length == 4 && (place[0] != 0 || place[1] != 0);
        Write($"avatar bekend: {hasAvatar}");
        if (hasAvatar)
        {
            Write("-- camera op de avatar");
            _avatarFrame = true;
            _hold = (new(0, 1.7, 0), new(0, 1.7, 10));
            yield return Seconds(2);
            foreach (var wait in Read()) yield return wait;
            foreach (var wait in Ask("camera op avatar", "Kijk je nu van buiten, op ooghoogte van je personage?", YesNo, null)) yield return wait;

            Write("-- avatar 1 m naar het noorden en 30 graden draaien, daarna terug");
            var from = _data[ProbeData.Avatar];
            _sim.SetAvatar(new[] { from[0] + 1 / 111320.0, from[1], from[2], (from[3] + 30) % 360 });
            yield return Seconds(2);
            _sim.SetAvatar(from);
            yield return Seconds(1.5);
        }

        Write("-- camera loslaten");
        _avatarFrame = false;
        _hold = null;
        _sim.Release();
        Say("WalkMode laat de camera nu los.");
        yield return Seconds(2.5);
        foreach (var wait in Read()) yield return wait;
        bool outside = false;
        foreach (var wait in Ask("buiten als personage", "Sta je nu buiten als je personage?", YesNo, null, key => outside = key == ProbeKey.Up)) yield return wait;
        if (!outside) yield break; // The key did nothing; a second press could take the user outside after all.

        Write("-- terug: camera aanvragen vanuit de walkaround");
        _hold = seat;
        _sim.Acquire();
        yield return Either(() => _acquired, 4);
        yield return Seconds(1.5);
        foreach (var wait in Read()) yield return wait;
        foreach (var wait in Ask("cockpit vanuit walkaround", "Zie je de cockpit van binnen, compleet en scherp?", YesNo, null)) yield return wait;
        Write("-- terug: Shift+C");
        foreach (var wait in PressKey()) yield return wait;
        _hold = null;
        _sim.Release();
        yield return Seconds(2.5);
        foreach (var wait in Ask("terug in de stoel", "Zit je weer gewoon in het toestel?", YesNo, null)) yield return wait;
    }

    private const string YesNo = "Pijl omhoog: ja    Pijl omlaag: nee";

    private IEnumerable<Func<bool>> PressKey()
    {
        Say("WalkMode wisselt van modus", "Laat muis en toetsen los en kijk naar het beeld");
        yield return Seconds(1);
        yield return () => _sim.Focused;
        _sim.PressCharacterKey();
        Write("Shift+C verstuurd");
        yield return Seconds(6);
        foreach (var wait in Read()) yield return wait;
    }

    /// <summary>Asks for the camera in both frames; the world frame shows where the sim really put it.</summary>
    private IEnumerable<Func<bool>> Read()
    {
        _sim.Get(CameraFrame.Eyepoint);
        yield return Seconds(0.3);
        _sim.Get(CameraFrame.World);
        yield return Seconds(0.3);
    }

    private IEnumerable<Func<bool>> Move((Vec3 Position, Vec3 Target) from, (Vec3 Position, Vec3 Target) to)
    {
        Say("Kijk naar het beeld…");
        _hold = from;
        yield return Seconds(1);
        const double duration = 1.2;
        double start = _clock;
        yield return () =>
        {
            double t = Math.Clamp((_clock - start) / duration, 0, 1);
            t = t * t * (3 - 2 * t);
            _hold = (Vec3.Lerp(from.Position, to.Position, t), Vec3.Lerp(from.Target, to.Target, t));
            return t >= 1;
        };
        yield return Seconds(0.5);
    }

    private IEnumerable<Func<bool>> Ask(string name, string question, string keys, Func<IEnumerable<Func<bool>>>? show, Action<ProbeKey>? take = null)
    {
        bool sideways = keys.Contains("links");
        while (true)
        {
            if (show != null) foreach (var wait in show()) yield return wait;
            Say(question, keys + (show != null ? "    Spatie: nog een keer" : ""));
            _answer = null;
            _waiting = true;
            yield return () => _answer is { } k && (k == ProbeKey.Repeat ? show != null
                : sideways ? k is ProbeKey.Left or ProbeKey.Right : k is ProbeKey.Up or ProbeKey.Down);
            _waiting = false;
            if (_answer == ProbeKey.Repeat) continue;
            Write($"ANTWOORD {name}: {_answer}");
            take?.Invoke(_answer!.Value);
            Say("Genoteerd.");
            yield return Seconds(0.4);
            yield break;
        }
    }

    private Func<bool> Seconds(double seconds) => Either(() => false, seconds);

    private Func<bool> Either(Func<bool> done, double seconds)
    {
        double end = _clock + seconds;
        return () => done() || _clock >= end;
    }

    private void End(string how, bool complete)
    {
        if (!_running) return;
        _sim.Release(); // Harmless without the camera, and never leaves the sim without its own.
        Write(how);
        _running = _waiting = false;
        _prompt = Array.Empty<string>();
        Finished?.Invoke(_report.ToString(), complete);
    }

    private void Say(params string[] lines) => _prompt = lines;

    private void Write(string text)
    {
        if (text.StartsWith("--")) _errors.Clear();
        if (_running) _report.Append(_clock.ToString("000.00", CultureInfo.InvariantCulture)).Append("  ").AppendLine(text);
    }

    private static string Numbers(double[] values) =>
        string.Join(' ', values.Select(v => v.ToString("0.#######", CultureInfo.InvariantCulture)));
}
