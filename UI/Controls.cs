using System.Drawing.Drawing2D;
using System.Drawing.Text;

namespace GravadorTela.UI;

/// <summary>Paleta e utilitários de desenho do tema escuro.</summary>
internal static class Theme
{
    public static readonly Color Bg = Color.FromArgb(14, 16, 21);
    public static readonly Color Sidebar = Color.FromArgb(20, 23, 30);
    public static readonly Color Card = Color.FromArgb(26, 30, 39);
    public static readonly Color CardHover = Color.FromArgb(34, 39, 50);
    public static readonly Color Border = Color.FromArgb(44, 50, 63);
    public static readonly Color Text = Color.FromArgb(234, 236, 240);
    public static readonly Color Muted = Color.FromArgb(150, 157, 170);
    public static readonly Color Accent = Color.FromArgb(79, 140, 255);
    public static readonly Color AccentDim = Color.FromArgb(40, 79, 140, 255);
    public static readonly Color Red = Color.FromArgb(239, 68, 68);
    public static readonly Color Green = Color.FromArgb(34, 197, 94);

    public const string FontName = "Segoe UI";
    public static Font F(float size, FontStyle st = FontStyle.Regular) => new(FontName, size, st);

    public static GraphicsPath Round(RectangleF r, float rad)
    {
        var p = new GraphicsPath();
        float d = rad * 2;
        if (rad <= 0) { p.AddRectangle(r); return p; }
        p.AddArc(r.X, r.Y, d, d, 180, 90);
        p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        p.CloseFigure();
        return p;
    }

    public static void Hq(Graphics g)
    {
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
    }
}

/// <summary>Base com double buffering e pintura do fundo do pai.</summary>
internal abstract class SmoothControl : Control
{
    protected SmoothControl()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint |
                 ControlStyles.ResizeRedraw | ControlStyles.SupportsTransparentBackColor, true);
        BackColor = Color.Transparent;
        ForeColor = Theme.Text;
        Font = Theme.F(9.5f);
    }
    protected bool Hover;
    protected override void OnMouseEnter(EventArgs e) { Hover = true; Invalidate(); base.OnMouseEnter(e); }
    protected override void OnMouseLeave(EventArgs e) { Hover = false; Invalidate(); base.OnMouseLeave(e); }
    protected override void OnEnabledChanged(EventArgs e) { Invalidate(); base.OnEnabledChanged(e); }
    protected override void OnTextChanged(EventArgs e) { Invalidate(); base.OnTextChanged(e); }
}

/// <summary>Painel com cantos arredondados, título opcional.</summary>
internal sealed class Card : Panel
{
    public string Title { get; set; } = "";
    public string Subtitle { get; set; } = "";
    public Card()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
        BackColor = Theme.Bg;
        ForeColor = Theme.Text;
        Padding = new Padding(18, 48, 18, 16);
    }
    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics; Theme.Hq(g);
        using var path = Theme.Round(new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f), 14);
        using var b = new SolidBrush(Theme.Card);
        using var pen = new Pen(Theme.Border);
        g.FillPath(b, path); g.DrawPath(pen, path);
        if (Title.Length > 0)
        {
            using var tf = Theme.F(11f, FontStyle.Bold);
            TextRenderer.DrawText(g, Title, tf, new Point(16, 14), Theme.Text);
            if (Subtitle.Length > 0)
            {
                using var sf = Theme.F(9f);
                var w = TextRenderer.MeasureText(Title, tf).Width;
                TextRenderer.DrawText(g, Subtitle, sf, new Point(16 + w + 4, 17), Theme.Muted);
            }
        }
    }
}

internal enum ButtonKind { Normal, Primary, Danger, Ghost }

