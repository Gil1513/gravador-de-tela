using System.Diagnostics;
using GravadorTela.UI;

namespace GravadorTela.Editor;

/// <summary>Página "Editor": por enquanto, cortar trechos do vídeo e exportar.</summary>
internal sealed class EditorPage : UserControl
{
    private readonly Card _top = new();
    private readonly ModernButton _open = new() { Text = "Abrir vídeo", Icon = "📂" };
    private readonly ModernButton _join = new() { Text = "Juntar vídeos", Icon = "＋", Kind = ButtonKind.Ghost };
    private readonly ModernButton _text = new() { Text = "Texto", Icon = "T", Enabled = false };
    private readonly Txt _fileLbl = new("Nenhum vídeo aberto", 9f, true) { AutoSize = false, AutoEllipsis = true };
    private readonly ModernButton _export = new() { Text = "Exportar", Icon = "⬇", Kind = ButtonKind.Primary, Enabled = false };
    private readonly ModernButton _subs = new() { Text = "Legendas", Icon = "CC", Kind = ButtonKind.Ghost, Enabled = false };
    private readonly ModernButton _gif = new() { Text = "GIF", Icon = "🎞", Kind = ButtonKind.Ghost, Enabled = false };

    private readonly PictureBox _view = new() { BackColor = Color.Black, SizeMode = PictureBoxSizeMode.Zoom };
    private readonly Card _bottom = new() { Padding = new Padding(10) };
    private readonly ModernButton _play = new() { Text = "▶", Kind = ButtonKind.Primary, Enabled = false, Font = Theme.F(12f) };
    private readonly Txt _timeLbl = new("00:00.0 / 00:00.0", 10f, false, FontStyle.Bold);
    private readonly Txt _finalLbl = new("", 9f, true);
    private readonly Timeline _timeline = new();
    private readonly ModernButton _markIn = new() { Text = "Início  [I]", Enabled = false };
    private readonly ModernButton _markOut = new() { Text = "Fim  [O]", Enabled = false };
    private readonly ModernButton _cut = new() { Text = "Remover seleção", Icon = "✂", Kind = ButtonKind.Danger, Enabled = false };
    private readonly ModernButton _keep = new() { Text = "Manter só a seleção", Enabled = false };
    private readonly ModernButton _undo = new() { Text = "Desfazer", Icon = "↶", Kind = ButtonKind.Ghost, Enabled = false };
    private readonly ModernButton _reset = new() { Text = "Restaurar tudo", Kind = ButtonKind.Ghost, Enabled = false };

    private readonly CutModel _model = new();
    private readonly VideoPreview _preview = new();
    private readonly System.Windows.Forms.Timer _tick = new() { Interval = 30 };
    private string? _file;
    private bool _exporting;
    private string? _shownText;

