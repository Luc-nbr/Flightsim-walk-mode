using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;

namespace WalkMode.App;

/// <summary>Click-through window over the sim: aiming point, clickspots, floor paths and short messages.</summary>
internal sealed class Overlay : Window
{
    private static readonly Brush White = Brushes.White, Yellow = Theme.Freeze(Theme.SpotYellow);
    // Opaque: a question must be readable in front of any cockpit.
    private static readonly Brush PromptBack = Theme.Freeze(Color.FromRgb(0x0C, 0x11, 0x16));
    private static readonly Brush Shade = Theme.Freeze(Color.FromArgb(0xD0, 0x0C, 0x11, 0x16));
    private static readonly Pen Outline = Round(Shade, 4), PathLine = Round(White, 2), PathShade = Round(Shade, 5);

    private readonly Settings _settings;
    private readonly WalkSession _session;
    private readonly SimProbe _probe;
    private IReadOnlyList<string> _prompt = Array.Empty<string>();
    private readonly Canvas _canvas = new();
    private readonly DispatcherTimer _timer = new(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(16) };
    private nint _handle;
    private InputHook.Rect _placed;
    private string _message = "";
    private long _messageUntil;
    private bool _messageShown, _explained;
    private Snapshot? _drawn;
    private readonly List<double> _content = new(), _drawnContent = new();

    public Overlay(Settings settings, WalkSession session, SimProbe probe)
    {
        (_settings, _session, _probe) = (settings, session, probe);
        Title = "WalkMode-overlay";
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ShowInTaskbar = ShowActivated = false;
        Focusable = IsHitTestVisible = false;
        Topmost = true;
        Content = _canvas;
        SourceInitialized += (_, _) =>
        {
            const int exStyle = -20, transparent = 0x20, toolWindow = 0x80, noActivate = 0x8000000;
            _handle = new WindowInteropHelper(this).Handle;
            SetWindowLongPtr(_handle, exStyle, GetWindowLongPtr(_handle, exStyle) | transparent | toolWindow | noActivate);
        };
        _timer.Tick += (_, _) => Follow();
        _timer.Start();
    }

    public void ShowMessage(string text)
    {
        _message = text;
        _messageUntil = Environment.TickCount64 + 3000;
        _drawn = null;
    }

    private void Follow()
    {
        var s = _session.Snapshot;
        if (s.State == WalkState.Walking && !s.Edit && !_explained)
        {
            _explained = true;
            ShowMessage($"{_settings.Keys[GameAction.ToggleWalk]} stopt met lopen");
        }
        bool message = Environment.TickCount64 < _messageUntil;
        var prompt = _probe.Prompt;
        nint sim = prompt.Count > 0 || (_settings.ShowOverlay && (s.State != WalkState.Idle || message)) ? InputHook.ActiveSimWindow() : 0;
        if (sim == 0 || !InputHook.GetClientRect(sim, out var area) || area.Right == 0)
        {
            if (IsVisible) Hide();
            return;
        }
        if (!IsVisible) Show();
        var corner = new InputHook.Point();
        InputHook.ClientToScreen(sim, ref corner);
        var place = new InputHook.Rect { Left = corner.X, Top = corner.Y, Right = area.Right, Bottom = area.Bottom };
        if (!place.Equals(_placed))
        {
            // In pixels: the sim may be on a screen with another scale than the settings window.
            const uint noActivate = 0x10, noZOrder = 0x4;
            SetWindowPos(_handle, 0, place.Left, place.Top, place.Right, place.Bottom, noActivate | noZOrder);
            _placed = place;
            _drawn = null;
        }
        if (_drawn == null || !ReferenceEquals(prompt, _prompt))
            _canvas.Prompt.Draw(g =>
            {
                if (prompt.Count == 0) return;
                double width = Math.Min(760, ActualWidth - 40);
                g.DrawRoundedRectangle(PromptBack, null, new(ActualWidth / 2 - width / 2, ActualHeight * 0.16 - 34, width, 112), 10, 10);
                for (int i = 0; i < prompt.Count; i++)
                    Label(g, prompt[i], i == 0 ? 24 : 18, ActualWidth / 2, ActualHeight * 0.16 + i * 40, i == 0 ? White : Yellow);
            });
        _prompt = prompt;
        if (_drawn != null && message == _messageShown && s == _drawn) return;
        if (_drawn == null || MarksMoved(s)) _canvas.Marks.Draw(g => DrawMarks(g, s));
        if (_drawn == null || message != _messageShown || s.Edit != _drawn.Edit)
        {
            _canvas.Help.Draw(g => { if (s.Edit) DrawHelp(g); });
            _canvas.Message.Draw(g => { if (message) Label(g, _message, 17, ActualWidth / 2, ActualHeight * 0.80, White); });
        }
        (_drawn, _messageShown) = (s, message);
    }

