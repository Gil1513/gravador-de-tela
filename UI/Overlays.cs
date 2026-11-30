using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace GravadorTela.UI;

/// <summary>Desenha um bitmap com transparência suave numa janela em camadas (WS_EX_LAYERED).</summary>
internal static class Layered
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

    public static void Apply(IntPtr hwnd, Point location, Bitmap bmp)
    {
        IntPtr screen = GetDC(IntPtr.Zero), mem = CreateCompatibleDC(screen);
        IntPtr hbmp = bmp.GetHbitmap(Color.FromArgb(0)), old = SelectObject(mem, hbmp);
        try
        {
            var size = new SZ { W = bmp.Width, H = bmp.Height };
            var src = new PT();
            var dst = new PT { X = location.X, Y = location.Y };
            var blend = new BLEND { Alpha = 255, Format = 1 };
            UpdateLayeredWindow(hwnd, screen, ref dst, ref size, mem, ref src, 0, ref blend, 2);
        }
        finally { SelectObject(mem, old); DeleteObject(hbmp); DeleteDC(mem); ReleaseDC(IntPtr.Zero, screen); }
    }
}

/// <summary>
/// Destaque de cliques: enquanto ligado, cada clique do mouse mostra um círculo que se expande.
/// O círculo APARECE na gravação (é a ideia) e não atrapalha: o mouse passa através dele.
/// </summary>
internal sealed class ClickHighlighter : IDisposable
{
    private delegate IntPtr HookProc(int code, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll")] private static extern IntPtr SetWindowsHookEx(int id, HookProc proc, IntPtr hMod, uint thread);
    [DllImport("user32.dll")] private static extern bool UnhookWindowsHookEx(IntPtr h);
    [DllImport("user32.dll")] private static extern IntPtr CallNextHookEx(IntPtr h, int code, IntPtr w, IntPtr l);
    [DllImport("kernel32.dll")] private static extern IntPtr GetModuleHandle(string? name);

    private readonly HookProc _proc;
    private IntPtr _hook;

    public ClickHighlighter()
    {
        _proc = Callback;
        _hook = SetWindowsHookEx(14 /*WH_MOUSE_LL*/, _proc, GetModuleHandle(null), 0);
    }

    private IntPtr Callback(int code, IntPtr w, IntPtr l)
    {
        if (code >= 0)
        {
            int msg = w.ToInt32();
            if (msg is 0x201 or 0x204) // botão esquerdo / direito
            {
                var pt = new Point(Marshal.ReadInt32(l), Marshal.ReadInt32(l, 4));
                bool right = msg == 0x204;
                // Mostra depois que o clique seguir o caminho dele (não atrasa o clique).
                System.Threading.SynchronizationContext.Current?.Post(_ => new Ripple(pt, right).Start(), null);
            }
        }
        return CallNextHookEx(_hook, code, w, l);
    }

    public void Dispose()
    {
        if (_hook != IntPtr.Zero) { UnhookWindowsHookEx(_hook); _hook = IntPtr.Zero; }
    }

    private sealed class Ripple : Form
    {
        private readonly Point _center;
        private readonly bool _right;
        private readonly int _size;
        private readonly System.Windows.Forms.Timer _t = new() { Interval = 16 };
        private readonly long _start = Environment.TickCount64;
        private const int DurationMs = 650;

        public Ripple(Point center, bool right)
        {
            _center = center; _right = right;
            FormBorderStyle = FormBorderStyle.None; ShowInTaskbar = false; StartPosition = FormStartPosition.Manual;
            _size = (int)Math.Round(70 * DeviceDpi / 96.0);
            Bounds = new Rectangle(center.X - _size / 2, center.Y - _size / 2, _size, _size);
            _t.Tick += (_, _) => Draw();
        }

        protected override bool ShowWithoutActivation => true;
        protected override CreateParams CreateParams
        {
            get { var cp = base.CreateParams; cp.ExStyle |= 0x80000 | 0x80 | 0x8 | 0x08000000 | 0x20 /*TRANSPARENT: o mouse passa*/; return cp; }
        }

        public void Start() { Show(); Draw(); _t.Start(); }

        private void Draw()
        {
            double p = Math.Min(1, (Environment.TickCount64 - _start) / (double)DurationMs);
            if (p >= 1) { _t.Stop(); Close(); Dispose(); return; }
            var color = _right ? Color.FromArgb(240, 180, 40) : Color.FromArgb(255, 214, 10);
            using var bmp = new Bitmap(_size, _size, PixelFormat.Format32bppArgb);
            using (var g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                float r = (float)(_size * (0.18 + 0.30 * p));
                int a = (int)(255 * (1 - p * p));
                using (var fill = new SolidBrush(Color.FromArgb(a * 2 / 5, color))) g.FillEllipse(fill, _size / 2f - r, _size / 2f - r, 2 * r, 2 * r);
                using var pen = new Pen(Color.FromArgb(a, color), 3f * _size / 70f);
                g.DrawEllipse(pen, _size / 2f - r, _size / 2f - r, 2 * r, 2 * r);
            }
            Layered.Apply(Handle, Location, bmp);
        }

        protected override void Dispose(bool disposing) { if (disposing) _t.Dispose(); base.Dispose(disposing); }
    }
}

/// <summary>
/// Desenhar na tela durante a gravação (aparece no vídeo). Ctrl+Alt+D liga/desliga;
/// botão direito ou Esc sai; Ctrl+Z desfaz; teclas 1–4 trocam a cor.
/// </summary>
internal sealed class AnnotationOverlay : Form
{
    private readonly List<(Color Color, List<Point> Pts)> _strokes = new();
    private readonly System.Windows.Forms.Timer _redraw = new() { Interval = 16 };
    private bool _dirty, _drawing;
    private Color _color = Color.FromArgb(239, 68, 68);
    private static readonly Color[] Colors = { Color.FromArgb(239, 68, 68), Color.FromArgb(255, 214, 10), Color.FromArgb(34, 197, 94), Color.FromArgb(59, 130, 246) };