    public EditorPage()
    {
        BackColor = Theme.Bg;
        DoubleBuffered = true;
        _top.Controls.AddRange(new Control[] { _open, _join, _fileLbl, _subs, _gif, _export });
        _subs.Click += async (_, _) => await SubtitlesClickAsync();
        var tips = new ToolTip();
        tips.SetToolTip(_subs, "Gera legendas automáticas (arquivo .srt) e, se quiser, coloca no vídeo");
        tips.SetToolTip(_join, "Escolha vários vídeos: eles viram um só, na ordem escolhida");
        tips.SetToolTip(_text, "Coloca um texto sobre o vídeo no trecho selecionado [T]");
        _join.Click += async (_, _) => await JoinAsync();
        _text.Click += (_, _) => AddText();
        _view.Paint += (_, e) => PaintTextPreview(e.Graphics);
        new ToolTip().SetToolTip(_gif, "Exportar como GIF animado (sem som), para mandar rápido");
        _bottom.Controls.AddRange(new Control[] { _play, _timeLbl, _finalLbl, _timeline, _markIn, _markOut, _cut, _keep, _text, _undo, _reset });
        Controls.AddRange(new Control[] { _top, _view, _bottom });
        _top.Padding = new Padding(16);

        _timeline.Model = null;
        _open.Click += async (_, _) =>
        {
            using var dlg = new OpenFileDialog { Filter = "Vídeos|*.mp4;*.mov;*.mkv;*.wmv;*.avi|Todos|*.*", InitialDirectory = AppSettings.Current.Folder };
            if (dlg.ShowDialog(this) == DialogResult.OK) await OpenAsync(dlg.FileName);
        };
        _export.Click += async (_, _) => await ExportAsync();
        _gif.Click += async (_, _) => await ExportGifAsync();
        _play.Click += (_, _) => TogglePlay();
        _markIn.Click += (_, _) => MarkIn();
        _markOut.Click += (_, _) => MarkOut();
        _cut.Click += (_, _) => { if (_timeline.HasSelection) { _model.Remove(_timeline.SelStart!.Value, _timeline.SelEnd!.Value); ClearSel(); } };
        _keep.Click += (_, _) => { if (_timeline.HasSelection) { _model.KeepOnly(_timeline.SelStart!.Value, _timeline.SelEnd!.Value); ClearSel(); } };
        _undo.Click += (_, _) => _model.Undo();
        _reset.Click += (_, _) => _model.RestoreAll();
        _model.Changed += () => { UpdateButtons(); _timeline.Invalidate(); };
        _timeline.Seek += t => { _preview.Position = t; _timeline.Position = t; UpdateTime(); };
        _timeline.SelectionChanged += UpdateButtons;

        _preview.FrameReady += bmp =>
        {
            if (IsDisposed) { bmp.Dispose(); return; }
            BeginInvoke(() => { var old = _view.Image; _view.Image = bmp; old?.Dispose(); });
        };
        _preview.Ended += () => BeginInvoke(() => _play.Text = "▶");

        // Durante a reprodução, pula os trechos removidos — a prévia já mostra o resultado final.
        _tick.Tick += (_, _) =>
        {
            if (_file == null) return;
            var p = _preview.Position;
            if (_preview.IsPlaying)
            {
                if (_model.IsRemoved(p))
                {
                    var next = _model.NextKept(p);
                    if (next == null) { _preview.Pause(); _play.Text = "▶"; }
                    else _preview.Position = next.Value;
                }
            }
            _timeline.Position = p;
            UpdateTime();
            var cur = _model.TextAt(p)?.Text;
            if (cur != _shownText) { _shownText = cur; _view.Invalidate(); }
        };
        _tick.Start();
    }

    private int D(int v) => (int)Math.Round(v * DeviceDpi / 96.0);

    protected override void OnLayout(LayoutEventArgs e)
    {
        base.OnLayout(e);
        int pad = D(20), gap = D(12), w = Width - 2 * pad;
        _top.SetBounds(pad, pad, w, D(72));
        _open.SetBounds(D(16), D(18), D(140), D(36));
        _export.SetBounds(w - D(16) - D(140), D(18), D(140), D(36));
        _gif.SetBounds(w - D(16) - D(140) - D(8) - D(90), D(18), D(90), D(36));
        _join.SetBounds(D(164), D(18), D(150), D(36));
        _subs.SetBounds(w - D(16) - D(140) - D(8) - D(90) - D(8) - D(120), D(18), D(120), D(36));
        _fileLbl.SetBounds(D(326), D(27), w - D(726), D(22));

        int bottomH = D(250);
        int vy = pad + D(72) + gap;
        _view.SetBounds(pad, vy, w, Height - vy - bottomH - gap - pad);
        _bottom.SetBounds(pad, Height - bottomH - pad, w, bottomH);
        int iw = w - D(24);
        _play.SetBounds(D(12), D(12), D(48), D(36));
        _timeLbl.Location = new Point(D(70), D(19));
        _finalLbl.Location = new Point(D(250), D(21));
        _timeline.SetBounds(D(6), D(54), w - D(12), D(130));
        int by = D(196), bx = D(12);
        foreach (var (b, bw) in new (Control, int)[] { (_markIn, 100), (_markOut, 90), (_cut, 160), (_keep, 170), (_text, 90) })
        { b.SetBounds(bx, by, D(bw), D(36)); bx += D(bw) + D(8); }
        _reset.SetBounds(iw + D(12) - D(130), by, D(130), D(36));
        _undo.SetBounds(iw + D(12) - D(130) - D(8) - D(110), by, D(110), D(36));
    }