    /// <summary>A redraw costs time that the sim can use better, and often only the crosshair is in view.</summary>
    private bool MarksMoved(Snapshot s)
    {
        if (s.Edit || _drawn!.Edit || s.State != _drawn.State || s.Aimed != _drawn.Aimed) return true;
        _content.Clear();
        foreach (var (spot, p) in VisibleSpots(s)) _content.AddRange(new[] { spot.GetHashCode(), Math.Round(p.X), Math.Round(p.Y) });
        if (_content.SequenceEqual(_drawnContent)) return false;
        _drawnContent.Clear();
        _drawnContent.AddRange(_content);
        return true;
    }

    private IEnumerable<(Spot Spot, Point At)> VisibleSpots(Snapshot s)
    {
        if (s.State != WalkState.Walking) yield break;
        foreach (var spot in s.Spots)
            if ((spot == s.Aimed || (spot.Position - s.Pose.Eye).Length <= (s.Edit ? 20 : _settings.SpotReach * 2.5))
                && Project(s.Pose, spot.Position) is { } p && p.X > -30 && p.Y > -60 && p.X < ActualWidth + 30 && p.Y < ActualHeight + 30)
                yield return (spot, p);
    }

    private void DrawMarks(DrawingContext g, Snapshot s)
    {
        if (s.State != WalkState.Walking) return;
        foreach (var path in s.Paths) DrawPath(g, s.Pose, path);
        foreach (var (spot, p) in VisibleSpots(s))
            if (spot != s.Aimed) g.DrawEllipse(Yellow, new Pen(Shade, 2), p, 6, 6);

        var centre = new Point(ActualWidth / 2, ActualHeight / 2);
        if (s.Aimed is { } aimed && Project(s.Pose, aimed.Position) is { } at)
        {
            g.DrawEllipse(null, new Pen(Shade, 7), at, 17, 17);
            g.DrawEllipse(null, new Pen(Yellow, 3), at, 17, 17);
            string text = s.Edit ? $"{aimed.Name}   {_settings.Keys[GameAction.EditDelete]} verwijdert"
                : $"{aimed.Name}   {_settings.Keys[GameAction.Interact]} of klik";
            Label(g, text, 16, at.X, at.Y + 40, White);
        }
        else g.DrawEllipse(White, new Pen(Shade, 1.5), centre, 3, 3);
    }

    private void DrawHelp(DrawingContext g)
    {
        var rows = new[]
        {
            (GameAction.EditAddSpot, "clickspot hier"), (GameAction.EditAddPoint, "vloerpunt hier"),
            (GameAction.EditNewPath, "nieuw looppad"), (GameAction.EditDelete, "verwijderen"),
            (GameAction.EditUp, "omhoog"), (GameAction.EditDown, "omlaag"), (GameAction.ToggleEdit, "klaar, ga lopen"),
        };
        var keys = rows.Select(r => BodyFigure.Text(_settings.Keys[r.Item1], 14, Yellow, this, true)).ToArray();
        var names = rows.Select(r => BodyFigure.Text(r.Item2, 14, White, this)).ToArray();
        double column = keys.Max(k => k.Width) + 16, width = column + names.Max(n => n.Width) + 32, height = rows.Length * 25 + 20;
        double x = 28, y = ActualHeight - height - 28;
        g.DrawRectangle(Shade, null, new(x, y, width, height));
        for (int i = 0; i < rows.Length; i++)
        {
            g.DrawText(keys[i], new(x + 16, y + 12 + i * 25));
            g.DrawText(names[i], new(x + 16 + column, y + 12 + i * 25));
        }
    }

