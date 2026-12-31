using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;

namespace NetSwitch;

public static class Theme
{
    public static readonly Color Back = Color.FromArgb(28, 28, 30);
    public static readonly Color Panel = Color.FromArgb(44, 44, 46);
    public static readonly Color Deep = Color.Black;
    public static readonly Color Text = Color.White;
    public static readonly Color Muted = Color.FromArgb(184, 184, 184);
    public static readonly Color Yellow = Color.FromArgb(255, 212, 0);
    public static readonly Color Button = Color.FromArgb(58, 58, 60);

    [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr h, int attr, ref int value, int size);

    public static void DarkTitle(IntPtr handle)
    {
        int on = 1;
        _ = DwmSetWindowAttribute(handle, 20, ref on, sizeof(int));
    }

    public static Color Mix(Color a, Color b, float t) => Color.FromArgb(
        (int)(a.R + (b.R - a.R) * t), (int)(a.G + (b.G - a.G) * t), (int)(a.B + (b.B - a.B) * t));
}

// Flat button with a short hover fade.
public sealed class FlatButton : Button
{
    readonly System.Windows.Forms.Timer _anim = new() { Interval = 15 };
    float _level;
    bool _over, _accent;

    public bool Accent { get => _accent; set { _accent = value; Paint_(); } }

    public FlatButton()
    {
        FlatStyle = FlatStyle.Flat;
        FlatAppearance.BorderSize = 0;
        AutoSize = true;
        Padding = new Padding(10, 5, 10, 5);
        Margin = new Padding(0, 0, 8, 8);
        Cursor = Cursors.Hand;
        _anim.Tick += (_, _) =>
        {
            _level = Math.Clamp(_level + (_over ? 0.15f : -0.15f), 0f, 1f);
            Paint_();
            if (_level is 0f or 1f) _anim.Stop();
        };
        Paint_();
    }

    void Paint_()
    {
        var normal = _accent ? Theme.Yellow : Theme.Button;
        var hover = _accent ? Color.FromArgb(255, 232, 110) : Color.FromArgb(92, 92, 96);
        BackColor = Theme.Mix(normal, hover, _level);
        FlatAppearance.MouseOverBackColor = BackColor;
        ForeColor = _accent ? Color.Black : Theme.Text;
    }

    protected override void OnMouseEnter(EventArgs e) { _over = true; _anim.Start(); base.OnMouseEnter(e); }
    protected override void OnMouseLeave(EventArgs e) { _over = false; _anim.Start(); base.OnMouseLeave(e); }
    protected override void Dispose(bool disposing) { if (disposing) _anim.Dispose(); base.Dispose(disposing); }
}

public abstract class Painted : Control
{
    protected Painted()
    {
        DoubleBuffered = true;
        ResizeRedraw = true;
        BackColor = Theme.Deep;
        Margin = new Padding(0, 0, 8, 8);
    }

    protected float S => DeviceDpi / 96f;
}

public sealed class SpeedCard : Painted
{
    string _title = "", _value = "—";
    bool _accent;
    readonly Font _big = new("Segoe UI", 18, FontStyle.Bold);

    public void Set(string title, string value, bool accent)
    {
        _title = title; _value = value; _accent = accent;
        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        TextRenderer.DrawText(e.Graphics, _title, Font, new Point((int)(10 * S), (int)(8 * S)), Theme.Muted);
        TextRenderer.DrawText(e.Graphics, _value, _big, new Point((int)(8 * S), (int)(32 * S)), _accent ? Theme.Yellow : Theme.Text);
        if (!_accent) return;
        using var pen = new Pen(Theme.Yellow, S);
        e.Graphics.DrawRectangle(pen, 0, 0, Width - 1, Height - 1);
    }
}

// Last 60 seconds of download speed for both lines.
public sealed class SpeedGraph : Painted
{
    readonly Queue<(float V, float M)> _data = new();

    public void Add(double vdsl, double mobile)
    {
        _data.Enqueue(((float)vdsl, (float)mobile));
        while (_data.Count > 60) _data.Dequeue();
        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        var d = _data.ToArray();
        float max = Math.Max(10, d.Length == 0 ? 0 : d.Max(x => Math.Max(x.V, x.M)));
        using var grid = new Pen(Theme.Panel);
        for (int i = 1; i < 4; i++) g.DrawLine(grid, 0, Height * i / 4, Width, Height * i / 4);
        TextRenderer.DrawText(g, $"{max:0} Mbps", Font, new Point(4, 2), Theme.Muted);
        if (d.Length < 2) return;
        void Line(Func<(float V, float M), float> pick, Color color, float width)
        {
            var points = d.Select((x, i) => new PointF(
                Width - (d.Length - 1 - i) * Width / 59f,
                Height - 3 - pick(x) / max * (Height - 8))).ToArray();
            using var pen = new Pen(color, width * S) { LineJoin = LineJoin.Round };
            g.DrawLines(pen, points);
        }
        Line(x => x.V, Theme.Text, 1.5f);
        Line(x => x.M, Theme.Yellow, 2f);
    }
}

