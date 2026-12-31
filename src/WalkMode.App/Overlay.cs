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
    private static readonly Brush Plate = Theme.Freeze(Color.FromArgb(0xE6, 0x12, 0x1B, 0x23)), Quiet = Theme.Freeze(Color.FromRgb(0xD0, 0xDA, 0xE1)),
        KeyBack = Theme.Freeze(Color.FromRgb(0x26, 0x35, 0x41));
    private static readonly Brush Soft = Theme.Freeze(Color.FromArgb(0x50, 0x0C, 0x11, 0x16)), Floor = Theme.Freeze(Color.FromRgb(0x5B, 0xB8, 0xE8));
    private static readonly Pen Outline = Round(Shade, 4), FloorEdge = Round(White, 5), KeyEdge = Round(Theme.Freeze(Color.FromRgb(0x6B, 0x7F, 0x8E)), 1),
        PointEdge = Round(Theme.Freeze(Color.FromRgb(0x1F, 0x6F, 0x9E)), 3), SpotEdge = Round(White, 2.5), AimEdge = Round(Yellow, 3.5), AimShade = Round(Soft, 8);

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
            _canvas.Message.Draw(g => { if (message) Pill(g, _message, null, ActualWidth / 2, ActualHeight * 0.86, 17); });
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
        if (s.Paths.Count > 0) DrawFloor(g, s);
        foreach (var (spot, p) in VisibleSpots(s).OrderByDescending(v => (v.Spot.Position - s.Pose.Eye).Length))
        {
            if (spot == s.Aimed) continue;
            double distance = (spot.Position - s.Pose.Eye).Length, size = Math.Clamp(16 / Math.Max(distance, 0.1), 5.5, 9);
            g.DrawEllipse(Soft, null, p + new Vector(0, 1.5), size + 3.5, size + 3.5);
            g.DrawEllipse(Yellow, SpotEdge, p, size, size);
            // Names help while setting up; while walking they would only be in the way.
            if (s.Edit && distance < 6) Pill(g, spot.Name, null, p.X, p.Y - size - 22, 13);
        }

        var centre = new Point(ActualWidth / 2, ActualHeight / 2);
        if (s.Aimed is { } aimed && Project(s.Pose, aimed.Position) is { } at)
        {
            g.DrawEllipse(null, AimShade, at, 18, 18);
            g.DrawEllipse(null, AimEdge, at, 18, 18);
            g.DrawEllipse(Yellow, SpotEdge, at, 7, 7);
            var (key, what) = s.Edit ? (GameAction.EditDelete, "verwijdert") : (GameAction.Interact, "of klik");
            Pill(g, aimed.Name, (_settings.Keys[key], what), at.X, at.Y + 48, 16);
        }
        else
        {
            g.DrawEllipse(Soft, null, centre, 5, 5);
            g.DrawEllipse(White, null, centre, 2.5, 2.5);
        }
    }

    private void DrawHelp(DrawingContext g)
    {
        var groups = new[]
        {
            new[] { (GameAction.EditAddPoint, "vloerpunt hier"), (GameAction.EditNewPath, "nieuw looppad"),
                (GameAction.EditAddSpot, "clickspot hier"), (GameAction.EditDelete, "verwijderen") },
            new[] { (GameAction.EditUp, "omhoog"), (GameAction.EditDown, "omlaag") },
            new[] { (GameAction.ToggleEdit, "klaar, ga lopen") },
        };
        const double row = 32, gap = 14, pad = 20, head = 40;
        var keys = groups.SelectMany(r => r).ToDictionary(r => r.Item1, r => BodyFigure.Text(_settings.Keys[r.Item1], 13, White, this, true));
        var title = BodyFigure.Text("Toestel inrichten", 17, White, this, true);
        double column = keys.Values.Max(k => k.Width) + 18 + 14;
        double width = Math.Max(title.Width, column + groups.SelectMany(r => r).Max(r => BodyFigure.Text(r.Item2, 15, White, this).Width)) + 2 * pad;
        double height = head + groups.Sum(r => r.Length) * row + (groups.Length - 1) * gap + 2 * pad - 8;
        double x = 28, y = ActualHeight - height - 28;
        g.DrawRoundedRectangle(Plate, null, new(x, y, width, height), 18, 18);
        g.DrawText(title, new(x + pad, y + pad - 2));
        double line = y + pad + head;
        foreach (var group in groups)
        {
            foreach (var (action, name) in group)
            {
                KeyCap(g, keys[action], x + pad, line + row / 2 - 4);
                var text = BodyFigure.Text(name, 15, White, this);
                g.DrawText(text, new(x + pad + column, line + row / 2 - 4 - text.Height / 2));
                line += row;
            }
            line += gap;
        }
    }

    private void KeyCap(DrawingContext g, FormattedText key, double x, double middle)
    {
        g.DrawRoundedRectangle(KeyBack, KeyEdge, new(x, middle - 12, key.Width + 18, 24), 7, 7);
        g.DrawText(key, new(x + 9, middle - key.Height / 2));
    }

    /// <summary>Text on its own dark ground, so it can be read in front of a bright windscreen and in a dark cabin.</summary>
    private void Pill(DrawingContext g, string text, (string Key, string What)? action, double x, double y, double size)
    {
        var name = BodyFigure.Text(text, size, White, this, true);
        var key = action is { } a ? BodyFigure.Text(a.Key, 13, White, this, true) : null;
        var what = action is { } b ? BodyFigure.Text(b.What, size - 1, Quiet, this) : null;
        double height = size + 20, pad = height / 2 - 1;
        double width = name.Width + 2 * pad + (key == null ? 0 : 14 + key.Width + 18 + 8 + what!.Width);
        x = Math.Clamp(x - width / 2, 8, Math.Max(8, ActualWidth - width - 8));
        g.DrawRoundedRectangle(Plate, null, new(x, y - height / 2, width, height), height / 2, height / 2);
        g.DrawText(name, new(x + pad, y - name.Height / 2));
        if (key == null) return;
        double after = x + pad + name.Width + 14;
        KeyCap(g, key, after, y);
        g.DrawText(what!, new(after + key.Width + 18 + 8, y - what!.Height / 2));
    }

    /// <summary>The floor you can walk on, at its real width.</summary>
    private void DrawFloor(DrawingContext g, Snapshot s)
    {
        var camera = s.Pose;
        // In short pieces, so a path that passes under the camera only loses the part behind it.
        var floor = new StreamGeometry { FillRule = FillRule.Nonzero };
        using (var shape = floor.Open())
        {
            foreach (var path in s.Paths)
            {
                for (int i = 0; i < path.Points.Count; i++)
                {
                    Disc(shape, camera, path.Points[i], path.Radius);
                    if (i == 0) continue;
                    Vec3 from = path.Points[i - 1], step = path.Points[i] - from;
                    double length = Math.Sqrt(step.X * step.X + step.Z * step.Z);
                    if (length < 1e-3) continue;
                    var side = new Vec3(step.Z / length, 0, -step.X / length) * path.Radius;
                    int count = Math.Clamp((int)(length / 0.2), 1, 200);
                    for (int j = 0; j < count; j++)
                    {
                        Vec3 a = from + step * ((double)j / count), b = from + step * ((double)(j + 1) / count);
                        Piece(shape, camera, a - side, a + side, b + side, b - side);
                    }
                }
            }
        }
        floor.Freeze();
        // As one see-through layer: the edge under the fill leaves only the outer line of all paths together.
        g.PushOpacity(0.5);
        g.DrawGeometry(null, FloorEdge, floor);
        g.DrawGeometry(Floor, null, floor);
        g.Pop();
        foreach (var point in s.Paths.SelectMany(p => p.Points))
            if (Project(camera, point) is { } p) g.DrawEllipse(White, PointEdge, p, 6, 6);
    }

    private void Disc(StreamGeometryContext shape, Pose camera, Vec3 centre, double radius)
    {
        // Slices rather than one outline: near the camera only the slices behind it are left out.
        const int slices = 24;
        for (int i = 0; i < slices; i++)
        {
            Vec3 At(int n) => centre + Vec3.Direction(n * 360.0 / slices, 0) * radius;
            Piece(shape, camera, centre, At(i), At(i + 1));
        }
    }

    private void Piece(StreamGeometryContext shape, Pose camera, params Vec3[] corners)
    {
        var points = new Point[corners.Length];
        double area = 0;
        for (int i = 0; i < corners.Length; i++)
        {
            if (Project(camera, corners[i]) is not { } p) return;
            points[i] = p;
        }
        for (int i = 0; i < points.Length; i++) area += Vector.CrossProduct((Vector)points[i], (Vector)points[(i + 1) % points.Length]);
        if (area < 0) Array.Reverse(points); // One direction, or overlapping pieces would cancel out.
        shape.BeginFigure(points[0], true, true);
        shape.PolyLineTo(points[1..], true, true);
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
