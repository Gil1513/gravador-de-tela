using System.Runtime.InteropServices;
using System.Text;

namespace GravadorTela.UI;

/// <summary>Ícones de apps e miniaturas de janelas (mesmo quando estão atrás de outras).</summary>
internal static class WindowVisuals
{
    [DllImport("user32.dll")] private static extern bool PrintWindow(IntPtr hwnd, IntPtr hdc, uint flags);
    [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(IntPtr h, int a, out RECT r, int s);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr h, out RECT r);
    [DllImport("kernel32.dll")] private static extern IntPtr OpenProcess(uint access, bool inherit, uint pid);
    [DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr h);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern bool QueryFullProcessImageName(IntPtr h, int flags, StringBuilder sb, ref int size);
    [StructLayout(LayoutKind.Sequential)] private struct RECT { public int L, T, R, B; }

    private static readonly Dictionary<string, Bitmap?> _icons = new(StringComparer.OrdinalIgnoreCase);

    public static string? ExePath(uint pid)
    {
        var h = OpenProcess(0x1000 /*QUERY_LIMITED_INFORMATION*/, false, pid);
        if (h == IntPtr.Zero) return null;
        try
        {
            var sb = new StringBuilder(1024); int n = sb.Capacity;
            return QueryFullProcessImageName(h, 0, sb, ref n) ? sb.ToString() : null;
        }
        finally { CloseHandle(h); }
    }

    /// <summary>Ícone do programa (32 px), com cache por executável.</summary>
    public static Bitmap? AppIcon(uint pid)
    {
        var path = ExePath(pid);
        if (path == null) return null;
        lock (_icons)
        {
            if (_icons.TryGetValue(path, out var b)) return b;
            try { using var ic = Icon.ExtractAssociatedIcon(path); b = ic?.ToBitmap(); } catch { b = null; }
            _icons[path] = b;
            return b;
        }
    }

    /// <summary>Miniatura da janela via PrintWindow (funciona com a janela atrás de outras).</summary>
    public static Bitmap? Thumbnail(IntPtr hwnd, int maxW)
    {
        try
        {
            if (DwmGetWindowAttribute(hwnd, 9 /*EXTENDED_FRAME_BOUNDS*/, out var fr, 16) != 0) return null;
            GetWindowRect(hwnd, out var wr);
            int w = wr.R - wr.L, h = wr.B - wr.T;
            if (w < 10 || h < 10) return null;
            using var full = new Bitmap(w, h);
            using (var g = Graphics.FromImage(full))
            {
                var hdc = g.GetHdc();
                try { PrintWindow(hwnd, hdc, 2 /*PW_RENDERFULLCONTENT*/); } finally { g.ReleaseHdc(hdc); }
            }
            // Recorta a sombra invisível em volta da janela.
            var crop = new Rectangle(fr.L - wr.L, fr.T - wr.T, fr.R - fr.L, fr.B - fr.T);
            crop.Intersect(new Rectangle(0, 0, w, h));
            if (crop.Width < 10 || crop.Height < 10) crop = new Rectangle(0, 0, w, h);
            int tw = Math.Min(maxW, crop.Width), th = Math.Max(1, (int)((long)crop.Height * tw / crop.Width));
            var t = new Bitmap(tw, th);
            using (var g = Graphics.FromImage(t))
            {
                g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBilinear;
                g.DrawImage(full, new Rectangle(0, 0, tw, th), crop, GraphicsUnit.Pixel);
            }
            return t;
        }
        catch { return null; }
    }

    /// <summary>Janelas que podem ser gravadas (visíveis, com título), sem as deste programa.</summary>
    public static List<Native.WindowInfo> RecordableWindows() =>
        Native.GetVisibleWindows(IntPtr.Zero)
            .Where(w => w.Title.Length > 0 && w.Title != "Program Manager"
                        && !w.ProcessName.Equals("GravadorTela", StringComparison.OrdinalIgnoreCase))
            .ToList();
}

/// <summary>Grade de janelas abertas com miniatura, ícone e título. Clique para escolher.</summary>
internal sealed class WindowPicker : SmoothControl
{
    private sealed class Item
    {
        public required Native.WindowInfo Info;
        public Bitmap? Thumb;
        public Bitmap? Icon;
    }

    private List<Item> _items = new();
    private IntPtr _selected;
    private int _hover = -1, _scroll;
    public event Action<IntPtr>? WindowSelected;
    public IntPtr Selected { get => _selected; set { _selected = value; Invalidate(); } }
    public Native.WindowInfo? SelectedInfo => _items.FirstOrDefault(i => i.Info.Hwnd == _selected)?.Info;
    public string EmptyText { get; set; } = "Nenhuma janela aberta";

    public WindowPicker() { Cursor = Cursors.Hand; }

