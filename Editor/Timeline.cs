using GravadorTela.UI;

namespace GravadorTela.Editor;

/// <summary>
/// Linha do tempo: miniaturas, trechos removidos (riscados em vermelho), seleção (azul) e agulha de reprodução.
/// Clique/arraste em cima = mover a agulha. Arraste na faixa de baixo = selecionar trecho.
/// As bordas da seleção podem ser arrastadas.
/// </summary>
internal sealed class Timeline : SmoothControl
{
    public CutModel? Model { get; set; }
    public List<Image> Thumbs { get; set; } = new();
    public TimeSpan Position { get => _pos; set { _pos = value; Invalidate(); } }
    public TimeSpan? SelStart { get; set; }
    public TimeSpan? SelEnd { get; set; }
    public event Action<TimeSpan>? Seek;
    public event Action? SelectionChanged;

    private TimeSpan _pos;
    private enum Drag { None, Head, NewSel, SelA, SelB }
    private Drag _drag;
    private TimeSpan _dragAnchor;

    private const int Pad = 14;
    private int TrackTop => 26;
    private int TrackH => Height - TrackTop - 34;
    private int SelLaneTop => TrackTop + TrackH + 6;
    private TimeSpan Dur => Model?.Duration ?? TimeSpan.Zero;

    public Timeline() { Height = 150; Cursor = Cursors.Hand; }

    private float X(TimeSpan t) => Pad + (float)(Dur.Ticks == 0 ? 0 : (Width - 2.0 * Pad) * t.Ticks / Dur.Ticks);
    private TimeSpan T(int x)
    {
        if (Dur.Ticks == 0) return TimeSpan.Zero;
        double f = Math.Clamp((x - Pad) / (Width - 2.0 * Pad), 0, 1);
        return TimeSpan.FromTicks((long)(Dur.Ticks * f));
    }

    public bool HasSelection => SelStart.HasValue && SelEnd.HasValue && SelEnd > SelStart;

    protected override void OnMouseDown(MouseEventArgs e)
    {
        if (Model == null || !Enabled) return;
        var t = T(e.X);
        if (HasSelection && Math.Abs(e.X - X(SelStart!.Value)) < 8) _drag = Drag.SelA;
        else if (HasSelection && Math.Abs(e.X - X(SelEnd!.Value)) < 8) _drag = Drag.SelB;
        else if (e.Y >= SelLaneTop - 4) { _drag = Drag.NewSel; _dragAnchor = t; SelStart = t; SelEnd = t; }
        else { _drag = Drag.Head; Seek?.Invoke(t); }
        Invalidate();
        base.OnMouseDown(e);
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        if (Model != null)
        {
            bool edge = HasSelection && (Math.Abs(e.X - X(SelStart!.Value)) < 8 || Math.Abs(e.X - X(SelEnd!.Value)) < 8);
            Cursor = edge || _drag is Drag.SelA or Drag.SelB ? Cursors.SizeWE : e.Y >= SelLaneTop - 4 ? Cursors.IBeam : Cursors.Hand;
            var t = T(e.X);
            switch (_drag)
            {
                case Drag.Head: Seek?.Invoke(t); break;
                case Drag.NewSel:
                    SelStart = t < _dragAnchor ? t : _dragAnchor; SelEnd = t < _dragAnchor ? _dragAnchor : t;
                    SelectionChanged?.Invoke(); Invalidate(); break;
                case Drag.SelA: SelStart = t < SelEnd ? t : SelEnd; SelectionChanged?.Invoke(); Invalidate(); break;
                case Drag.SelB: SelEnd = t > SelStart ? t : SelStart; SelectionChanged?.Invoke(); Invalidate(); break;
            }
        }
        base.OnMouseMove(e);
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        if (_drag == Drag.NewSel && SelEnd - SelStart < TimeSpan.FromMilliseconds(100)) { SelStart = SelEnd = null; SelectionChanged?.Invoke(); }
        _drag = Drag.None; Invalidate();
        base.OnMouseUp(e);
    }