public sealed class UsageBar : Painted
{
    double _fraction;
    string _text = "";

    public void Set(double fraction, string text)
    {
        _fraction = Math.Clamp(fraction, 0, 1); _text = text;
        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        TextRenderer.DrawText(e.Graphics, _text, Font, new Point((int)(10 * S), (int)(6 * S)), Theme.Text);
        int y = Height - (int)(10 * S), h = (int)(5 * S), x = (int)(10 * S), w = Width - 2 * x;
        using var track = new SolidBrush(Theme.Panel);
        using var fill = new SolidBrush(Theme.Yellow);
        e.Graphics.FillRectangle(track, x, y, w, h);
        e.Graphics.FillRectangle(fill, x, y, (int)(w * _fraction), h);
    }
}

// Status line with a moving bar while something is loading.
public sealed class BusyBar : Painted
{
    readonly System.Windows.Forms.Timer _anim = new() { Interval = 20 };
    string _text = "";
    float _pos;
    bool _busy;

    public BusyBar()
    {
        BackColor = Theme.Panel;
        _anim.Tick += (_, _) => { _pos = (_pos + 0.015f) % 1.3f; Invalidate(); };
    }

    public void Show(string text, bool busy)
    {
        _text = text; _busy = busy;
        if (busy) _anim.Start(); else _anim.Stop();
        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        TextRenderer.DrawText(e.Graphics, _text, Font, new Rectangle((int)(10 * S), (int)(6 * S), Width - (int)(20 * S), Height - (int)(14 * S)),
            Theme.Text, TextFormatFlags.WordBreak | TextFormatFlags.EndEllipsis);
        if (!_busy) return;
        int y = Height - (int)(5 * S), h = (int)(4 * S);
        using var track = new SolidBrush(Theme.Deep);
        using var fill = new SolidBrush(Theme.Yellow);
        e.Graphics.FillRectangle(track, 0, y, Width, h);
        e.Graphics.FillRectangle(fill, (_pos - 0.3f) * Width, y, 0.3f * Width, h);
    }

    protected override void Dispose(bool disposing) { if (disposing) _anim.Dispose(); base.Dispose(disposing); }
}

// Notification that slides in at the bottom right without taking focus.
public sealed class Toast : Form
{
    static readonly List<Toast> Open_ = new();
    readonly System.Windows.Forms.Timer _anim = new() { Interval = 15 };
    readonly string _title, _body;
    int _ticks, _targetX;

    Toast(string title, string body)
    {
        _title = title; _body = body;
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        TopMost = true;
        StartPosition = FormStartPosition.Manual;
        BackColor = Theme.Panel;
        DoubleBuffered = true;
        Font = new Font("Segoe UI", 10);
        Opacity = 0;
    }

    protected override bool ShowWithoutActivation => true;

    protected override CreateParams CreateParams
    {
        get
        {
            var p = base.CreateParams;
            p.ExStyle |= 0x08000000 | 0x80; // no activate, tool window
            return p;
        }
    }

    public static void Pop(string title, string body, bool sound)
    {
        var t = new Toast(title, body);
        float s = t.DeviceDpi / 96f;
        t.Size = new Size((int)(320 * s), (int)(84 * s));
        var area = Screen.PrimaryScreen!.WorkingArea;
        t._targetX = area.Right - t.Width - 12;
        t.Location = new Point(area.Right, area.Bottom - (t.Height + 8) * (Open_.Count % 5 + 1));
        Open_.Add(t);
        t._anim.Tick += (_, _) => t.Step();
        t.Show();
        t._anim.Start();
        if (sound) System.Media.SystemSounds.Asterisk.Play();
    }

    void Step()
    {
        _ticks++;
        if (_ticks < 330)
        {
            Opacity = Math.Min(1, Opacity + 0.08);
            Left += (int)Math.Floor((_targetX - Left) * 0.25);
        }
        else
        {
            Opacity -= 0.06;
            if (Opacity <= 0.05) { _anim.Stop(); Open_.Remove(this); Close(); }
        }
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        float s = DeviceDpi / 96f;
        using var accent = new SolidBrush(Theme.Yellow);
        e.Graphics.FillRectangle(accent, 0, 0, 4 * s, Height);
        using var bold = new Font(Font, FontStyle.Bold);
        TextRenderer.DrawText(e.Graphics, _title, bold, new Point((int)(14 * s), (int)(10 * s)), Theme.Text);
        TextRenderer.DrawText(e.Graphics, _body, Font, new Rectangle((int)(14 * s), (int)(34 * s), Width - (int)(24 * s), Height - (int)(38 * s)),
            Theme.Muted, TextFormatFlags.WordBreak | TextFormatFlags.EndEllipsis);
    }

    protected override void Dispose(bool disposing) { if (disposing) _anim.Dispose(); base.Dispose(disposing); }
}