    public async Task OpenAsync(string path)
    {
        try
        {
            _fileLbl.Text = "Abrindo…";
            _preview.Pause();
            await _preview.OpenAsync(path);
            _file = path;
            if (_segsFile != path) { _segs = null; _segsFile = null; }
            _model.Reset(_preview.Duration);
            _timeline.Model = _model;
            ClearSel();
            _fileLbl.Text = $"{Path.GetFileName(path)}   ·   {_preview.VideoSize.Width}×{_preview.VideoSize.Height}   ·   {Timeline.Fmt(_preview.Duration)}";
            _fileLbl.ForeColor = Theme.Text;
            _play.Text = "▶";
            UpdateButtons();
            _timeline.Thumbs = new();
            _timeline.Invalidate();
            try
            {
                var thumbs = await CutModel.ThumbnailsAsync(path, _preview.Duration, 14, D(80));
                if (_file == path) { _timeline.Thumbs = thumbs; _timeline.Invalidate(); }
            }
            catch { /* miniaturas são opcionais */ }
        }
        catch (Exception ex)
        {
            _fileLbl.Text = "Não foi possível abrir: " + ex.Message;
            _fileLbl.ForeColor = Theme.Red;
        }
    }

    private void TogglePlay()
    {
        if (_file == null) return;
        if (_preview.IsPlaying) { _preview.Pause(); _play.Text = "▶"; }
        else
        {
            var next = _model.NextKept(_preview.Position) ?? _model.NextKept(TimeSpan.Zero);
            if (next != null) _preview.Position = next.Value;
            _preview.Play(); _play.Text = "❚❚";
        }
    }

    private void MarkIn()
    {
        if (_file == null) return;
        var p = _preview.Position;
        _timeline.SelStart = p;
        if (_timeline.SelEnd == null || _timeline.SelEnd <= p) _timeline.SelEnd = _model.Duration;
        UpdateButtons(); _timeline.Invalidate();
    }

    private void MarkOut()
    {
        if (_file == null) return;
        var p = _preview.Position;
        _timeline.SelEnd = p;
        if (_timeline.SelStart == null || _timeline.SelStart >= p) _timeline.SelStart = TimeSpan.Zero;
        UpdateButtons(); _timeline.Invalidate();
    }

    private void ClearSel() { _timeline.SelStart = _timeline.SelEnd = null; UpdateButtons(); _timeline.Invalidate(); }

    private void UpdateButtons()
    {
        bool open = _file != null && !_exporting;
        bool sel = open && _timeline.HasSelection;
        _play.Enabled = _markIn.Enabled = _markOut.Enabled = open;
        _cut.Enabled = _keep.Enabled = _text.Enabled = sel;
        _join.Enabled = !_exporting;
        _undo.Enabled = open && _model.CanUndo;
        _reset.Enabled = open && _model.Kept.Count != 1 || (open && _model.Kept.Count == 1 && _model.Kept[0].Length != _model.Duration);
        _export.Enabled = _gif.Enabled = open && _model.Kept.Count > 0;
        _subs.Enabled = open;
        _open.Enabled = !_exporting;
        if (_file != null) _finalLbl.Text = $"Duração final: {Timeline.Fmt(_model.FinalLength)}" + (_model.Kept.Count > 1 ? $"  ·  {_model.Kept.Count} trechos" : "") + (_model.Texts.Count > 0 ? $"  ·  {_model.Texts.Count} texto(s)" : "");
        _view.Invalidate();
    }

    private void UpdateTime()
    {
        if (_file == null) return;
        _timeLbl.Text = $"{Timeline.Fmt(_preview.Position)} / {Timeline.Fmt(_model.Duration)}";
    }

    /// <summary>Atalhos: Espaço, I, O, Delete, Ctrl+Z, ←/→.</summary>
    public bool HandleKey(Keys key)
    {
        if (_file == null || _exporting) return false;
        switch (key)
        {
            case Keys.Space: TogglePlay(); return true;
            case Keys.I: MarkIn(); return true;
            case Keys.O: MarkOut(); return true;
            case Keys.T: AddText(); return true;
            case Keys.Delete: case Keys.Back: if (_timeline.HasSelection) { _model.Remove(_timeline.SelStart!.Value, _timeline.SelEnd!.Value); ClearSel(); } return true;
            case Keys.Control | Keys.Z: _model.Undo(); return true;
            case Keys.Left: _preview.Position = _preview.Position - TimeSpan.FromSeconds(1) < TimeSpan.Zero ? TimeSpan.Zero : _preview.Position - TimeSpan.FromSeconds(1); return true;
            case Keys.Right: _preview.Position = _preview.Position + TimeSpan.FromSeconds(1) > _model.Duration ? _model.Duration : _preview.Position + TimeSpan.FromSeconds(1); return true;
            case Keys.Escape: ClearSel(); return true;
        }
        return false;
    }