    private int D(int v) => (int)Math.Round(v * DeviceDpi / 96.0);
    private int TileW => D(188);
    private int TileH => D(150);
    private int Gap => D(10);
    private int Cols => Math.Max(1, (Width + Gap) / (TileW + Gap));

    /// <summary>Recarrega a lista e as miniaturas (mantém a janela escolhida).</summary>
    public void Reload()
    {
        var wins = WindowVisuals.RecordableWindows();
        var old = _items.ToDictionary(i => i.Info.Hwnd);
        var list = new List<Item>();
        foreach (var w in wins)
        {
            old.TryGetValue(w.Hwnd, out var prev);
            var thumb = WindowVisuals.Thumbnail(w.Hwnd, TileW * 2);
            if (thumb == null && prev?.Thumb != null) thumb = new Bitmap(prev.Thumb);
            list.Add(new Item { Info = w, Thumb = thumb, Icon = WindowVisuals.AppIcon(w.Pid) });
        }
        foreach (var i in _items) i.Thumb?.Dispose();
        _items = list;
        if (_selected != IntPtr.Zero && !_items.Any(i => i.Info.Hwnd == _selected)) _selected = IntPtr.Zero;
        ClampScroll();
        Invalidate();
    }

    private Rectangle TileRect(int i)
    {
        int cols = Cols;
        int totalW = cols * TileW + (cols - 1) * Gap;
        int x0 = Math.Max(0, (Width - totalW) / 2);
        return new Rectangle(x0 + (i % cols) * (TileW + Gap), (i / cols) * (TileH + Gap) - _scroll, TileW, TileH);
    }

    private int ContentH => _items.Count == 0 ? 0 : ((_items.Count + Cols - 1) / Cols) * (TileH + Gap) - Gap;
    private void ClampScroll() => _scroll = Math.Clamp(_scroll, 0, Math.Max(0, ContentH - Height));

