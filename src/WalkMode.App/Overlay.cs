using System.Drawing.Drawing2D;

namespace WalkMode.App;

/// <summary>Click-through window over the sim with the crosshair, the clickspots and short messages.</summary>
internal sealed class Overlay : Form
{
    private readonly Settings _settings;
    private readonly WalkSession _session;
    private readonly System.Windows.Forms.Timer _timer = new() { Interval = 16 };
    private readonly Font _font = new("Segoe UI", 11), _bold = new("Segoe UI Semibold", 12);
    private string _message = "";
    private long _messageUntil;
    private Snapshot? _drawn;

    public Overlay(Settings settings, WalkSession session)
    {
        (_settings, _session) = (settings, session);
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.Manual;
        DoubleBuffered = true;
        BackColor = TransparencyKey = Color.FromArgb(1, 2, 3);
        _timer.Tick += (_, _) => Follow();
        _timer.Start();
    }

    protected override bool ShowWithoutActivation => true;

    protected override CreateParams CreateParams
    {
        get
        {
            // Topmost is set here: the TopMost property would take the focus away from the sim.
            const int topMost = 0x8, transparent = 0x20, toolWindow = 0x80, layered = 0x80000, noActivate = 0x8000000;
            var p = base.CreateParams;
            p.ExStyle |= topMost | transparent | toolWindow | layered | noActivate;
            return p;
        }
    }

    public void ShowMessage(string text)
    {
        _message = text;
        _messageUntil = Environment.TickCount64 + 3000;
        _drawn = null;
    }

    private bool HasMessage => Environment.TickCount64 < _messageUntil;

    private void Follow()
    {
        var snapshot = _session.Snapshot;
        nint sim = _settings.ShowOverlay && (snapshot.State != WalkState.Idle || HasMessage)
            ? InputHook.ActiveSimWindow() : 0;
        if (sim == 0 || !InputHook.GetClientRect(sim, out var area))
        {
            if (Visible) Hide();
            return;
        }
        var corner = new InputHook.Point();
        InputHook.ClientToScreen(sim, ref corner);
        var bounds = new Rectangle(corner.X, corner.Y, area.Right, area.Bottom);
        if (Bounds != bounds) Bounds = bounds;
        if (!Visible) Show();
        if (!ReferenceEquals(snapshot, _drawn) || HasMessage) Invalidate();
        _drawn = snapshot;
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        var s = _session.Snapshot;
        // No soft edges: they would blend with the transparency colour.
        g.SmoothingMode = SmoothingMode.None;
        g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.SingleBitPerPixelGridFit;

        if (s.State == WalkState.Walking)
        {
            foreach (var path in s.Paths) DrawPath(g, s.Pose, path);
            foreach (var spot in s.Spots)
                if ((spot.Position - s.Pose.Eye).Length <= (s.Edit ? 20 : _settings.SpotReach * 2.5)) DrawSpot(g, s, spot);
            using var dot = new SolidBrush(s.Aimed != null ? Color.FromArgb(255, 190, 60) : Color.White);
            Circle(g, Brushes.Black, Width / 2f, Height / 2f, 4);
            Circle(g, dot, Width / 2f, Height / 2f, 3);
        }

        if (s.Edit) Label(g, _font, Help(), Width / 2f, Height - 60, Color.White);
        if (HasMessage) Label(g, _bold, _message, Width / 2f, Height * 0.82f, Color.White);
    }

    private string Help()
    {
        string K(GameAction a) => _settings.Keys[a];
        return $"Bewerken   {K(GameAction.EditAddSpot)} clickspot   {K(GameAction.EditAddPoint)} vloerpunt   " +
               $"{K(GameAction.EditNewPath)} nieuw pad   {K(GameAction.EditDelete)} verwijderen   " +
               $"{K(GameAction.EditUp)}/{K(GameAction.EditDown)} hoogte   {K(GameAction.ToggleEdit)} klaar";
    }

    private void DrawSpot(Graphics g, Snapshot s, Spot spot)
    {
        if (Project(s.Pose, spot.Position) is not { } p) return;
        bool aimed = ReferenceEquals(spot, s.Aimed);
        using var brush = new SolidBrush(aimed ? Color.FromArgb(255, 190, 60) : Color.FromArgb(120, 200, 255));
        Circle(g, Brushes.Black, p.X, p.Y, aimed ? 11 : 8);
        Circle(g, brush, p.X, p.Y, aimed ? 9 : 6);
        if (aimed) Label(g, _bold, $"{spot.Name}  [{_settings.Keys[GameAction.Interact]}]", p.X, p.Y + 28, Color.White);
    }

    private void DrawPath(Graphics g, Pose camera, IReadOnlyList<Vec3> path)
    {
        using var pen = new Pen(Color.FromArgb(90, 230, 130), 3);
        PointF? previous = null;
        foreach (var point in path)
        {
            var p = Project(camera, point);
            if (p is { } b)
            {
                Circle(g, Brushes.LimeGreen, b.X, b.Y, 5);
                if (previous is { } a) g.DrawLine(pen, a, b);
            }
            previous = p;
        }
    }

    private PointF? Project(Pose camera, Vec3 point)
    {
        var p = Projection.ToScreen(camera, point, _settings.FovDegrees, _settings.FovIsHorizontal, Width, Height);
        // Far outside the window GDI+ overflows.
        return p is { } v && Math.Abs(v.X) < 20000 && Math.Abs(v.Y) < 20000 ? new PointF((float)v.X, (float)v.Y) : null;
    }

    private static void Circle(Graphics g, Brush brush, float x, float y, float r) =>
        g.FillEllipse(brush, x - r, y - r, 2 * r, 2 * r);

    private static void Label(Graphics g, Font font, string text, float x, float y, Color color)
    {
        var size = g.MeasureString(text, font);
        g.FillRectangle(Brushes.Black, x - size.Width / 2 - 10, y - size.Height / 2 - 5, size.Width + 20, size.Height + 10);
        using var brush = new SolidBrush(color);
        g.DrawString(text, font, brush, x - size.Width / 2, y - size.Height / 2);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) { _timer.Dispose(); _font.Dispose(); _bold.Dispose(); }
        base.Dispose(disposing);
    }
}