    private async Task ExportAsync()
    {
        if (_file == null) return;
        var dest = AppSettings.ResolveDestination(FindForm(), Path.GetFileNameWithoutExtension(_file) + " (editado).mp4", "Salvar vídeo editado");
        if (dest == null) return;
        _exporting = true; _preview.Pause(); _play.Text = "▶"; UpdateButtons();
        var progress = new Progress<double>(p => _export.Text = $"{p:0}%");
        try
        {
            await _model.ExportAsync(_file, dest, progress);
            _export.Text = "Exportar";
            if (_segs != null && _segsFile == _file)
                File.WriteAllText(Path.ChangeExtension(dest, ".srt"), Subtitles.ToSrt(FinalSegments()), new System.Text.UTF8Encoding(true));
            if (MessageBox.Show(this, "Vídeo exportado!\n\nAbrir a pasta?", "Exportar", MessageBoxButtons.YesNo) == DialogResult.Yes)
                Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{dest}\"") { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            _export.Text = "Exportar";
            MessageBox.Show(this, "Erro ao exportar: " + ex.Message, "Exportar");
        }
        finally { _exporting = false; UpdateButtons(); }
    }

    /// <summary>Texto no trecho selecionado (aparece igual na prévia e no vídeo exportado).</summary>
    private void AddText()
    {
        if (_file == null || !_timeline.HasSelection) return;
        var text = TextPrompt.Ask(FindForm(), "Texto no vídeo", "Escreva o texto que aparece no trecho selecionado:");
        if (string.IsNullOrWhiteSpace(text)) return;
        _model.AddText(_timeline.SelStart!.Value, _timeline.SelEnd!.Value, text);
        ClearSel();
    }

    private void PaintTextPreview(Graphics g)
    {
        if (_file == null || _shownText == null || _view.Image == null) return;
        // Área real da imagem dentro da caixa (modo Zoom).
        var vs = _view.Image.Size;
        double k = Math.Min(_view.Width / (double)vs.Width, _view.Height / (double)vs.Height);
        int w = (int)(vs.Width * k), h = (int)(vs.Height * k);
        Editor.TextImage.Draw(g, _shownText, new Rectangle((_view.Width - w) / 2, (_view.Height - h) / 2, w, h));
    }

    private async Task JoinAsync()
    {
        using var dlg = new OpenFileDialog { Filter = "Vídeos|*.mp4;*.mov;*.mkv;*.wmv;*.avi|Todos|*.*", Multiselect = true, InitialDirectory = AppSettings.Current.Folder, Title = "Escolha os vídeos para juntar (segure Ctrl para marcar vários)" };
        if (dlg.ShowDialog(this) != DialogResult.OK) return;
        var files = dlg.FileNames.OrderBy(f => f, StringComparer.CurrentCultureIgnoreCase).ToList();
        // Se já houver um vídeo aberto e ele não foi escolhido, ele vem primeiro.
        if (_file != null && !files.Contains(_file, StringComparer.OrdinalIgnoreCase)) files.Insert(0, _file);
        if (files.Count < 2) { MessageBox.Show(this, "Escolha pelo menos 2 vídeos (ou abra um e escolha outro).", "Juntar vídeos"); return; }
        var order = string.Join("\n", files.Select((f, i) => $"{i + 1}. {Path.GetFileName(f)}"));
        if (MessageBox.Show(this, $"Juntar nesta ordem?\n\n{order}", "Juntar vídeos", MessageBoxButtons.YesNo) != DialogResult.Yes) return;
        var dest = AppSettings.ResolveDestination(FindForm(), Path.GetFileNameWithoutExtension(files[0]) + " (juntado).mp4", "Salvar vídeo juntado");
        if (dest == null) return;
        _exporting = true; _preview.Pause(); _play.Text = "▶"; UpdateButtons();
        var progress = new Progress<double>(p => _join.Text = $"{p:0}%");
        try
        {
            await Editor.CutModel.JoinAsync(files, dest, progress);
            _join.Text = "Juntar vídeos";
            _exporting = false;
            await OpenAsync(dest); // abre o resultado para cortar/exportar
        }
        catch (Exception ex)
        {
            _join.Text = "Juntar vídeos";
            MessageBox.Show(this, "Erro ao juntar: " + ex.Message, "Juntar vídeos");
        }
        finally { _exporting = false; UpdateButtons(); }
    }