internal sealed class ModernButton : SmoothControl
{
    public ButtonKind Kind { get; set; } = ButtonKind.Normal;
    public string Icon { get; set; } = "";
    private bool _down;
    public ModernButton() { Cursor = Cursors.Hand; Height = 36; Width = 120; }
    protected override void OnMouseDown(MouseEventArgs e) { _down = true; Invalidate(); base.OnMouseDown(e); }
    protected override void OnMouseUp(MouseEventArgs e) { _down = false; Invalidate(); base.OnMouseUp(e); }
    protected override void OnTextChanged(EventArgs e) { Invalidate(); base.OnTextChanged(e); }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics; Theme.Hq(g);
        Color bg = Kind switch
        {
            ButtonKind.Primary => Theme.Accent,
            ButtonKind.Danger => Theme.Red,
            ButtonKind.Ghost => Color.Transparent,
            _ => Theme.CardHover,
        };
        if (Hover && Enabled) bg = Kind == ButtonKind.Ghost ? Theme.CardHover : ControlPaint.Light(bg, 0.15f);
        if (_down && Enabled) bg = ControlPaint.Dark(bg, 0.05f);
        if (!Enabled && Kind != ButtonKind.Ghost) bg = Color.FromArgb(120, bg);
        using var path = Theme.Round(new RectangleF(0, 0, Width - 1, Height - 1), 9);
        using (var b = new SolidBrush(bg)) g.FillPath(b, path);
        if (Kind is ButtonKind.Normal or ButtonKind.Ghost) using (var p = new Pen(Theme.Border)) g.DrawPath(p, path);
        var txt = Icon.Length > 0 ? Icon + "  " + Text : Text;
        var fc = Enabled ? (Kind is ButtonKind.Primary or ButtonKind.Danger ? Color.White : Theme.Text) : Theme.Muted;
        TextRenderer.DrawText(g, txt, Font, ClientRectangle, fc, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
    }
}

/// <summary>Interruptor liga/desliga com rótulo e descrição.</summary>
internal sealed class ToggleSwitch : SmoothControl
{
    private bool _checked;
    public string Description { get; set; } = "";
    public event EventHandler? CheckedChanged;
    public bool Checked { get => _checked; set { if (_checked == value) return; _checked = value; Invalidate(); CheckedChanged?.Invoke(this, EventArgs.Empty); } }
    public ToggleSwitch() { Cursor = Cursors.Hand; Height = 44; Width = 300; }
    protected override void OnClick(EventArgs e) { if (Enabled) Checked = !Checked; base.OnClick(e); }
    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics; Theme.Hq(g);
        var r = new RectangleF(0, (Height - 22) / 2f, 40, 22);
        using (var path = Theme.Round(r, 11))
        using (var b = new SolidBrush(_checked ? Theme.Accent : Theme.Border))
            g.FillPath(Enabled ? b : new SolidBrush(Color.FromArgb(100, b.Color)), path);
        float kx = _checked ? r.Right - 19 : r.X + 3;
        using (var kb = new SolidBrush(Color.White)) g.FillEllipse(kb, kx, r.Y + 3, 16, 16);
        var fc = Enabled ? Theme.Text : Theme.Muted;
        if (Description.Length > 0)
        {
            TextRenderer.DrawText(g, Text, Font, new Point(52, 4), fc);
            using var sf = Theme.F(8.5f);
            TextRenderer.DrawText(g, Description, sf, new Point(52, 23), Theme.Muted);
        }
        else TextRenderer.DrawText(g, Text, Font, new Rectangle(52, 0, Width - 52, Height), fc, TextFormatFlags.VerticalCenter);
    }
}

/// <summary>Controle segmentado (pílulas) — escolha única.</summary>
internal sealed class Segmented : SmoothControl
{
    private string[] _items = Array.Empty<string>();
    private int _sel;
    private int _hoverIdx = -1;
    public event EventHandler? SelectedIndexChanged;
    public string[] Items { get => _items; set { _items = value; Invalidate(); } }
    public int SelectedIndex { get => _sel; set { if (_sel == value) return; _sel = value; Invalidate(); SelectedIndexChanged?.Invoke(this, EventArgs.Empty); } }
    public Segmented() { Height = 34; Cursor = Cursors.Hand; }
    private RectangleF Seg(int i) { float w = (Width - 8f) / _items.Length; return new RectangleF(4 + i * w, 4, w, Height - 8); }
    protected override void OnMouseMove(MouseEventArgs e)
    {
        int h = -1; for (int i = 0; i < _items.Length; i++) if (Seg(i).Contains(e.Location)) h = i;
        if (h != _hoverIdx) { _hoverIdx = h; Invalidate(); }
        base.OnMouseMove(e);
    }
    protected override void OnMouseLeave(EventArgs e) { _hoverIdx = -1; base.OnMouseLeave(e); }
    protected override void OnMouseClick(MouseEventArgs e)
    {
        if (!Enabled) return;
        for (int i = 0; i < _items.Length; i++) if (Seg(i).Contains(e.Location)) SelectedIndex = i;
        base.OnMouseClick(e);
    }
    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics; Theme.Hq(g);
        using (var path = Theme.Round(new RectangleF(0, 0, Width - 1, Height - 1), 10))
        using (var b = new SolidBrush(Theme.Bg)) { g.FillPath(b, path); using var p = new Pen(Theme.Border); g.DrawPath(p, path); }
        for (int i = 0; i < _items.Length; i++)
        {
            var r = Seg(i);
            if (i == _sel || i == _hoverIdx)
            {
                using var path = Theme.Round(r, 7);
                using var b = new SolidBrush(i == _sel ? (Enabled ? Theme.Accent : Theme.Border) : Theme.CardHover);
                g.FillPath(b, path);
            }
            var fc = i == _sel ? Color.White : (Enabled ? Theme.Text : Theme.Muted);
            TextRenderer.DrawText(g, _items[i], Font, Rectangle.Round(r), fc, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
        }
    }
}