    protected override void OnMouseWheel(MouseEventArgs e) { _scroll -= e.Delta / 2; ClampScroll(); Invalidate(); base.OnMouseWheel(e); }
    protected override void OnResize(EventArgs e) { ClampScroll(); base.OnResize(e); }
    protected override void OnMouseMove(MouseEventArgs e)
    {
        int h = -1; for (int i = 0; i < _items.Count; i++) if (TileRect(i).Contains(e.Location)) h = i;
        if (h != _hover) { _hover = h; Invalidate(); }
        base.OnMouseMove(e);
    }
    protected override void OnMouseLeave(EventArgs e) { _hover = -1; base.OnMouseLeave(e); }
    protected override void OnMouseClick(MouseEventArgs e)
    {
        if (!Enabled) return;
        for (int i = 0; i < _items.Count; i++)
            if (TileRect(i).Contains(e.Location)) { _selected = _items[i].Info.Hwnd; Invalidate(); WindowSelected?.Invoke(_selected); }
        base.OnMouseClick(e);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics; Theme.Hq(g);
        if (_items.Count == 0)
        {
            TextRenderer.DrawText(g, EmptyText, Font, ClientRectangle, Theme.Muted, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
            return;
        }
        using var titleF = Theme.F(8.5f);
        using var nameF = Theme.F(8.5f, FontStyle.Bold);
        for (int i = 0; i < _items.Count; i++)
        {
            var r = TileRect(i);
            if (r.Bottom < 0 || r.Top > Height) continue;
            var it = _items[i];
            bool sel = it.Info.Hwnd == _selected, hov = i == _hover;
            using var path = Theme.Round(new RectangleF(r.X + 0.5f, r.Y + 0.5f, r.Width - 1, r.Height - 1), 10);
            using (var b = new SolidBrush(sel ? Color.FromArgb(40, Theme.Accent) : hov ? Theme.CardHover : Theme.Bg)) g.FillPath(b, path);

            // Miniatura
            var tr = new Rectangle(r.X + D(8), r.Y + D(8), r.Width - D(16), r.Height - D(50));
            using (var tp = Theme.Round(tr, 6))
            {
                using (var tb = new SolidBrush(Color.FromArgb(10, 12, 16))) g.FillPath(tb, tp);
                if (it.Thumb != null)
                {
                    g.SetClip(tp);
                    float k = Math.Min(tr.Width / (float)it.Thumb.Width, tr.Height / (float)it.Thumb.Height);
                    float w = it.Thumb.Width * k, h = it.Thumb.Height * k;
                    g.DrawImage(it.Thumb, tr.X + (tr.Width - w) / 2, tr.Y + (tr.Height - h) / 2, w, h);
                    if (!Enabled) using (var dim = new SolidBrush(Color.FromArgb(140, 0, 0, 0))) g.FillRectangle(dim, tr);
                    g.ResetClip();
                }
            }
            // Ícone + nome do app + título
            int ty = r.Bottom - D(38);
            if (it.Icon != null) g.DrawImage(it.Icon, r.X + D(9), ty + D(2), D(18), D(18));
            int tx = r.X + D(32);
            TextRenderer.DrawText(g, it.Info.ProcessName, nameF, new Rectangle(tx, ty, r.Right - tx - D(8), D(18)), sel ? Theme.Text : Theme.Text, TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
            TextRenderer.DrawText(g, it.Info.Title, titleF, new Rectangle(tx, ty + D(17), r.Right - tx - D(8), D(17)), Theme.Muted, TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);

            using (var pen = new Pen(sel ? Theme.Accent : hov ? Theme.Muted : Theme.Border, sel ? 2.5f : 1f)) g.DrawPath(pen, path);
            if (sel)
            {
                var ck = new RectangleF(r.Right - D(30), r.Y + D(12), D(22), D(22));
                using (var cb = new SolidBrush(Theme.Accent)) g.FillEllipse(cb, ck);
                using var cf = Theme.F(9f, FontStyle.Bold);
                TextRenderer.DrawText(g, "✓", cf, Rectangle.Round(ck), Color.White, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
            }
        }
        // Barra de rolagem fina
        if (ContentH > Height)
        {
            float vh = Height * (float)Height / ContentH, vy = (Height - vh) * _scroll / (ContentH - Height);
            using var sb = new SolidBrush(Color.FromArgb(90, Theme.Muted));
            using var sp = Theme.Round(new RectangleF(Width - D(5), vy, D(4), vh), D(2));
            g.FillPath(sb, sp);
        }
    }
}

/// <summary>Lista de apps com ícone, nome, título da janela e um marcador redondo para escolher.</summary>
internal sealed class AppChecklist : SmoothControl
{
    private sealed class Row
    {
        public uint Pid; public string Name = "", Title = ""; public Bitmap? Icon; public bool Checked;
    }
    private List<Row> _rows = new();
    private int _hover = -1, _scroll;
    public event Action? CheckedChanged;
    public IReadOnlyCollection<uint> CheckedPids => _rows.Where(r => r.Checked).Select(r => r.Pid).ToList();
    public IEnumerable<string> CheckedNames => _rows.Where(r => r.Checked).Select(r => r.Name);

    public AppChecklist() { Cursor = Cursors.Hand; }
    private int D(int v) => (int)Math.Round(v * DeviceDpi / 96.0);
    private int RowH => D(46);

    /// <summary>Recarrega os apps com janela aberta, mantendo os marcados.</summary>
    public void Reload(IEnumerable<uint>? keepChecked = null)
    {
        var keep = (keepChecked ?? CheckedPids).ToHashSet();
        var rows = new List<Row>();
        foreach (var g in WindowVisuals.RecordableWindows().GroupBy(w => w.Pid))
        {
            var f = g.First();
            rows.Add(new Row { Pid = g.Key, Name = f.ProcessName, Title = f.Title, Icon = WindowVisuals.AppIcon(g.Key), Checked = keep.Contains(g.Key) });
        }
        // Mantém a ordem estável: marcados primeiro, depois por nome.
        _rows = rows.OrderByDescending(r => r.Checked).ThenBy(r => r.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
        _scroll = Math.Clamp(_scroll, 0, Math.Max(0, _rows.Count * RowH - Height));
        Invalidate();
    }

    public void SetChecked(IEnumerable<uint> pids)
    {
        var set = pids.ToHashSet();
        foreach (var r in _rows) r.Checked = set.Contains(r.Pid);
        Invalidate();
    }

    private Rectangle RowRect(int i) => new(0, i * RowH - _scroll, Width - D(8), RowH - D(4));
    protected override void OnMouseWheel(MouseEventArgs e) { _scroll = Math.Clamp(_scroll - e.Delta / 3, 0, Math.Max(0, _rows.Count * RowH - Height)); Invalidate(); base.OnMouseWheel(e); }
    protected override void OnMouseMove(MouseEventArgs e)
    {
        int h = -1; for (int i = 0; i < _rows.Count; i++) if (RowRect(i).Contains(e.Location)) h = i;
        if (h != _hover) { _hover = h; Invalidate(); }
        base.OnMouseMove(e);
    }
    protected override void OnMouseLeave(EventArgs e) { _hover = -1; base.OnMouseLeave(e); }
    protected override void OnMouseClick(MouseEventArgs e)
    {
        if (!Enabled) return;
        for (int i = 0; i < _rows.Count; i++)
            if (RowRect(i).Contains(e.Location)) { _rows[i].Checked = !_rows[i].Checked; Invalidate(); CheckedChanged?.Invoke(); }
        base.OnMouseClick(e);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics; Theme.Hq(g);
        if (_rows.Count == 0)
        {
            TextRenderer.DrawText(g, "Nenhum app com janela aberta", Font, ClientRectangle, Theme.Muted, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
            return;
        }
        using var nameF = Theme.F(9.5f, FontStyle.Bold);
        using var titleF = Theme.F(8.5f);
        for (int i = 0; i < _rows.Count; i++)
        {
            var r = RowRect(i);
            if (r.Bottom < 0 || r.Top > Height) continue;
            var row = _rows[i];
            using var path = Theme.Round(new RectangleF(r.X, r.Y, r.Width, r.Height), 9);
            var bg = row.Checked ? Color.FromArgb(34, Theme.Accent) : i == _hover ? Theme.CardHover : Theme.Bg;
            using (var b = new SolidBrush(bg)) g.FillPath(b, path);
            if (row.Checked) using (var p = new Pen(Color.FromArgb(120, Theme.Accent))) g.DrawPath(p, path);
            if (row.Icon != null) g.DrawImage(row.Icon, r.X + D(12), r.Y + (r.Height - D(24)) / 2, D(24), D(24));
            int tx = r.X + D(46), cw = r.Width - D(46) - D(44);
            var fc = Enabled ? Theme.Text : Theme.Muted;
            TextRenderer.DrawText(g, row.Name, nameF, new Rectangle(tx, r.Y + D(4), cw, D(20)), fc, TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
            TextRenderer.DrawText(g, row.Title, titleF, new Rectangle(tx, r.Y + D(22), cw, D(18)), Theme.Muted, TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
            // Marcador redondo
            var ck = new RectangleF(r.Right - D(34), r.Y + (r.Height - D(22)) / 2f, D(22), D(22));
            if (row.Checked)
            {
                using (var cb = new SolidBrush(Theme.Accent)) g.FillEllipse(cb, ck);
                using var cf = Theme.F(9f, FontStyle.Bold);
                TextRenderer.DrawText(g, "✓", cf, Rectangle.Round(ck), Color.White, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
            }
            else using (var p = new Pen(Theme.Muted, 1.5f)) g.DrawEllipse(p, ck);
        }
    }
}

/// <summary>Painel flutuante escuro (some ao clicar fora). Não aparece nas gravações.</summary>
internal sealed class PopupPanel : Form
{
    [DllImport("dwmapi.dll")] private static extern int DwmSetWindowAttribute(IntPtr h, int a, ref int v, int s);
    private readonly Txt _title;
    private readonly Txt _hint;
    private readonly ModernButton _done = new() { Text = "Pronto", Kind = ButtonKind.Primary };
    public Control Content { get; }

    public PopupPanel(string title, string hint, Control content, Size size)
    {
        FormBorderStyle = FormBorderStyle.None; ShowInTaskbar = false; TopMost = true;
        StartPosition = FormStartPosition.Manual; BackColor = Theme.Card; ForeColor = Theme.Text; Font = Theme.F(9.5f);
        AutoScaleMode = AutoScaleMode.None; KeyPreview = true;
        int D(int v) => (int)Math.Round(v * DeviceDpi / 96.0);
        ClientSize = new Size(D(size.Width), D(size.Height));
        _title = new Txt(title, 11f, false, FontStyle.Bold) { Location = new Point(D(16), D(12)) };
        _hint = new Txt(hint, 8.5f, true) { Location = new Point(D(17), D(36)) };
        Content = content;
        content.SetBounds(D(12), D(62), ClientSize.Width - D(24), ClientSize.Height - D(62) - D(56));
        _done.SetBounds(ClientSize.Width - D(112), ClientSize.Height - D(46), D(100), D(34));
        Controls.AddRange(new Control[] { _title, _hint, content, _done });
        _done.Click += (_, _) => Close();
        Deactivate += (_, _) => { if (!IsDisposed) Close(); };
        KeyDown += (_, e) => { if (e.KeyCode is Keys.Escape or Keys.Enter) Close(); };
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        Native.HideFromCapture(Handle);
        int dark = 1; DwmSetWindowAttribute(Handle, 20, ref dark, 4);
        int round = 2; DwmSetWindowAttribute(Handle, 33, ref round, 4);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        using var pen = new Pen(Theme.Border);
        e.Graphics.DrawRectangle(pen, 0, 0, Width - 1, Height - 1);
    }

    /// <summary>Abre logo abaixo (ou acima) do controle de referência, dentro da tela.</summary>
    public void ShowBelow(Control anchor)
    {
        var p = anchor.PointToScreen(new Point(0, anchor.Height + 6));
        var wa = Screen.FromControl(anchor).WorkingArea;
        if (p.Y + Height > wa.Bottom) p.Y = anchor.PointToScreen(Point.Empty).Y - Height - 6;
        p.X = Math.Clamp(p.X, wa.Left, wa.Right - Width);
        Location = p;
        Show(anchor.FindForm());
        Activate();
    }
}