    private CancellationTokenSource? _subsCts;
    private List<Subtitles.Segment>? _segs;   // legendas do vídeo aberto (tempos do original)
    private string? _segsFile;

    /// <summary>Legendas ajustadas aos cortes atuais (mesmos tempos do vídeo exportado).</summary>
    private List<Subtitles.Segment> FinalSegments() =>
        _segs!.SelectMany(sg => _model.MapToFinal(sg.Start, sg.End).Select(m => new Subtitles.Segment(m.Start, m.End, sg.Text))).ToList();

    private void ExportSubtitles(string? suggestedBase = null)
    {
        if (_segs == null || _file == null) return;
        using var dlg = new SaveFileDialog
        {
            Title = "Exportar legenda",
            Filter = "Legenda SRT (mais usada)|*.srt|Legenda WebVTT (web, YouTube)|*.vtt|Transcrição (texto)|*.txt",
            FileName = (suggestedBase ?? Path.GetFileNameWithoutExtension(_file)) + ".srt",
            InitialDirectory = Path.GetDirectoryName(_file),
        };
        if (dlg.ShowDialog(this) != DialogResult.OK) return;
        File.WriteAllText(dlg.FileName, Subtitles.Format(FinalSegments(), Path.GetExtension(dlg.FileName)), new System.Text.UTF8Encoding(true));
        if (MessageBox.Show(this, "Legenda exportada!\n\nAbrir a pasta?", "Exportar legenda", MessageBoxButtons.YesNo) == DialogResult.Yes)
            Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{dlg.FileName}\"") { UseShellExecute = true });
    }

    private async Task SubtitlesClickAsync()
    {
        if (_subsCts != null) { _subsCts.Cancel(); return; }
        if (_segs != null && _segsFile == _file)
        {
            var menu = new ContextMenuStrip { Renderer = new DarkMenuRenderer(), ShowImageMargin = false, Font = Theme.F(9.5f) };
            var exp = new ToolStripMenuItem("Exportar legenda ou transcrição…  (.srt, .vtt, .txt)"); exp.Click += (_, _) => ExportSubtitles();
            var again = new ToolStripMenuItem("Gerar de novo"); again.Click += async (_, _) => await SubtitlesAsync();
            menu.Items.AddRange(new ToolStripItem[] { exp, again });
            menu.Closed += (_, _) => BeginInvoke(menu.Dispose);
            menu.Show(_subs, new Point(0, _subs.Height));
            return;
        }
        await SubtitlesAsync();
    }

    private async Task SubtitlesAsync()
    {
        if (_file == null) return;
        if (_subsCts != null) { _subsCts.Cancel(); return; } // clicar de novo cancela
        var opt = SubtitleDialog.Ask(FindForm(), _file);
        if (opt == null) return;
        var (q, lang, burn, savePath) = (opt.Quality, opt.Language, opt.Burn, opt.SavePath);
        string file = _file;
        _subsCts = new CancellationTokenSource();
        _exporting = true; _preview.Pause(); _play.Text = "▶"; UpdateButtons();
        _subs.Enabled = true;
        try
        {
            if (!Subtitles.HasModel(q))
            {
                if (MessageBox.Show(this, $"Para gerar legendas, o programa precisa baixar o modelo de reconhecimento de fala ({q.SizeMb} MB), só desta vez.\n\nO áudio dos seus vídeos NÃO é enviado para a internet: tudo roda no seu computador.\n\nBaixar agora?",
                        "Legendas", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
                await Subtitles.DownloadModelAsync(q, new Progress<double>(p => _subs.Text = $"Baixando {p:0}%"), _subsCts.Token);
            }
            _subs.Text = "Ouvindo…";
            var segs = await Task.Run(() => Subtitles.TranscribeAsync(file, q, lang, new Progress<double>(p => _subs.Text = $"Legendas {p:0}%"), _subsCts.Token));
            if (segs.Count == 0) { MessageBox.Show(this, "Não encontrei fala neste vídeo.", "Legendas"); return; }
            if (_file != file) return;
            _segs = segs; _segsFile = file;
            if (burn) _model.AddTexts(segs.Select(s => new TextItem(s.Start, s.End, s.Text)));
            if (savePath != null)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(savePath)!);
                // Arquivo com os tempos do vídeo original (o vídeo inteiro, como está no disco).
                File.WriteAllText(savePath, Subtitles.Format(segs, Path.GetExtension(savePath)), new System.Text.UTF8Encoding(true));
            }
            string msg = $"{segs.Count} trechos de fala reconhecidos."
                + (savePath != null ? $"\n\nSalvo em:\n{savePath}" : "")
                + (burn ? "\n\nAs legendas também foram colocadas no vídeo: aparecem na prévia e ao Exportar (Desfazer tira)." : "")
                + "\n\nPara salvar em outro formato ou lugar depois: Legendas → Exportar.";
            _exporting = false; UpdateButtons();
            if (savePath != null)
            {
                if (MessageBox.Show(this, msg + "\n\nAbrir a pasta?", "Legendas", MessageBoxButtons.YesNo) == DialogResult.Yes)
                    Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{savePath}\"") { UseShellExecute = true });
            }
            else MessageBox.Show(this, msg, "Legendas");
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { MessageBox.Show(this, "Erro nas legendas: " + ex.Message, "Legendas"); }
        finally
        {
            _subsCts?.Dispose(); _subsCts = null;
            _subs.Text = "Legendas";
            _exporting = false; UpdateButtons();
        }
    }

    private async Task ExportGifAsync()
    {
        if (_file == null) return;
        var len = _model.FinalLength;
        if (len > TimeSpan.FromSeconds(60) &&
            MessageBox.Show(this, $"O trecho tem {Timeline.Fmt(len)}. GIFs longos ficam pesados e demoram para gerar.\n\nDica: use \"Manter só a seleção\" para exportar só um pedaço.\n\nGerar mesmo assim?",
                "Exportar GIF", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
        var dest = AppSettings.ResolveDestination(FindForm(), Path.GetFileNameWithoutExtension(_file) + ".gif", "Salvar GIF");
        if (dest == null) return;
        if (!dest.EndsWith(".gif", StringComparison.OrdinalIgnoreCase)) dest = Path.ChangeExtension(dest, ".gif");
        // Curto = mais fluido; longo = menor e mais leve.
        int fps = len <= TimeSpan.FromSeconds(20) ? 10 : len <= TimeSpan.FromSeconds(60) ? 8 : 5;
        int width = len <= TimeSpan.FromSeconds(20) ? 640 : len <= TimeSpan.FromSeconds(60) ? 540 : 426;
        _exporting = true; _preview.Pause(); _play.Text = "▶"; UpdateButtons();
        var progress = new Progress<double>(p => _gif.Text = $"{p:0}%");
        try
        {
            await _model.ExportGifAsync(_file, dest, fps, width, progress);
            _gif.Text = "GIF";
            long kb = new FileInfo(dest).Length / 1024;
            if (MessageBox.Show(this, $"GIF criado! ({(kb > 1024 ? $"{kb / 1024.0:0.0} MB" : $"{kb} KB")})\n\nAbrir a pasta?", "Exportar GIF", MessageBoxButtons.YesNo) == DialogResult.Yes)
                Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{dest}\"") { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            _gif.Text = "GIF";
            MessageBox.Show(this, "Erro ao gerar o GIF: " + ex.Message, "Exportar GIF");
        }
        finally { _exporting = false; UpdateButtons(); }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) { _tick.Dispose(); _preview.Dispose(); }
        base.Dispose(disposing);
    }
}

