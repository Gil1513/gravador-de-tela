using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace GravadorTela.UI;

/// <summary>
/// Bolinha flutuante que aparece só durante a gravação: sempre por cima, arrastável,
/// não aparece no vídeo e não rouba o foco. Clique = pausar/continuar; botão direito = menu.
/// </summary>
internal sealed class RecordingBubble : Form
{
    [StructLayout(LayoutKind.Sequential)] private struct PT { public int X, Y; }
    [StructLayout(LayoutKind.Sequential)] private struct SZ { public int W, H; }
    [StructLayout(LayoutKind.Sequential, Pack = 1)] private struct BLEND { public byte Op, Flags, Alpha, Format; }
    [DllImport("user32.dll")] private static extern bool UpdateLayeredWindow(IntPtr hwnd, IntPtr hdcDst, ref PT pptDst, ref SZ psize, IntPtr hdcSrc, ref PT pprSrc, int crKey, ref BLEND pblend, int dwFlags);
    [DllImport("user32.dll")] private static extern IntPtr GetDC(IntPtr h);
    [DllImport("user32.dll")] private static extern int ReleaseDC(IntPtr h, IntPtr dc);
    [DllImport("gdi32.dll")] private static extern IntPtr CreateCompatibleDC(IntPtr dc);
    [DllImport("gdi32.dll")] private static extern bool DeleteDC(IntPtr dc);
    [DllImport("gdi32.dll")] private static extern IntPtr SelectObject(IntPtr dc, IntPtr obj);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr obj);

    private readonly RecordPage _rp;
    private readonly System.Windows.Forms.Timer _timer = new() { Interval = 100 };
    private readonly ToolTip _tip = new();
    private bool _hover, _down, _dragging;
    private Point _downScreen, _downLoc;
    private readonly int _size;

    public event Action? StopRequested;
    public event Action? ShowBarRequested;
    public event Action? DrawRequested;

    public RecordingBubble(RecordPage rp)
    {
        _rp = rp;
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.Manual;
        TopMost = true;
        _size = (int)Math.Round(72 * DeviceDpi / 96.0);
        Size = new Size(_size, _size);
        Cursor = Cursors.Hand;

        var s = AppSettings.Current;
        var wa = Screen.PrimaryScreen!.WorkingArea;
        var pos = s.BubbleX.HasValue && s.BubbleY.HasValue ? new Point(s.BubbleX.Value, s.BubbleY.Value) : new Point(wa.Right - _size - 24, wa.Top + 140);
        if (!Screen.AllScreens.Any(sc => sc.WorkingArea.IntersectsWith(new Rectangle(pos, Size)))) pos = new Point(wa.Right - _size - 24, wa.Top + 140);
        Location = pos;

        _timer.Tick += (_, _) => Render();
    }

    protected override bool ShowWithoutActivation => true;

    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            cp.ExStyle |= 0x80000 /*LAYERED*/ | 0x80 /*TOOLWINDOW*/ | 0x8 /*TOPMOST*/ | 0x08000000 /*NOACTIVATE*/;
            return cp;
        }
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        Native.HideFromCapture(Handle); // não aparece no vídeo
        Render();
        _timer.Start();
    }

    // ---------- Desenho (janela em camadas, com transparência suave) ----------
    private void Render()
    {
        if (!IsHandleCreated) return;
        bool paused = _rp.IsPaused;
        int s = _size;
        float k = s / 72f;
        using var bmp = new Bitmap(s, s, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(bmp))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
            g.Clear(Color.Transparent);

            // Sombra suave
            for (int i = 0; i < 5; i++)
            {
                using var sh = new SolidBrush(Color.FromArgb(14, 0, 0, 0));
                float pad = (2 + i) * k;
                g.FillEllipse(sh, pad - 1 * k, pad + 2 * k, s - 2 * pad + 2 * k, s - 2 * pad);
            }

            float m = 7 * k;
            var circle = new RectangleF(m, m, s - 2 * m, s - 2 * m);
            var bg = _hover ? Color.FromArgb(250, 44, 50, 64) : Color.FromArgb(245, 30, 34, 44);
            using (var b = new SolidBrush(bg)) g.FillEllipse(b, circle);

            // Anel: vermelho pulsando gravando, amarelo pausado.
            var amber = Color.FromArgb(240, 180, 40);
            int pulse = paused ? 255 : (int)(170 + 85 * (0.5 + 0.5 * Math.Sin(Environment.TickCount64 / 1000.0 * Math.PI * 2)));
            using (var ring = new Pen(Color.FromArgb(pulse, paused ? amber : Theme.Red), 3.2f * k)) g.DrawEllipse(ring, circle);

            // Ícone: ❚❚ (clique pausa) ou ▶ (clique continua)
            float cx = s / 2f, cy = s / 2f - 5 * k;
            using (var ib = new SolidBrush(paused ? amber : Color.White))
            {
                if (paused)
                {
                    float h = 15 * k;
                    g.FillPolygon(ib, new[] { new PointF(cx - h * 0.38f, cy - h / 2), new PointF(cx - h * 0.38f, cy + h / 2), new PointF(cx + h * 0.55f, cy) });
                }
                else
                {
                    float h = 14 * k, w = 4.2f * k, gap = 3.6f * k;
                    g.FillRectangle(ib, cx - gap / 2 - w, cy - h / 2, w, h);
                    g.FillRectangle(ib, cx + gap / 2, cy - h / 2, w, h);
                }
            }

            // Tempo gravado
            var t = _rp.Elapsed;
            string txt = t.TotalHours >= 1 ? t.ToString(@"h\:mm\:ss") : t.ToString(@"mm\:ss");
            using var f = new Font(Theme.FontName, (t.TotalHours >= 1 ? 6.6f : 7.6f) * k, FontStyle.Bold, GraphicsUnit.Point);
            using var tb = new SolidBrush(paused ? amber : Color.FromArgb(225, 230, 240));
            var fmt = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
            g.DrawString(txt, f, tb, new RectangleF(0, cy + 9 * k, s, 14 * k), fmt);
        }
        Apply(bmp);
    }

    private void Apply(Bitmap bmp)
    {
        IntPtr screen = GetDC(IntPtr.Zero), mem = CreateCompatibleDC(screen);
        IntPtr hbmp = bmp.GetHbitmap(Color.FromArgb(0)), old = SelectObject(mem, hbmp);
        try
        {
            var size = new SZ { W = bmp.Width, H = bmp.Height };
            var src = new PT();
            var dst = new PT { X = Left, Y = Top };
            var blend = new BLEND { Op = 0, Flags = 0, Alpha = 255, Format = 1 /*AC_SRC_ALPHA*/ };
            UpdateLayeredWindow(Handle, screen, ref dst, ref size, mem, ref src, 0, ref blend, 2 /*ULW_ALPHA*/);
        }
        finally
        {
            SelectObject(mem, old); DeleteObject(hbmp); DeleteDC(mem); ReleaseDC(IntPtr.Zero, screen);
        }
    }

    // ---------- Mouse: clique pausa, arrastar move, botão direito abre menu ----------
    protected override void OnMouseEnter(EventArgs e) { _hover = true; UpdateTip(); Render(); base.OnMouseEnter(e); }
    protected override void OnMouseLeave(EventArgs e) { _hover = false; Render(); base.OnMouseLeave(e); }

    private void UpdateTip() => _tip.SetToolTip(this, _rp.IsPaused ? "Clique para continuar a gravação" : "Clique para pausar · botão direito: mais opções · arraste para mover");

    protected override void OnMouseDown(MouseEventArgs e)
    {
        if (e.Button == MouseButtons.Left) { _down = true; _dragging = false; _downScreen = Cursor.Position; _downLoc = Location; }
        base.OnMouseDown(e);
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        if (_down)
        {
            var p = Cursor.Position;
            int dx = p.X - _downScreen.X, dy = p.Y - _downScreen.Y;
            if (!_dragging && Math.Abs(dx) + Math.Abs(dy) > 4) _dragging = true;
            if (_dragging) { Location = new Point(_downLoc.X + dx, _downLoc.Y + dy); Render(); }
        }
        base.OnMouseMove(e);
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        if (e.Button == MouseButtons.Left && _down)
        {
            _down = false;
            if (_dragging) { AppSettings.Current.BubbleX = Left; AppSettings.Current.BubbleY = Top; AppSettings.Current.Save(); }
            else ShowMenu(); // clique: opções de pausar e parar
        }
        else if (e.Button == MouseButtons.Right) ShowMenu();
        base.OnMouseUp(e);
    }

    private void ShowMenu()
    {
        var menu = new ContextMenuStrip { Renderer = new DarkMenuRenderer(), ShowImageMargin = false, Font = Theme.F(9.5f) };
        var pause = new ToolStripMenuItem(_rp.IsPaused ? "▶  Continuar  (Ctrl+Alt+P)" : "❚❚  Pausar  (Ctrl+Alt+P)");
        pause.Click += (_, _) => { _rp.TogglePause(); UpdateTip(); Render(); };
        var stop = new ToolStripMenuItem("■  Parar e salvar  (Ctrl+Alt+R)");
        stop.Click += (_, _) => StopRequested?.Invoke();
        var draw = new ToolStripMenuItem("✎  Desenhar na tela  (Ctrl+Alt+D)");
        draw.Click += (_, _) => DrawRequested?.Invoke();
        var bar = new ToolStripMenuItem("Mostrar a barra do gravador");
        pause.Font = stop.Font = new Font(menu.Font, FontStyle.Bold);
        bar.Click += (_, _) => ShowBarRequested?.Invoke();
        var hide = new ToolStripMenuItem("Esconder a bolinha nesta gravação");
        hide.Click += (_, _) => Hide();
        menu.Items.AddRange(new ToolStripItem[] { pause, stop, draw, new ToolStripSeparator(), bar, hide });
        menu.Closed += (_, _) => BeginInvoke(menu.Dispose);
        menu.Show(Cursor.Position);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) { _timer.Dispose(); _tip.Dispose(); }
        base.Dispose(disposing);
    }
}
