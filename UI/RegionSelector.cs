namespace GravadorTela.UI;

/// <summary>
/// Tela escurecida para desenhar com o mouse o retângulo que será gravado.
/// Devolve o retângulo em pixels relativos ao canto da tela (ou null se cancelar com Esc).
/// Não aparece nas gravações.
/// </summary>
internal sealed class RegionSelector : Form
{
    private static readonly Color Key = Color.FromArgb(1, 2, 3);
    private readonly Screen _screen;
    private Point _start;
    private Rectangle _sel;
    private bool _dragging;
    private Rectangle? _result;

    private RegionSelector(Screen screen, Rectangle? initial)
    {
        _screen = screen;
        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.Manual;
        Bounds = screen.Bounds;
        TopMost = true;
        ShowInTaskbar = false;
        BackColor = Color.Black;
        Opacity = 0.55;
        TransparencyKey = Key; // a área escolhida fica "vazada" e mostra a tela de verdade
        DoubleBuffered = true;
        Cursor = Cursors.Cross;
        KeyPreview = true;
        if (initial is { } r) _sel = r;
    }

    public static Rectangle? Pick(Screen screen, Rectangle? initial)
    {
        using var f = new RegionSelector(screen, initial);
        f.ShowDialog();
        return f._result;
    }

    protected override void OnHandleCreated(EventArgs e) { base.OnHandleCreated(e); Native.HideFromCapture(Handle); }
    protected override void OnShown(EventArgs e) { base.OnShown(e); Activate(); }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (e.KeyCode == Keys.Escape) Close();
        else if (e.KeyCode == Keys.Enter && _sel.Width >= 32 && _sel.Height >= 32) { _result = _sel; Close(); }
        base.OnKeyDown(e);
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        if (e.Button == MouseButtons.Right) { Close(); return; }
        _dragging = true; _start = e.Location; _sel = new Rectangle(e.Location, Size.Empty); Invalidate();
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        if (!_dragging) return;
        _sel = Rectangle.FromLTRB(Math.Min(_start.X, e.X), Math.Min(_start.Y, e.Y), Math.Max(_start.X, e.X), Math.Max(_start.Y, e.Y));
        Invalidate();
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        if (!_dragging) return;
        _dragging = false;
        if (_sel.Width >= 32 && _sel.Height >= 32)
        {
            // Dimensões pares (exigência do codificador de vídeo).
            _result = new Rectangle(_sel.X, _sel.Y, _sel.Width & ~1, _sel.Height & ~1);
            Close();
        }
        else Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        using var f = Theme.F(13f, FontStyle.Bold);
        string msg = "Arraste para escolher a área que será gravada  ·  Esc cancela";
        var sz = TextRenderer.MeasureText(msg, f);
        var box = new Rectangle((Width - sz.Width) / 2 - 16, 40, sz.Width + 32, sz.Height + 16);
        using (var b = new SolidBrush(Color.FromArgb(40, 44, 56))) g.FillRectangle(b, box);
        TextRenderer.DrawText(g, msg, f, box, Color.White, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
        if (_sel.Width > 0 && _sel.Height > 0)
        {
            using (var k = new SolidBrush(Key)) g.FillRectangle(k, _sel);
            using var pen = new Pen(Color.White, 2) { DashStyle = System.Drawing.Drawing2D.DashStyle.Dash };
            g.DrawRectangle(pen, Rectangle.Inflate(_sel, 1, 1));
            string dim = $"{_sel.Width & ~1} × {_sel.Height & ~1}";
            using var df = Theme.F(10f, FontStyle.Bold);
            var ds = TextRenderer.MeasureText(dim, df);
            var dr = new Rectangle(_sel.X, Math.Max(0, _sel.Y - ds.Height - 8), ds.Width + 12, ds.Height + 4);
            using (var b = new SolidBrush(Theme.Accent)) g.FillRectangle(b, dr);
            TextRenderer.DrawText(g, dim, df, dr, Color.White, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
        }
    }
}