/// <summary>Caixinha escura para digitar um texto.</summary>
internal sealed class TextPrompt : Form
{
    private readonly TextBox _box = new() { BorderStyle = BorderStyle.FixedSingle, BackColor = Theme.Bg, ForeColor = Theme.Text, Font = Theme.F(11f) };
    private TextPrompt(string title, string label)
    {
        Text = title; FormBorderStyle = FormBorderStyle.FixedDialog; MaximizeBox = MinimizeBox = false; ShowInTaskbar = false;
        StartPosition = FormStartPosition.CenterParent; BackColor = Theme.Card; ForeColor = Theme.Text; Font = Theme.F(9.5f);
        AutoScaleMode = AutoScaleMode.Dpi;
        var lbl = new Txt(label, 9.5f) { Location = new Point(16, 16) };
        _box.SetBounds(16, 44, 420, 30);
        var ok = new ModernButton { Text = "Adicionar", Kind = ButtonKind.Primary, Bounds = new Rectangle(326, 88, 110, 34) };
        var cancel = new ModernButton { Text = "Cancelar", Kind = ButtonKind.Ghost, Bounds = new Rectangle(206, 88, 110, 34) };
        ok.Click += (_, _) => { DialogResult = DialogResult.OK; Close(); };
        cancel.Click += (_, _) => { DialogResult = DialogResult.Cancel; Close(); };
        Controls.AddRange(new Control[] { lbl, _box, ok, cancel });
        ClientSize = new Size(452, 136);
        KeyPreview = true;
        KeyDown += (_, e) => { if (e.KeyCode == Keys.Enter) { DialogResult = DialogResult.OK; Close(); } else if (e.KeyCode == Keys.Escape) Close(); };
    }
    protected override void OnHandleCreated(EventArgs e) { base.OnHandleCreated(e); Native.HideFromCapture(Handle); }
    public static string? Ask(IWin32Window? owner, string title, string label)
    {
        using var f = new TextPrompt(title, label);
        return f.ShowDialog(owner) == DialogResult.OK ? f._box.Text : null;
    }
}

