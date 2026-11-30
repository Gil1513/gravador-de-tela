namespace GravadorTela.UI;

/// <summary>Controle deslizante com rótulo à esquerda e porcentagem à direita (0–200%).</summary>
internal sealed class Slider : SmoothControl
{
    private int _value = 100;
    private bool _drag;
    public int Maximum { get; set; } = 200;
    public event EventHandler? ValueChanged;
    public int Value
    {
        get => _value;
        set { value = Math.Clamp(value, 0, Maximum); if (_value == value) return; _value = value; Invalidate(); ValueChanged?.Invoke(this, EventArgs.Empty); }
    }

    public Slider() { Cursor = Cursors.Hand; Font = Theme.F(9f); }

    private int D(int v) => (int)Math.Round(v * DeviceDpi / 96.0);
    private Rectangle Track => new(D(150), Height / 2 - D(3), Width - D(150) - D(52), D(6));

    private void SetFromX(int x) { var t = Track; Value = (int)Math.Round((x - t.Left) / (double)Math.Max(1, t.Width) * Maximum / 5) * 5; }

    protected override void OnMouseDown(MouseEventArgs e) { if (Enabled && e.Button == MouseButtons.Left) { _drag = true; SetFromX(e.X); } base.OnMouseDown(e); }
    protected override void OnMouseMove(MouseEventArgs e) { if (_drag) SetFromX(e.X); base.OnMouseMove(e); }
    protected override void OnMouseUp(MouseEventArgs e) { _drag = false; base.OnMouseUp(e); }
    protected override void OnMouseDoubleClick(MouseEventArgs e) { if (Enabled) Value = 100; base.OnMouseDoubleClick(e); }
    protected override void OnMouseWheel(MouseEventArgs e) { if (Enabled) Value += e.Delta > 0 ? 5 : -5; base.OnMouseWheel(e); }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics; Theme.Hq(g);
        var fc = Enabled ? Theme.Text : Theme.Muted;
        TextRenderer.DrawText(g, Text, Font, new Rectangle(0, 0, D(148), Height), fc, TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
        var t = Track;
        using (var p = Theme.Round(t, t.Height / 2f)) using (var b = new SolidBrush(Theme.Bg)) g.FillPath(b, p);
        int fx = t.Left + (int)(t.Width * (_value / (double)Maximum));
        var fill = new Rectangle(t.Left, t.Top, Math.Max(t.Height, fx - t.Left), t.Height);
        using (var p = Theme.Round(fill, t.Height / 2f)) using (var b = new SolidBrush(Enabled ? Theme.Accent : Theme.Border)) g.FillPath(b, p);
        // Marca dos 100%
        int mx = t.Left + t.Width / 2;
        using (var pen = new Pen(Theme.Muted)) g.DrawLine(pen, mx, t.Top - D(4), mx, t.Bottom + D(4));
        int k = D(16);
        using (var b = new SolidBrush(Hover || _drag ? Color.White : Color.FromArgb(230, 235, 245))) g.FillEllipse(b, fx - k / 2, Height / 2 - k / 2, k, k);
        TextRenderer.DrawText(g, _value + "%", Font, new Rectangle(Width - D(48), 0, D(48), Height), fc, TextFormatFlags.VerticalCenter | TextFormatFlags.Right);
    }
}
