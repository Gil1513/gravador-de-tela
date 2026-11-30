using System.Runtime.InteropServices;

namespace GravadorTela.UI;

/// <summary>Contagem regressiva 3-2-1 no centro da tela escolhida. Não aparece na gravação. Esc cancela.</summary>
internal sealed class CountdownOverlay : Form
{
    private int _n;
    private float _anim;
    private readonly System.Windows.Forms.Timer _t = new() { Interval = 16 };
    private DateTime _tickStart;
    public bool Cancelled { get; private set; }

    public CountdownOverlay(Screen screen)
    {
        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.Manual;
        ShowInTaskbar = false; TopMost = true;
        BackColor = Color.FromArgb(1, 2, 3); TransparencyKey = BackColor;
        int size = (int)(260 * DeviceDpi / 96.0);
        Bounds = new Rectangle(screen.Bounds.X + (screen.Bounds.Width - size) / 2, screen.Bounds.Y + (screen.Bounds.Height - size) / 2, size, size);
        DoubleBuffered = true; KeyPreview = true;
        KeyDown += (_, e) => { if (e.KeyCode == Keys.Escape) Cancel(); };
        Click += (_, _) => Cancel();
        _t.Tick += (_, _) => { _anim = (float)Math.Min(1, (DateTime.Now - _tickStart).TotalMilliseconds / 1000); Invalidate(); };
    }

    [DllImport("user32.dll")] private static extern bool RegisterHotKey(IntPtr h, int id, uint mods, uint vk);
    [DllImport("user32.dll")] private static extern bool UnregisterHotKey(IntPtr h, int id);
    private const int EscId = 0x4720;

    // Não ativa a janela: o programa em tela cheia continua em primeiro plano (sem barra de tarefas).
    protected override bool ShowWithoutActivation => true;
    protected override CreateParams CreateParams
    {
        get { var cp = base.CreateParams; cp.ExStyle |= 0x80 | 0x8 | 0x08000000; return cp; }
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        Native.HideFromCapture(Handle);
        RegisterHotKey(Handle, EscId, 0x4000 /*NOREPEAT*/, 0x1B); // Esc funciona sem precisar do foco
    }

    protected override void OnHandleDestroyed(EventArgs e) { UnregisterHotKey(Handle, EscId); base.OnHandleDestroyed(e); }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == 0x0312 && (int)m.WParam == EscId) { Cancel(); return; }
        base.WndProc(ref m);
    }

    public void Cancel() { Cancelled = true; Close(); }

    /// <summary>Mostra 3, 2, 1. Retorna false se cancelado.</summary>
    public async Task<bool> RunAsync(int seconds = 3)
    {
        Show();
        _t.Start();
        for (_n = seconds; _n > 0; _n--)
        {
            _tickStart = DateTime.Now; _anim = 0; Invalidate();
            await Task.Delay(1000);
            if (Cancelled) return false;
        }
        _t.Stop();
        Close();
        return !Cancelled;
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics; Theme.Hq(g);
        float s = Width - 8;
        using (var b = new SolidBrush(Color.FromArgb(235, 20, 23, 30))) g.FillEllipse(b, 4, 4, s, s);
        using (var track = new Pen(Theme.Border, 10)) g.DrawEllipse(track, 18, 18, s - 28, s - 28);
        using (var arc = new Pen(Theme.Red, 10) { StartCap = System.Drawing.Drawing2D.LineCap.Round, EndCap = System.Drawing.Drawing2D.LineCap.Round })
            g.DrawArc(arc, 18, 18, s - 28, s - 28, -90, 360 * (1 - _anim));
        using var f = new Font(Theme.FontName, s * 0.30f, FontStyle.Bold, GraphicsUnit.Pixel);
        TextRenderer.DrawText(g, _n.ToString(), f, new Rectangle(0, -(int)(s * 0.04), Width, Height), Color.White, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
        using var sf = new Font(Theme.FontName, s * 0.055f, GraphicsUnit.Pixel);
        TextRenderer.DrawText(g, "Esc para cancelar", sf, new Rectangle(0, (int)(s * 0.66), Width, (int)(s * 0.12)), Theme.Muted, TextFormatFlags.HorizontalCenter);
    }
}