/// <summary>Opções de legenda/transcrição escolhidas pelo usuário.</summary>
internal sealed record SubOptions(Subtitles.Quality Quality, string Language, bool Burn, string? SavePath);

/// <summary>
/// Janela de legendas: idioma, qualidade, colocar no vídeo e/ou salvar em arquivo
/// (transcrição .txt, legenda .srt ou .vtt) no lugar que o usuário escolher.
/// </summary>
internal sealed class SubtitleDialog : Form
{
    private readonly ComboBox _lang = new() { DropDownStyle = ComboBoxStyle.DropDownList, FlatStyle = FlatStyle.Flat, BackColor = Theme.Bg, ForeColor = Theme.Text, Font = Theme.F(10f) };
    private readonly Segmented _quality = new() { Items = Subtitles.Qualities.Select(q => q.Name == "precisa" ? "Máxima precisão" : "Rápida").ToArray() };
    private readonly ToggleSwitch _save = new() { Text = "Salvar em arquivo", Description = "transcrição ou legenda, onde você escolher", Checked = true };
    private readonly Segmented _format = new() { Items = new[] { "Transcrição (.txt)", "Legenda (.srt)", "Web (.vtt)" } };
    private readonly Txt _path = new("", 8.5f, true) { AutoSize = false, AutoEllipsis = true };
    private readonly ModernButton _browse = new() { Text = "Onde salvar…", Kind = ButtonKind.Ghost };
    private readonly ToggleSwitch _burn = new() { Text = "Colocar as legendas no vídeo", Description = "aparecem na prévia e ao exportar" };
    private string _savePath;
    private static readonly string[] Exts = { ".txt", ".srt", ".vtt" };