    public static string Fmt(TimeSpan t) => t.TotalHours >= 1 ? t.ToString(@"h\:mm\:ss") : t.ToString(@"mm\:ss\.f");

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics; Theme.Hq(g);
        var track = new RectangleF(Pad, TrackTop, Width - 2 * Pad, TrackH);
        using (var p = Theme.Round(track, 8)) using (var b = new SolidBrush(Theme.Bg)) g.FillPath(b, p);
        if (Model == null || Dur.Ticks == 0)
        {
            TextRenderer.DrawText(g, "Abra um vídeo para editar", Font, Rectangle.Round(track), Theme.Muted, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
            return;
        }

        // Miniaturas
        using (var clip = Theme.Round(track, 8))
        {
            g.SetClip(clip);
            if (Thumbs.Count > 0)
            {
                float tw = track.Width / Thumbs.Count;
                for (int i = 0; i < Thumbs.Count; i++)
                {
                    var img = Thumbs[i];
                    float ih = track.Height, iw = ih * img.Width / img.Height;
                    var cell = new RectangleF(track.X + i * tw, track.Y, tw, ih);
                    g.SetClip(cell, System.Drawing.Drawing2D.CombineMode.Intersect);
                    g.DrawImage(img, cell.X + (tw - iw) / 2, cell.Y, iw, ih);
                    g.SetClip(clip);
                }
            }
            // Trechos removidos
            var removed = new List<(TimeSpan, TimeSpan)>();
            var cur = TimeSpan.Zero;
            foreach (var r in Model.Kept) { if (r.Start > cur) removed.Add((cur, r.Start)); cur = r.End; }
            if (cur < Dur) removed.Add((cur, Dur));
            using var rb = new System.Drawing.Drawing2D.HatchBrush(System.Drawing.Drawing2D.HatchStyle.WideUpwardDiagonal, Color.FromArgb(170, Theme.Red), Color.FromArgb(200, 20, 10, 12));
            foreach (var (a, b) in removed) g.FillRectangle(rb, X(a), track.Y, X(b) - X(a), track.Height);
            g.ResetClip();
        }

        // Seleção
        if (HasSelection)
        {
            float a = X(SelStart!.Value), b = X(SelEnd!.Value);
            using (var sb = new SolidBrush(Color.FromArgb(60, Theme.Accent))) g.FillRectangle(sb, a, track.Y, b - a, track.Height);
            using (var lane = Theme.Round(new RectangleF(a, SelLaneTop, Math.Max(2, b - a), 10), 5)) using (var lb = new SolidBrush(Theme.Accent)) g.FillPath(lb, lane);
            using var pen = new Pen(Theme.Accent, 2);
            g.DrawLine(pen, a, track.Y - 2, a, SelLaneTop + 10);
            g.DrawLine(pen, b, track.Y - 2, b, SelLaneTop + 10);
            using (var hb = new SolidBrush(Theme.Accent)) { g.FillRectangle(hb, a - 4, track.Y + track.Height / 2 - 10, 8, 20); g.FillRectangle(hb, b - 4, track.Y + track.Height / 2 - 10, 8, 20); }
            using var sf = Theme.F(8.5f, FontStyle.Bold);
            TextRenderer.DrawText(g, $"{Fmt(SelEnd.Value - SelStart.Value)} selecionado", sf, new Point((int)Math.Min(a, Width - 160), SelLaneTop + 12), Theme.Accent);
        }
        else
        {
            using var sf = Theme.F(8.5f);
            TextRenderer.DrawText(g, "Arraste aqui embaixo para selecionar um trecho  ·  I = início, O = fim", sf, new Point(Pad, SelLaneTop + 4), Theme.Muted);
        }

        // Régua
        using (var rf = Theme.F(8f))
        {
            int marks = Math.Max(2, Width / 110);
            for (int i = 0; i <= marks; i++)
            {
                var t = TimeSpan.FromTicks(Dur.Ticks * i / marks);
                float x = X(t);
                using var mp = new Pen(Theme.Border); g.DrawLine(mp, x, TrackTop - 6, x, TrackTop - 2);
                var s = Fmt(t); var sz = TextRenderer.MeasureText(s, rf);
                TextRenderer.DrawText(g, s, rf, new Point((int)Math.Clamp(x - sz.Width / 2f, 0, Width - sz.Width), 4), Theme.Muted);
            }
        }

        // Agulha
        float hx = X(_pos);
        using (var hp = new Pen(Color.White, 2)) g.DrawLine(hp, hx, TrackTop - 4, hx, TrackTop + TrackH + 2);
        using (var hb = new SolidBrush(Color.White)) g.FillPolygon(hb, new[] { new PointF(hx - 6, TrackTop - 10), new PointF(hx + 6, TrackTop - 10), new PointF(hx, TrackTop - 2) });
    }
}