    private void DrawPath(DrawingContext g, Pose camera, IReadOnlyList<Vec3> path)
    {
        // In short pieces, so a line that passes under the camera only loses the part behind it.
        var pieces = new List<(Point, Point)>();
        for (int i = 1; i < path.Count; i++)
        {
            int count = Math.Clamp((int)((path[i] - path[i - 1]).Length / 0.2), 1, 200);
            Point? last = Project(camera, path[i - 1]);
            for (int j = 1; j <= count; j++)
            {
                var next = Project(camera, path[i - 1] + (path[i] - path[i - 1]) * ((double)j / count));
                if (last is { } a && next is { } b) pieces.Add((a, b));
                last = next;
            }
        }
        foreach (var pen in new[] { PathShade, PathLine })
            foreach (var (a, b) in pieces) g.DrawLine(pen, a, b);
        // Squares on the floor, circles at eye height: the two are easy to tell apart.
        foreach (var point in path)
            if (Project(camera, point) is { } p) g.DrawRectangle(White, new Pen(Shade, 2), new(p.X - 5, p.Y - 5, 10, 10));
    }

    private Point? Project(Pose camera, Vec3 point) =>
        Projection.ToScreen(camera, point, _settings.FovDegrees, _settings.FovIsHorizontal, ActualWidth, ActualHeight)
            is { } p && Math.Abs(p.X) < 4 * ActualWidth && Math.Abs(p.Y) < 4 * ActualHeight ? new Point(p.X, p.Y) : null;

    /// <summary>Outlined text stays readable on a bright windscreen and in a dark cabin.</summary>
    private void Label(DrawingContext g, string text, double size, double x, double y, Brush brush)
    {
        var shape = BodyFigure.Text(text, size, brush, this, true);
        var outline = shape.BuildGeometry(new(x - shape.Width / 2, y - shape.Height / 2));
        g.DrawGeometry(null, Outline, outline);
        g.DrawGeometry(brush, null, outline);
    }

    private static Pen Round(Brush brush, double width)
    {
        var pen = new Pen(brush, width) { LineJoin = PenLineJoin.Round, StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
        pen.Freeze();
        return pen;
    }

    /// <summary>Separate layers, so that looking around only redraws the marks.</summary>
    private sealed class Canvas : FrameworkElement
    {
        public readonly Layer Marks = new(), Help = new(), Message = new(), Prompt = new();
        private readonly Layer[] _layers;
        public Canvas()
        {
            _layers = new[] { Marks, Help, Message, Prompt };
            foreach (var layer in _layers) AddVisualChild(layer);
        }
        protected override int VisualChildrenCount => _layers.Length;
        protected override Visual GetVisualChild(int index) => _layers[index];
    }

    private sealed class Layer : DrawingVisual
    {
        public void Draw(Action<DrawingContext> draw) { using var g = RenderOpen(); draw(g); }
    }

    [DllImport("user32", EntryPoint = "GetWindowLongPtrW")] private static extern nint GetWindowLongPtr(nint window, int index);
    [DllImport("user32", EntryPoint = "SetWindowLongPtrW")] private static extern nint SetWindowLongPtr(nint window, int index, nint value);
    [DllImport("user32")] private static extern bool SetWindowPos(nint window, nint after, int x, int y, int width, int height, uint flags);
}
