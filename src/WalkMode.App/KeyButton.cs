using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace WalkMode.App;

/// <summary>Shows a key and takes the next key press as its new value. Esc cancels.</summary>
internal sealed class KeyButton : Button
{
    private bool _listening;
    private string _key = "";

    public KeyButton()
    {
        SetResourceReference(StyleProperty, typeof(Button));
        MinWidth = 130;
    }

    public event Action<Chord>? Picked;

    public string Key
    {
        get => _key;
        set { _key = value; Content = value; }
    }

    protected override void OnClick()
    {
        _listening = true;
        Content = "Druk op een toets";
        SetResourceReference(BorderBrushProperty, "Accent");
        Focus();
    }

    protected override void OnLostKeyboardFocus(KeyboardFocusChangedEventArgs e)
    {
        Finish();
        base.OnLostKeyboardFocus(e);
    }

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        if (!_listening) { base.OnPreviewKeyDown(e); return; }
        e.Handled = true;
        var key = e.Key == System.Windows.Input.Key.System ? e.SystemKey : e.Key;
        if (key == System.Windows.Input.Key.Escape) Finish();
        else if (!IsModifier(key)) Pick(key, Keyboard.Modifiers);
    }

    protected override void OnPreviewKeyUp(KeyEventArgs e)
    {
        if (!_listening) { base.OnPreviewKeyUp(e); return; }
        e.Handled = true;
        // Shift, Ctrl or Alt by itself only counts when it is let go: it may be the start of a combination.
        var key = e.Key == System.Windows.Input.Key.System ? e.SystemKey : e.Key;
        if (IsModifier(key)) Pick(key, ModifierKeys.None);
    }

    private void Pick(Key key, ModifierKeys with)
    {
        int code = Chord.Generic(KeyInterop.VirtualKeyFromKey(key));
        Finish();
        if (code != 0)
            Picked?.Invoke(new(code, with.HasFlag(ModifierKeys.Control), with.HasFlag(ModifierKeys.Alt), with.HasFlag(ModifierKeys.Shift)));
    }

    private void Finish()
    {
        if (!_listening) return;
        _listening = false;
        Content = _key;
        SetResourceReference(BorderBrushProperty, "Edge");
    }

    private static bool IsModifier(Key key) => key is System.Windows.Input.Key.LeftShift or System.Windows.Input.Key.RightShift
        or System.Windows.Input.Key.LeftCtrl or System.Windows.Input.Key.RightCtrl
        or System.Windows.Input.Key.LeftAlt or System.Windows.Input.Key.RightAlt;
}
