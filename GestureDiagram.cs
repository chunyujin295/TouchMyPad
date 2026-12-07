using System.Drawing.Drawing2D;

namespace TouchMyPad;

internal enum Motion { Tap, DoubleTap, Drag, Up, Down, Left, Right, Scroll, Pinch, Spread, Rotate, EdgeLeft }

internal sealed class GestureDiagram : Control
{
    private readonly int fingers;
    private readonly Motion motion;
    private readonly System.Windows.Forms.Timer? animation;
    private float phase;

    internal GestureDiagram(int fingers, Motion motion, string description, bool animate = false)
    {
        this.fingers = fingers;
        this.motion = motion;
        AccessibleName = description;
        AccessibleRole = AccessibleRole.Graphic;
        Dock = DockStyle.Fill;
        Margin = Padding.Empty;
        DoubleBuffered = true;
        BackColor = Color.FromArgb(238, 242, 251);
        if (animate)
        {
            animation = new System.Windows.Forms.Timer { Interval = 42 };
            animation.Tick += (_, _) => { phase = (phase + .033f) % 1; Invalidate(); };
        }
    }

    protected override void OnVisibleChanged(EventArgs e)
    {
        base.OnVisibleChanged(e);
        if (animation is not null)
            animation.Enabled = Visible;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
            animation?.Dispose();
        base.Dispose(disposing);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        if (Width == 0 || Height == 0)
            return;

        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        var scale = Math.Min(Width / 300f, Height / 170f);
        g.TranslateTransform((Width - 300 * scale) / 2, (Height - 170 * scale) / 2);
        g.ScaleTransform(scale, scale);
        using var plate = RoundedRectangle(new RectangleF(20, 13, 260, 144), 13);
        using var fill = new SolidBrush(Color.FromArgb(252, 253, 255));
        using var border = new Pen(Color.FromArgb(192, 205, 227), 1.5f);
        g.FillPath(fill, plate);
        g.DrawPath(border, plate);
        using var axis = new Pen(Color.FromArgb(228, 233, 243));
        g.DrawLine(axis, 150, 24, 150, 146);
        g.DrawLine(axis, 30, 85, 270, 85);

        var accent = Color.FromArgb(55, 77, 188);
        using var start = new Pen(Color.FromArgb(161, 172, 220), 2);
        using var trail = new Pen(Color.FromArgb(115, 133, 207), 2.2f) { DashStyle = DashStyle.Dot };
        using var dot = new SolidBrush(accent);
        using var endCap = new AdjustableArrowCap(4, 4);
        using var arrow = new Pen(accent, 2.1f) { CustomEndCap = endCap };
        var t = animation is null ? 0.65f : Math.Clamp((phase - 0.1f) / 0.75f, 0, 1);
        for (var i = 0; i < fingers; i++)
        {
            var begin = Position(i, 0);
            var end = Position(i, 1);
            var point = Position(i, t);
            if (motion is Motion.Tap or Motion.DoubleTap)
            {
                var pulse = animation is null ? 1 : MathF.Abs(MathF.Sin(t * MathF.PI * (motion == Motion.DoubleTap ? 2 : 1)));
                var radius = 12 + 7 * pulse;
                g.DrawEllipse(start, point.X - radius, point.Y - radius, radius * 2, radius * 2);
            }
            else
            {
                g.DrawEllipse(start, begin.X - 6, begin.Y - 6, 12, 12);
                var path = Enumerable.Range(0, 10).Select(step => Position(i, step / 9f)).ToArray();
                g.DrawLines(trail, path);
                g.DrawLine(arrow, Position(i, .78f), end);
            }
            g.FillEllipse(dot, point.X - 7, point.Y - 7, 14, 14);
        }
    }

    private PointF Position(int finger, float t)
    {
        var offset = (finger - (fingers - 1) / 2f) * 32;
        if (motion == Motion.Rotate)
        {
            var angle = finger * MathF.PI + (.15f + t * .85f) * MathF.PI;
            return new PointF(150 + 39 * MathF.Cos(angle), 85 + 39 * MathF.Sin(angle));
        }
        if (motion is Motion.Pinch or Motion.Spread)
        {
            var factor = motion == Motion.Pinch ? 1.55f - .9f * t : .65f + .9f * t;
            var x = fingers == 4 ? (finger % 2 == 0 ? -40 : 40) : offset * 1.8f;
            var y = fingers == 4 ? (finger < 2 ? -27 : 27) : 0;
            return new PointF(150 + x * factor, 85 + y * factor);
        }

        var delta = 2 * t - 1;
        return motion switch
        {
            Motion.EdgeLeft => new PointF(231 - 70 * t + offset, 85 + finger * 17),
            Motion.Up => new PointF(150 + offset, 85 - 49 * delta),
            Motion.Down or Motion.Scroll => new PointF(150 + offset, 85 + 49 * delta),
            Motion.Left => new PointF(150 - 53 * delta + offset * .35f, 85 + offset * .73f),
            Motion.Right => new PointF(150 + 53 * delta + offset * .35f, 85 + offset * .73f),
            Motion.Drag => new PointF(150 + offset + 39 * delta, 85 - 31 * delta),
            _ => new PointF(150 + offset, 85)
        };
    }

    private static GraphicsPath RoundedRectangle(RectangleF bounds, float radius)
    {
        var path = new GraphicsPath();
        float d = radius * 2;
        path.AddArc(bounds.X, bounds.Y, d, d, 180, 90);
        path.AddArc(bounds.Right - d, bounds.Y, d, d, 270, 90);
        path.AddArc(bounds.Right - d, bounds.Bottom - d, d, d, 0, 90);
        path.AddArc(bounds.X, bounds.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }
}
