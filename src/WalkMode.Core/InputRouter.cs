namespace WalkMode;

/// <summary>
/// Decides for each key and mouse event whether it belongs to walk mode (and is hidden from the sim)
/// and collects the walking input. Called from the hook thread, read from the sim thread.
/// </summary>
public sealed class InputRouter
{
    private static readonly HashSet<GameAction> Global = new() { GameAction.ToggleWalk, GameAction.ToggleEdit };
    private static readonly HashSet<GameAction> EditOnly = new()
    {
        GameAction.EditUp, GameAction.EditDown, GameAction.EditAddPoint, GameAction.EditNewPath,
        GameAction.EditAddSpot, GameAction.EditDelete,
    };
    private static readonly HashSet<GameAction> Continuous = new()
    {
        GameAction.Forward, GameAction.Back, GameAction.Left, GameAction.Right, GameAction.Run,
        GameAction.Crouch, GameAction.FreeCursor, GameAction.EditUp, GameAction.EditDown,
    };

    private readonly object _lock = new();
    private readonly Settings _settings;
    private readonly HashSet<int> _physical = new(), _swallowed = new();
    private readonly Dictionary<int, GameAction> _held = new();
    private List<(Chord Chord, GameAction Action)> _bindings = new();
    private bool _captured, _runToggled, _crouchToggled;
    private double _yaw, _pitch;

    public InputRouter(Settings settings)
    {
        _settings = settings;
        Rebuild();
    }

    /// <summary>Raised on the hook thread; handlers must return at once.</summary>
    public event Action<GameAction>? Pressed;

    /// <summary>True while walking: movement keys and the mouse belong to walk mode.</summary>
    public bool Captured
    {
        get { lock (_lock) return _captured; }
        set
        {
            lock (_lock)
            {
                if (_captured == value) return;
                _captured = value;
                _held.Clear();
                _runToggled = _crouchToggled = false;
                _yaw = _pitch = 0;
            }
        }
    }

    /// <summary>Takes keys before all bindings; returns true for a key it used. Called on the hook thread.</summary>
    public Func<int, bool>? Intercept;

    public volatile bool EditMode;
    public volatile bool Aiming;

    /// <summary>The mouse steers the head, unless the user holds the free-cursor key.</summary>
    public bool MouseLook { get { lock (_lock) return _captured && !Held(GameAction.FreeCursor); } }

    /// <summary>Call after the key bindings changed.</summary>
    public void Rebuild()
    {
        var list = new List<(Chord, GameAction)>();
        foreach (var (action, text) in _settings.Keys)
            if (Chord.TryParse(text, out var chord)) list.Add((chord, action));
        // Combinations first: Ctrl+Alt+W is not "W while crouching".
        list = list.OrderByDescending(b => b.Item1.HasModifiers).ToList();
        lock (_lock)
        {
            _bindings = list;
            _held.Clear();
        }
    }

    /// <returns>True if the sim must not see this event.</returns>
    public bool Key(int vk, bool down, bool simFocused)
    {
        GameAction? pressed = null;
        bool swallow;
        lock (_lock)
        {
            if (!down)
            {
                _physical.Remove(vk);
                _held.Remove(vk);
                // The sim must see the release of every key whose press it saw.
                return _swallowed.Remove(vk);
            }

            bool repeat = !_physical.Add(vk);
            if (repeat) return _swallowed.Contains(vk);
            if (simFocused && Intercept?.Invoke(vk) == true)
            {
                _swallowed.Add(vk);
                return true;
            }
            if (!simFocused || Find(vk) is not { } action) return false;

            swallow = true;
            _swallowed.Add(vk);
            if (action == GameAction.Run && _settings.RunIsToggle) _runToggled = !_runToggled;
            else if (action == GameAction.Crouch && _settings.CrouchIsToggle) _crouchToggled = !_crouchToggled;
            else if (Continuous.Contains(action)) _held[vk] = action;
            else pressed = action;
        }
        if (pressed is { } p) Pressed?.Invoke(p);
        return swallow;
    }

    /// <returns>True if the cursor must stay where it is.</returns>
    public bool MouseMove(int dx, int dy, bool simFocused)
    {
        lock (_lock)
        {
            if (!simFocused || !_captured || Held(GameAction.FreeCursor)) return false;
            _yaw += dx * _settings.MouseSensitivity;
            _pitch += (_settings.InvertMouse ? dy : -dy) * _settings.MouseSensitivity;
            return true;
        }
    }

    /// <summary>A click on a spot is ours; any other click goes to the cockpit.</summary>
    public bool LeftButton(bool down, bool simFocused)
    {
        const int vkLeftButton = 1;
        lock (_lock)
        {
            if (!down) return _swallowed.Remove(vkLeftButton);
            if (!simFocused || !_captured || !Aiming || Held(GameAction.FreeCursor)) return false;
            _swallowed.Add(vkLeftButton);
        }
        Pressed?.Invoke(GameAction.Interact);
        return true;
    }

    /// <summary>Input since the previous call.</summary>
    public WalkInput Take()
    {
        lock (_lock)
        {
            if (!_captured) return default;
            var input = new WalkInput(
                Axis(GameAction.Forward, GameAction.Back), Axis(GameAction.Right, GameAction.Left),
                Axis(GameAction.EditUp, GameAction.EditDown),
                _runToggled || Held(GameAction.Run), _crouchToggled || Held(GameAction.Crouch), _yaw, _pitch);
            _yaw = _pitch = 0;
            return input;
        }
    }

    private GameAction? Find(int vk)
    {
        int key = Chord.Generic(vk);
        bool ctrl = Down(Chord.VkCtrl), alt = Down(Chord.VkAlt), shift = Down(Chord.VkShift);
        foreach (var (chord, action) in _bindings)
        {
            if (chord.Key != key) continue;
            if (chord.HasModifiers && (chord.Ctrl != ctrl || chord.Alt != alt || chord.Shift != shift)) continue;
            if (Global.Contains(action) || (_captured && (EditMode || !EditOnly.Contains(action)))) return action;
        }
        return null;
    }

    private bool Down(int generic) => _physical.Any(k => Chord.Generic(k) == generic);
    private bool Held(GameAction action) => _held.ContainsValue(action);
    private double Axis(GameAction plus, GameAction minus) => (Held(plus) ? 1 : 0) - (Held(minus) ? 1 : 0);
}
