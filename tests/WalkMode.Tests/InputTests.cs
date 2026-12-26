using Xunit;

namespace WalkMode.Tests;

public class InputTests
{
    private const int W = 'W', S = 'S', E = 'E', P = 'P', LCtrl = 0xA2, LAlt = 0xA4, LShift = 0xA0;
    private readonly Settings _settings = new Settings().Normalize();
    private readonly InputRouter _input;
    private readonly List<GameAction> _pressed = new();

    public InputTests()
    {
        _input = new(_settings);
        _input.Pressed += _pressed.Add;
    }

    [Theory]
    [InlineData("W")] [InlineData("Ctrl+Alt+W")] [InlineData("Shift")] [InlineData("Num5")] [InlineData("NumPlus")]
    [InlineData("F13")] [InlineData("Key188")]
    public void Chords_survive_a_round_trip(string text)
    {
        Assert.True(Chord.TryParse(text, out var chord));
        Assert.Equal(text, chord.ToString());
    }

    [Theory]
    [InlineData("")] [InlineData(null)] [InlineData("Foo+W")] [InlineData("Ctrl+")]
    public void Bad_chords_are_refused(string? text) => Assert.False(Chord.TryParse(text, out _));

    [Fact]
    public void Nothing_is_taken_from_the_sim_outside_walk_mode()
    {
        Assert.False(_input.Key(W, true, true));
        Assert.False(_input.Key(W, false, true));
        Assert.False(_input.MouseMove(5, 5, true));
        Assert.Empty(_pressed);
    }

    [Fact]
    public void Shortcut_works_only_when_the_sim_is_active()
    {
        void Press(bool focused)
        {
            _input.Key(LCtrl, true, focused); _input.Key(LAlt, true, focused);
            Assert.Equal(focused, _input.Key(W, true, focused));
            Assert.Equal(focused, _input.Key(W, true, focused)); // auto-repeat
            Assert.Equal(focused, _input.Key(W, false, focused));
            Assert.False(_input.Key(LAlt, false, focused)); Assert.False(_input.Key(LCtrl, false, focused));
        }
        Press(false);
        Assert.Empty(_pressed);
        Press(true);
        Assert.Equal(new[] { GameAction.ToggleWalk }, _pressed);
    }

    [Fact]
    public void Keys_held_from_before_do_not_start_a_movement()
    {
        _input.Key(LCtrl, true, true);
        _input.Captured = true;
        Assert.False(_input.Key(LCtrl, true, true));
        Assert.False(_input.Take().Crouch);
        Assert.False(_input.Key(LCtrl, false, true));
    }

    [Fact]
    public void Run_crouch_and_axes()
    {
        _input.Captured = true;
        Assert.True(_input.Key(LShift, true, true));
        Assert.True(_input.Key(W, true, true));
        Assert.Equal(new WalkInput(Forward: 1, Run: true), _input.Take());
        _input.Key(S, true, true);
        Assert.Equal(0, _input.Take().Forward);
        _input.Key(LShift, false, true);
        _input.Key(LCtrl, true, true);
        var input = _input.Take();
        Assert.True(input.Crouch && !input.Run);
    }

    [Fact]
    public void Release_of_a_hidden_press_stays_hidden_after_walking()
    {
        _input.Captured = true;
        _input.Key(W, true, true);
        _input.Captured = false;
        Assert.True(_input.Key(W, false, false));
        Assert.False(_input.Key(W, true, true));
    }

    [Fact]
    public void Toggle_crouch()
    {
        _settings.CrouchIsToggle = true;
        _input.Captured = true;
        _input.Key(LCtrl, true, true); _input.Key(LCtrl, false, true);
        Assert.True(_input.Take().Crouch);
        _input.Key(LCtrl, true, true); _input.Key(LCtrl, false, true);
        Assert.False(_input.Take().Crouch);
    }

    [Fact]
    public void Rebinding_applies_at_once()
    {
        _settings.Keys[GameAction.Forward] = "Up";
        _input.Rebuild();
        _input.Captured = true;
        Assert.False(_input.Key(W, true, true));
        Assert.True(_input.Key(0x26, true, true));
        Assert.Equal(1, _input.Take().Forward);
    }

    [Fact]
    public void Edit_keys_only_work_in_edit_mode()
    {
        _input.Captured = true;
        Assert.False(_input.Key(P, true, true));
        _input.Key(P, false, true);
        _input.EditMode = true;
        Assert.True(_input.Key(P, true, true));
        Assert.Equal(new[] { GameAction.EditAddPoint }, _pressed);
    }

    [Fact]
    public void Mouse_looks_until_the_cursor_is_freed()
    {
        _input.Captured = true;
        Assert.True(_input.MouseMove(10, -20, true));
        var input = _input.Take();
        Assert.Equal(1, input.LookYaw, 6);
        Assert.Equal(2, input.LookPitch, 6);
        Assert.Equal(0, _input.Take().LookYaw);
        _input.Key(LAlt, true, true);
        Assert.False(_input.MouseMove(10, 0, true));
    }

    [Fact]
    public void Click_is_ours_only_on_a_spot()
    {
        _input.Captured = true;
        Assert.False(_input.LeftButton(true, true));
        _input.Aiming = true;
        Assert.True(_input.LeftButton(true, true));
        Assert.True(_input.LeftButton(false, true));
        Assert.Equal(new[] { GameAction.Interact }, _pressed);
    }

    [Fact]
    public void Damaged_settings_are_repaired()
    {
        var file = System.IO.Path.Combine(System.IO.Path.GetTempPath(), Guid.NewGuid() + ".json");
        try
        {
            File.WriteAllText(file, """{ "BodyHeightCm": 9000, "Keys": { "Forward": "???", "Back": "X" } }""");
            var s = JsonFile.Load<Settings>(file).Normalize();
            Assert.Equal(230, s.BodyHeightCm);
            Assert.Equal("W", s.Keys[GameAction.Forward]);
            Assert.Equal("X", s.Keys[GameAction.Back]);
            File.WriteAllText(file, "{ kapot");
            Assert.Equal(180, JsonFile.Load<Settings>(file).BodyHeightCm);
            Assert.True(File.Exists(file + ".bak"));
        }
        finally { File.Delete(file); File.Delete(file + ".bak"); }
    }
}