/// <summary>Botão redondo de gravar/parar.</summary>
internal sealed class RecordButton : SmoothControl
{
    private bool _recording;
    public bool Recording { get => _recording; set { _recording = value; Invalidate(); } }
    private float _pulse;
    private readonly System.Windows.Forms.Timer _t = new() { Interval = 40 };
    public RecordButton()
    {
        Cursor = Cursors.Hand; Size = new Size(84, 84);
        _t.Tick += (_, _) => { if (_recording) { _pulse = (_pulse + 0.06f) % 1f; Invalidate(); } };
        _t.Start();
    }
    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics; Theme.Hq(g);
        float s = Math.Min(Width, Height) - 2;
        if (_recording)
        {
            int a = (int)(90 * (1 - _pulse));
            float grow = 10 * _pulse;
            using var pb = new SolidBrush(Color.FromArgb(a, Theme.Red));
            g.FillEllipse(pb, 1 + 8 - grow, 1 + 8 - grow, s - 16 + 2 * grow, s - 16 + 2 * grow);
        }
        var c = Enabled ? (Hover ? ControlPaint.Light(Theme.Red, 0.2f) : Theme.Red) : Theme.Border;
        using (var b = new SolidBrush(c)) g.FillEllipse(b, 9, 9, s - 16, s - 16);
        using (var w = new SolidBrush(Color.White))
        {
            float cx = Width / 2f, cy = Height / 2f;
            if (_recording) using (var p = Theme.Round(new RectangleF(cx - 11, cy - 11, 22, 22), 4)) g.FillPath(w, p);
            else g.FillEllipse(w, cx - 12, cy - 12, 24, 24);
        }
    }
}

/// <summary>Item de navegação lateral.</summary>
internal sealed class NavItem : SmoothControl
{
    public bool Selected { get => _sel; set { _sel = value; Invalidate(); } }
    private bool _sel;
    public string Icon { get; set; } = "";
    public NavItem() { Cursor = Cursors.Hand; Height = 44; Font = Theme.F(10f); }
    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics; Theme.Hq(g);
        if (_sel || Hover)
        {
            using var path = Theme.Round(new RectangleF(0, 0, Width - 1, Height - 1), 9);
            using var b = new SolidBrush(_sel ? Theme.AccentDim : Theme.CardHover);
            g.FillPath(b, path);
        }
        if (_sel) using (var b = new SolidBrush(Theme.Accent)) g.FillRectangle(b, 0, 12, 3, Height - 24);
        using var icf = new Font("Segoe UI Symbol", 12f);
        TextRenderer.DrawText(g, Icon, icf, new Rectangle(10, 0, 30, Height), _sel ? Theme.Accent : Theme.Muted, TextFormatFlags.VerticalCenter | TextFormatFlags.HorizontalCenter);
        TextRenderer.DrawText(g, Text, Font, new Rectangle(46, 0, Width - 46, Height), _sel ? Theme.Text : Theme.Muted, TextFormatFlags.VerticalCenter);
    }
}

/// <summary>Rótulo simples transparente.</summary>
internal sealed class Txt : Label
{
    public Txt(string text, float size = 9.5f, bool muted = false, FontStyle st = FontStyle.Regular)
    {
        Text = text; AutoSize = true; BackColor = Color.Transparent;
        ForeColor = muted ? Theme.Muted : Theme.Text; Font = Theme.F(size, st);
    }
}