    public AnnotationOverlay(Screen screen)
    {
        FormBorderStyle = FormBorderStyle.None; ShowInTaskbar = false; StartPosition = FormStartPosition.Manual;
        Bounds = screen.Bounds;
        TopMost = true; KeyPreview = true;
        Cursor = Cursors.Cross;
        _redraw.Tick += (_, _) => { if (_dirty) { _dirty = false; Render(); } };
    }

    protected override CreateParams CreateParams
    {
        get { var cp = base.CreateParams; cp.ExStyle |= 0x80000 | 0x80 | 0x8; return cp; }
    }

    protected override void OnShown(EventArgs e) { base.OnShown(e); Render(); _redraw.Start(); Activate(); }

    private void Render()
    {
        using var bmp = new Bitmap(Width, Height, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(bmp))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            // Fundo quase invisível (alfa 1): recebe o mouse, mas não aparece.
            g.Clear(Color.FromArgb(1, 0, 0, 0));
            float w = 5f * DeviceDpi / 96f;
            foreach (var (c, pts) in _strokes)
            {
                if (pts.Count < 2) { if (pts.Count == 1) using (var b = new SolidBrush(c)) g.FillEllipse(b, pts[0].X - w / 2, pts[0].Y - w / 2, w, w); continue; }
                using var pen = new Pen(c, w) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round };
                g.DrawLines(pen, pts.ToArray());
            }
            // Borda fina indicando o modo desenho.
            using var border = new Pen(Color.FromArgb(160, _color), 4);
            g.DrawRectangle(border, 2, 2, Width - 4, Height - 4);
        }
        Layered.Apply(Handle, Location, bmp);
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        if (e.Button == MouseButtons.Right) { Close(); return; }
        _drawing = true; _strokes.Add((_color, new List<Point> { e.Location })); _dirty = true;
    }
    protected override void OnMouseMove(MouseEventArgs e) { if (_drawing) { _strokes[^1].Pts.Add(e.Location); _dirty = true; } }
    protected override void OnMouseUp(MouseEventArgs e) { _drawing = false; }

    protected override bool ProcessCmdKey(ref Message msg, Keys key)
    {
        if (key == Keys.Escape) { Close(); return true; }
        if (key == (Keys.Control | Keys.Z)) { if (_strokes.Count > 0) _strokes.RemoveAt(_strokes.Count - 1); _dirty = true; return true; }
        if (key is >= Keys.D1 and <= Keys.D4) { _color = Colors[key - Keys.D1]; _dirty = true; return true; }
        if (key == Keys.C) { _strokes.Clear(); _dirty = true; return true; }
        return base.ProcessCmdKey(ref msg, key);
    }

    protected override void Dispose(bool disposing) { if (disposing) _redraw.Dispose(); base.Dispose(disposing); }
}