    private SubtitleDialog(string video)
    {
        Text = "Legendas e transcrição"; FormBorderStyle = FormBorderStyle.FixedDialog; MaximizeBox = MinimizeBox = false; ShowInTaskbar = false;
        StartPosition = FormStartPosition.CenterParent; BackColor = Theme.Card; ForeColor = Theme.Text; Font = Theme.F(9.5f);
        AutoScaleMode = AutoScaleMode.Dpi;
        foreach (var (_, label) in Subtitles.Languages) _lang.Items.Add(label);
        var st = AppSettings.Current;
        _lang.SelectedIndex = Math.Clamp(st.SubLanguage, 0, Subtitles.Languages.Length - 1);
        _format.SelectedIndex = Math.Clamp(st.SubFormat, 0, 2);
        _burn.Checked = st.SubBurn;
        // Pasta: a última usada (se existir) ou a do vídeo.
        string dir = st.SubFolder is { } f && Directory.Exists(f) ? f : Path.GetDirectoryName(video)!;
        _savePath = Path.Combine(dir, Path.GetFileNameWithoutExtension(video) + Exts[_format.SelectedIndex]);

        var hint = new Txt("", 8.5f, true) { AutoSize = false };
        void Hint() => hint.Text = Subtitles.Qualities[_quality.SelectedIndex].Label + (Subtitles.HasModel(Subtitles.Qualities[_quality.SelectedIndex]) ? " · já baixado ✓" : "");
        _quality.SelectedIndexChanged += (_, _) => Hint();
        _quality.SelectedIndex = !Subtitles.HasModel(Subtitles.Qualities[0]) && Subtitles.HasModel(Subtitles.Qualities[1]) ? 1 : 0;
        Hint();
        void PathUi()
        {
            _path.Text = "Salvar em: " + _savePath;
            _format.Enabled = _browse.Enabled = _path.Enabled = _save.Checked;
        }
        _format.SelectedIndexChanged += (_, _) => { _savePath = Path.ChangeExtension(_savePath, Exts[_format.SelectedIndex]); PathUi(); };
        _save.CheckedChanged += (_, _) => PathUi();
        _browse.Click += (_, _) =>
        {
            using var dlg = new SaveFileDialog
            {
                Title = "Onde salvar a transcrição/legenda",
                Filter = "Transcrição (texto)|*.txt|Legenda SRT|*.srt|Legenda WebVTT|*.vtt",
                FilterIndex = _format.SelectedIndex + 1,
                InitialDirectory = Path.GetDirectoryName(_savePath), FileName = Path.GetFileName(_savePath),
            };
            if (dlg.ShowDialog(this) != DialogResult.OK) return;
            _savePath = dlg.FileName;
            int idx = Array.IndexOf(Exts, Path.GetExtension(_savePath).ToLowerInvariant());
            if (idx >= 0) _format.SelectedIndex = idx; else _savePath = Path.ChangeExtension(_savePath, Exts[_format.SelectedIndex]);
            PathUi();
        };
        PathUi();

        int y = 14;
        var l1 = new Txt("Idioma falado no vídeo", 9f, true) { Location = new Point(16, y) }; y += 22;
        _lang.SetBounds(16, y, 460, 28); y += 42;
        var l2 = new Txt("Qualidade", 9f, true) { Location = new Point(16, y) }; y += 22;
        _quality.SetBounds(16, y, 460, 36); y += 40;
        hint.SetBounds(16, y, 460, 20); y += 30;
        _save.SetBounds(16, y, 460, 44); y += 50;
        _format.SetBounds(16, y, 460, 34); y += 42;
        _path.SetBounds(16, y + 6, 340, 20);
        _browse.SetBounds(366, y, 110, 32); y += 46;
        _burn.SetBounds(16, y, 460, 44); y += 58;
        var ok = new ModernButton { Text = "Gerar", Kind = ButtonKind.Primary, Bounds = new Rectangle(346, y, 130, 36) };
        var cancel = new ModernButton { Text = "Cancelar", Kind = ButtonKind.Ghost, Bounds = new Rectangle(226, y, 110, 36) };
        ok.Click += (_, _) =>
        {
            if (!_save.Checked && !_burn.Checked) { MessageBox.Show(this, "Escolha salvar em arquivo, colocar no vídeo, ou os dois.", "Legendas"); return; }
            st.SubLanguage = _lang.SelectedIndex; st.SubFormat = _format.SelectedIndex; st.SubBurn = _burn.Checked;
            if (_save.Checked) st.SubFolder = Path.GetDirectoryName(_savePath);
            st.Save();
            DialogResult = DialogResult.OK; Close();
        };
        cancel.Click += (_, _) => Close();
        Controls.AddRange(new Control[] { l1, _lang, l2, _quality, hint, _save, _format, _path, _browse, _burn, ok, cancel });
        ClientSize = new Size(492, y + 52);
    }

    protected override void OnHandleCreated(EventArgs e) { base.OnHandleCreated(e); Native.HideFromCapture(Handle); }

    public static SubOptions? Ask(IWin32Window? owner, string video)
    {
        using var f = new SubtitleDialog(video);
        if (f.ShowDialog(owner) != DialogResult.OK) return null;
        return new SubOptions(Subtitles.Qualities[f._quality.SelectedIndex], Subtitles.Languages[f._lang.SelectedIndex].Code, f._burn.Checked, f._save.Checked ? f._savePath : null);
    }
}
