namespace GravadorTela.UI;

/// <summary>
/// Mostra as telas na mesma disposição do Windows, com miniatura ao vivo. Clique para escolher.
/// </summary>
internal sealed class MonitorPicker : SmoothControl
{
    private Screen[] _screens = Screen.AllScreens;
    private Bitmap?[] _thumbs = Array.Empty<Bitmap?>();
    private int _sel;
    private int _hover = -1;
    public event EventHandler? SelectionChanged;

    public Screen SelectedScreen => _screens[Math.Clamp(_sel, 0, _screens.Length - 1)];
    public int SelectedIndex => _sel;
    public int Count => _screens.Length;
    public IReadOnlyList<Screen> Screens => _screens;

    public MonitorPicker()
    {
        Height = 170; Cursor = Cursors.Hand;
        RefreshScreens();
    }

    public void Select(int i)
    {
        if (i < 0 || i >= _screens.Length || i == _sel) return;
        _sel = i; Invalidate(); SelectionChanged?.Invoke(this, EventArgs.Empty);
    }

    public void RefreshScreens()
    {
        var current = _screens.Length > 0 ? SelectedScreen.DeviceName : null;
        _screens = Screen.AllScreens.OrderBy(s => s.Bounds.X).ThenBy(s => s.Bounds.Y).ToArray();
        var idx = Array.FindIndex(_screens, s => s.DeviceName == current);
        _sel = idx >= 0 ? idx : Array.FindIndex(_screens, s => s.Primary);
        foreach (var t in _thumbs) t?.Dispose();
        _thumbs = new Bitmap?[_screens.Length];
        RefreshThumbnails();
    }

    /// <summary>Atualiza as miniaturas (a janela do gravador não aparece nelas, pois está oculta da captura).</summary>
    public void RefreshThumbnails()
    {
        for (int i = 0; i < _screens.Length; i++)
        {
            try
            {
                var b = _screens[i].Bounds;
                using var full = new Bitmap(b.Width, b.Height);
                using (var g = Graphics.FromImage(full)) g.CopyFromScreen(b.Location, Point.Empty, b.Size);
                int tw = 320, th = (int)(320.0 * b.Height / b.Width);
                var t = new Bitmap(tw, th);
                using (var g = Graphics.FromImage(t))
                {
                    g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBilinear;
                    g.DrawImage(full, 0, 0, tw, th);
                }
                _thumbs[i]?.Dispose();
                _thumbs[i] = t;
            }
            catch { }
        }
        Invalidate();
    }

    private RectangleF[] Layout()
    {
        var all = _screens.Select(s => s.Bounds).ToArray();
        int minX = all.Min(r => r.Left), minY = all.Min(r => r.Top);
        int maxX = all.Max(r => r.Right), maxY = all.Max(r => r.Bottom);
        float pad = 8, gap = 12;
        float scale = Math.Min((Width - 2 * pad - gap * (all.Length - 1)) / (float)(maxX - minX), (Height - 2 * pad) / (float)(maxY - minY));
        float totalW = (maxX - minX) * scale + gap * (all.Length - 1);
        float offX = (Width - totalW) / 2, offY = (Height - (maxY - minY) * scale) / 2;
        return all.Select((r, i) => new RectangleF(offX + (r.Left - minX) * scale + i * gap, offY + (r.Top - minY) * scale, r.Width * scale, r.Height * scale)).ToArray();
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        var rs = Layout(); int h = Array.FindIndex(rs, r => r.Contains(e.Location));
        if (h != _hover) { _hover = h; Invalidate(); }
        base.OnMouseMove(e);
    }
    protected override void OnMouseLeave(EventArgs e) { _hover = -1; base.OnMouseLeave(e); }
    protected override void OnMouseClick(MouseEventArgs e)
    {
        if (!Enabled) return;
        var rs = Layout(); int h = Array.FindIndex(rs, r => r.Contains(e.Location));
        if (h >= 0) Select(h);
        base.OnMouseClick(e);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics; Theme.Hq(g);
        if (_screens.Length == 0) return;
        var rs = Layout();
        for (int i = 0; i < rs.Length; i++)
        {
            var r = rs[i];
            bool sel = i == _sel;
            using var path = Theme.Round(r, 8);
            using (var b = new SolidBrush(Theme.Bg)) g.FillPath(b, path);
            if (_thumbs[i] != null)
            {
                g.SetClip(path);
                g.DrawImage(_thumbs[i]!, r);
                if (!sel) using (var dim = new SolidBrush(Color.FromArgb(Enabled ? 110 : 170, 0, 0, 0))) g.FillRectangle(dim, r);
                g.ResetClip();
            }
            using (var pen = new Pen(sel ? Theme.Accent : (i == _hover ? Theme.Muted : Theme.Border), sel ? 3f : 1.5f)) g.DrawPath(pen, path);

            // Selo com número e resolução
            string label = $"{i + 1}";
            var s = _screens[i];
            string info = $"{s.Bounds.Width}×{s.Bounds.Height}{(s.Primary ? " · Principal" : "")}";
            using var bf = Theme.F(13f, FontStyle.Bold);
            using var sf = Theme.F(8.5f, FontStyle.Bold);
            var badge = new RectangleF(r.X + 8, r.Y + 8, 28, 28);
            using (var bb = new SolidBrush(sel ? Theme.Accent : Color.FromArgb(200, 20, 23, 30))) g.FillEllipse(bb, badge);
            TextRenderer.DrawText(g, label, bf, Rectangle.Round(badge), Color.White, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
            var isz = TextRenderer.MeasureText(info, sf);
            var ir = new RectangleF(r.X + 8, r.Bottom - isz.Height - 14, isz.Width + 12, isz.Height + 6);
            using (var ip = Theme.Round(ir, 6)) using (var ib = new SolidBrush(Color.FromArgb(200, 14, 16, 21))) g.FillPath(ib, ip);
            TextRenderer.DrawText(g, info, sf, Rectangle.Round(ir), Color.White, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
            if (sel)
            {
                var ck = new RectangleF(r.Right - 34, r.Y + 8, 26, 26);
                using (var cb = new SolidBrush(Theme.Accent)) g.FillEllipse(cb, ck);
                TextRenderer.DrawText(g, "✓", bf, Rectangle.Round(ck), Color.White, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
            }
        }
    }
}
