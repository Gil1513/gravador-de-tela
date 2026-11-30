using System.Diagnostics;
using GravadorTela.Editor;

namespace GravadorTela.UI;

/// <summary>
/// Aba "Transcrição": transforma a fala de vídeos/áudios em texto (.txt) e legenda (.srt),
/// numa fila em segundo plano. Também liga a transcrição automática de cada gravação.
/// </summary>
internal sealed class TranscriptionPage : UserControl
{
    private static readonly string[] MediaExts = { ".mp4", ".mkv", ".mov", ".avi", ".wmv", ".webm", ".m4v", ".mp3", ".wav", ".m4a", ".aac", ".wma", ".flac", ".ogg" };

    // Arquivos e fila
    private readonly Card _filesCard = new() { Title = "Transcrever arquivos", Subtitle = "vídeos ou áudios" };
    private readonly DropZone _drop = new();
    private readonly ModernButton _pick = new() { Text = "Escolher arquivos…", Icon = "＋", Kind = ButtonKind.Primary };
    private readonly Txt _queueLbl = new("Fila", 10f, false, FontStyle.Bold);
    private readonly ListBox _list = new() { BorderStyle = BorderStyle.None, BackColor = Theme.Card, ForeColor = Theme.Text, Font = Theme.F(9.5f), IntegralHeight = false, DrawMode = DrawMode.OwnerDrawFixed };
    private readonly Txt _empty = new("Nada na fila. Arraste arquivos acima ou ligue \"Transcrever cada gravação\".", 9f, true) { AutoSize = false };
    private readonly ModernButton _openSel = new() { Text = "Abrir texto", Kind = ButtonKind.Ghost };
    private readonly ModernButton _folderSel = new() { Text = "Mostrar na pasta", Kind = ButtonKind.Ghost };
    private readonly ModernButton _removeSel = new() { Text = "Tirar da fila", Kind = ButtonKind.Ghost };
    private readonly ModernButton _clear = new() { Text = "Limpar concluídos", Kind = ButtonKind.Ghost };

    // Opções
    private readonly Card _optCard = new() { Title = "Opções" };
    private readonly Txt _langLbl = new("Idioma falado", 9f, true);
    private readonly ComboBox _lang = new() { DropDownStyle = ComboBoxStyle.DropDownList, FlatStyle = FlatStyle.Flat, BackColor = Theme.Bg, ForeColor = Theme.Text, Font = Theme.F(10f) };
    private readonly Txt _qualLbl = new("Qualidade", 9f, true);
    private readonly Segmented _quality = new() { Items = new[] { "Máxima precisão", "Rápida" } };
    private readonly Txt _model = new("", 8.5f, true) { AutoSize = false };
    private readonly ModernButton _download = new() { Text = "Baixar modelo", Icon = "⭳", Kind = ButtonKind.Normal };
    private readonly Txt _whereLbl = new("Onde salvar o texto", 9f, true);
    private readonly Segmented _where = new() { Items = new[] { "Junto do arquivo", "Outra pasta" } };
    private readonly Txt _folder = new("", 8.5f, true) { AutoSize = false, AutoEllipsis = true };
    private readonly ModernButton _chooseFolder = new() { Text = "Escolher…", Kind = ButtonKind.Ghost };
    private readonly ToggleSwitch _auto = new() { Text = "Transcrever cada gravação", Description = "ao parar de gravar, entra na fila sozinha" };
    private readonly Txt _info = new("", 8.5f, true) { AutoSize = false };

    private readonly ToolTip _tip = new();
    private readonly System.Windows.Forms.Timer _refresh = new() { Interval = 400 };
    private bool _downloading, _dirty = true;

    private sealed record Row(string Kind, string File, string? Detail, object? Tag);

    public TranscriptionPage()
    {
        BackColor = Theme.Bg; DoubleBuffered = true;
        var st = AppSettings.Current;

        foreach (var (_, label) in Subtitles.Languages) _lang.Items.Add(label);
        _lang.SelectedIndex = Math.Clamp(st.SubLanguage, 0, Subtitles.Languages.Length - 1);
        _lang.SelectedIndexChanged += (_, _) => { st.SubLanguage = _lang.SelectedIndex; st.Save(); };
        new ToolTip().SetToolTip(_lang, "Aulas de idioma: escolha \"Português com francês/inglês/espanhol\" para manter as frases estrangeiras como foram ditas.");

        _quality.SelectedIndex = Math.Clamp(st.TxQuality, 0, 1);
        _quality.SelectedIndexChanged += (_, _) => { st.TxQuality = _quality.SelectedIndex; st.Save(); UpdateModelUi(); };
        _download.Click += async (_, _) => await DownloadAsync(Subtitles.Qualities[_quality.SelectedIndex]);

        _where.SelectedIndex = st.TxSameFolder ? 0 : 1;
        _where.SelectedIndexChanged += (_, _) =>
        {
            if (_where.SelectedIndex == 1 && !(st.TxFolder is { } f && Directory.Exists(f)) && !ChooseFolder()) { _where.SelectedIndex = 0; return; }
            st.TxSameFolder = _where.SelectedIndex == 0; st.Save(); UpdateFolderUi();
        };
        _chooseFolder.Click += (_, _) => { if (ChooseFolder()) { _where.SelectedIndex = 1; st.TxSameFolder = false; st.Save(); UpdateFolderUi(); } };

        _auto.Checked = st.AutoTranscribe;
        _auto.CheckedChanged += async (_, _) =>
        {
            st.AutoTranscribe = _auto.Checked; st.Save();
            if (_auto.Checked && !Subtitles.Qualities.Any(Subtitles.HasModel)) await DownloadAsync(Subtitles.Qualities[_quality.SelectedIndex]);
            if (_auto.Checked && !Subtitles.Qualities.Any(Subtitles.HasModel)) _auto.Checked = false;
        };

        _pick.Click += (_, _) => PickFiles();
        _drop.Click += (_, _) => PickFiles();
        AllowDrop = _drop.AllowDrop = _list.AllowDrop = true;
        foreach (Control c in new Control[] { this, _drop, _list })
        {
            c.DragEnter += (_, e) => { e.Effect = Dropped(e).Count > 0 ? DragDropEffects.Copy : DragDropEffects.None; _drop.Hot = e.Effect != DragDropEffects.None; _drop.Invalidate(); };
            c.DragLeave += (_, _) => { _drop.Hot = false; _drop.Invalidate(); };
            c.DragDrop += (_, e) => { _drop.Hot = false; _drop.Invalidate(); AddFiles(Dropped(e)); };
        }

        _list.ItemHeight = (int)(46 * DeviceDpi / 96.0);
        _list.DrawItem += DrawRow;
        _list.SelectedIndexChanged += (_, _) => UpdateButtons();
        _list.DoubleClick += (_, _) => OpenSelected();
        _list.KeyDown += (_, e) => { if (e.KeyCode == Keys.Delete) RemoveSelected(); };
        _openSel.Click += (_, _) => OpenSelected();
        _folderSel.Click += (_, _) => ShowSelectedInFolder();
        _removeSel.Click += (_, _) => RemoveSelected();
        _clear.Click += (_, _) => TranscriptionQueue.ClearHistory();

        _filesCard.Controls.AddRange(new Control[] { _drop, _pick, _queueLbl, _list, _empty, _openSel, _folderSel, _removeSel, _clear });
        _optCard.Controls.AddRange(new Control[] { _langLbl, _lang, _qualLbl, _quality, _model, _download, _whereLbl, _where, _folder, _chooseFolder, _auto, _info });
        Controls.AddRange(new Control[] { _filesCard, _optCard });

        TranscriptionQueue.Changed += () => _dirty = true;
        _refresh.Tick += (_, _) => { if (_dirty && Visible) { _dirty = false; RefreshList(); } };
        _refresh.Start();
        UpdateModelUi(); UpdateFolderUi(); RefreshList();
    }

    // ---------- Fila automática das gravações ----------

    /// <summary>Põe uma gravação recém-terminada na fila, se "Transcrever cada gravação" estiver ligado.</summary>
    public static bool AutoEnqueue(string file)
    {
        if (!AppSettings.Current.AutoTranscribe) return false;
        return Enqueue(file);
    }

    private static bool Enqueue(string file)
    {
        var st = AppSettings.Current;
        int q = Math.Clamp(st.TxQuality, 0, 1);
        if (!Subtitles.HasModel(Subtitles.Qualities[q])) q = 1 - q; // usa o outro modelo, se só ele estiver baixado
        if (!Subtitles.HasModel(Subtitles.Qualities[q])) return false;
        string lang = Subtitles.Languages[Math.Clamp(st.SubLanguage, 0, Subtitles.Languages.Length - 1)].Code;
        string? outDir = !st.TxSameFolder && st.TxFolder is { } f && Directory.Exists(f) ? f : null;
        TranscriptionQueue.Enqueue(file, lang, q, outDir);
        return true;
    }

    // ---------- Arquivos ----------

    private static List<string> Dropped(DragEventArgs e) =>
        e.Data?.GetData(DataFormats.FileDrop) is string[] files ? files.Where(f => MediaExts.Contains(Path.GetExtension(f).ToLowerInvariant())).ToList() : new();

    private void PickFiles()
    {
        using var dlg = new OpenFileDialog
        {
            Title = "Escolher vídeos ou áudios para transcrever", Multiselect = true,
            Filter = "Vídeos e áudios|" + string.Join(";", MediaExts.Select(x => "*" + x)) + "|Todos os arquivos|*.*",
            InitialDirectory = Directory.Exists(AppSettings.Current.Folder) ? AppSettings.Current.Folder : "",
        };
        if (dlg.ShowDialog(FindForm()) == DialogResult.OK) AddFiles(dlg.FileNames.ToList());
    }

    private async void AddFiles(List<string> files)
    {
        if (files.Count == 0) return;
        if (!Subtitles.Qualities.Any(Subtitles.HasModel))
        {
            await DownloadAsync(Subtitles.Qualities[_quality.SelectedIndex]);
            if (!Subtitles.Qualities.Any(Subtitles.HasModel)) return;
        }
        foreach (var f in files) Enqueue(f);
    }

    private bool ChooseFolder()
    {
        using var dlg = new FolderBrowserDialog { Description = "Pasta onde salvar as transcrições", UseDescriptionForTitle = true, SelectedPath = AppSettings.Current.TxFolder ?? AppSettings.Current.Folder };
        if (dlg.ShowDialog(FindForm()) != DialogResult.OK) return false;
        AppSettings.Current.TxFolder = dlg.SelectedPath; AppSettings.Current.Save();
        return true;
    }

    private void UpdateFolderUi()
    {
        var st = AppSettings.Current;
        _folder.Text = st.TxSameFolder ? "Mesma pasta e nome do vídeo (.txt e .srt)." : "Em: " + st.TxFolder;
        _tip.SetToolTip(_folder, st.TxSameFolder ? "O .txt (texto) e o .srt (legenda) ficam na mesma pasta do vídeo, com o mesmo nome." : st.TxFolder);
        PerformLayout();
    }

    // ---------- Modelo ----------

    private void UpdateModelUi()
    {
        var q = Subtitles.Qualities[_quality.SelectedIndex];
        bool has = Subtitles.HasModel(q);
        if (!_downloading)
            _model.Text = has ? (q.Name == "precisa" ? "Erra muito pouco. Modelo baixado ✓" : "Um pouco menos precisa. Modelo baixado ✓")
                              : $"Precisa baixar o modelo uma vez ({q.SizeMb} MB).";
        _download.Visible = !has;
        _download.Enabled = !_downloading;
        _info.Text = (Subtitles.Engine.Length > 0 ? "Usando: " + Subtitles.Engine.Replace("Vulkan · ", "placa de vídeo ") + "\n" : "Usa a placa de vídeo quando houver.\n")
                     + "Tudo roda no seu computador: o áudio não vai para a internet.";
    }

    private async Task DownloadAsync(Subtitles.Quality q)
    {
        if (_downloading || Subtitles.HasModel(q)) return;
        if (MessageBox.Show(FindForm(), $"Para transcrever, o programa precisa baixar o modelo de reconhecimento de fala ({q.SizeMb} MB), só desta vez.\n\nO áudio NÃO é enviado para a internet: tudo roda no seu computador.\n\nBaixar agora?",
                "Transcrição", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
        _downloading = true; UpdateModelUi();
        try
        {
            await Subtitles.DownloadModelAsync(q, new Progress<double>(p => _model.Text = $"Baixando o modelo… {p:0}%"), CancellationToken.None);
        }
        catch (Exception ex) { MessageBox.Show(FindForm(), "Não consegui baixar o modelo: " + ex.Message, "Transcrição"); }
        finally { _downloading = false; UpdateModelUi(); }
    }

    // ---------- Lista ----------

    private void RefreshList()
    {
        var sel = (_list.SelectedItem as Row)?.Tag;
        var rows = new List<Row>();
        if (TranscriptionQueue.Current is { } cur) rows.Add(new Row("now", cur.Video, null, cur));
        rows.AddRange(TranscriptionQueue.PendingJobs().Select(j => new Row("wait", j.Video, null, j)));
        rows.AddRange(TranscriptionQueue.Finished_().Select(d => new Row(d.Error == null ? "ok" : "err", d.Video, d.Error ?? d.Txt, d)));
        _list.BeginUpdate();
        _list.Items.Clear();
        foreach (var r in rows) _list.Items.Add(r);
        for (int i = 0; i < rows.Count; i++) if (Equals(rows[i].Tag, sel)) _list.SelectedIndex = i;
        _list.EndUpdate();
        _empty.Visible = rows.Count == 0;
        _queueLbl.Text = TranscriptionQueue.StatusText ?? "Fila";
        UpdateModelUi();
        UpdateButtons();
    }

    private void UpdateButtons()
    {
        var r = _list.SelectedItem as Row;
        _openSel.Enabled = _folderSel.Enabled = r?.Kind == "ok";
        _removeSel.Enabled = r?.Kind == "wait";
        _clear.Enabled = TranscriptionQueue.Finished_().Count > 0;
    }

    private void DrawRow(object? s, DrawItemEventArgs e)
    {
        if (e.Index < 0 || e.Index >= _list.Items.Count) return;
        var r = (Row)_list.Items[e.Index];
        var g = e.Graphics; Theme.Hq(g);
        bool sel = (e.State & DrawItemState.Selected) != 0;
        using (var bg = new SolidBrush(sel ? Theme.AccentDim : Theme.Card)) g.FillRectangle(bg, e.Bounds);
        int d(int v) => (int)(v * DeviceDpi / 96.0);
        var (icon, color, status) = r.Kind switch
        {
            "now" => ("⏳", Theme.Accent, $"Transcrevendo… {TranscriptionQueue.Progress:0}%"),
            "wait" => ("…", Theme.Muted, "Na fila"),
            "ok" => ("✓", Color.FromArgb(80, 200, 120), "Pronto · " + Path.GetFileName(r.Detail)),
            _ => ("⚠", Color.FromArgb(240, 170, 60), "Falhou: " + r.Detail),
        };
        using var fi = Theme.F(12f);
        TextRenderer.DrawText(g, icon, fi, new Rectangle(e.Bounds.X + d(4), e.Bounds.Y, d(30), e.Bounds.Height), color, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
        int x = e.Bounds.X + d(38), w = e.Bounds.Width - d(46);
        TextRenderer.DrawText(g, Path.GetFileName(r.File), _list.Font, new Rectangle(x, e.Bounds.Y + d(5), w, d(20)), Theme.Text, TextFormatFlags.EndEllipsis);
        using var sf = Theme.F(8.5f);
        TextRenderer.DrawText(g, status, sf, new Rectangle(x, e.Bounds.Y + d(25), w, d(18)), r.Kind == "err" ? color : Theme.Muted, TextFormatFlags.EndEllipsis);
        if (r.Kind == "now")
        {
            int bw = Math.Min(d(160), w / 3), bx = e.Bounds.Right - bw - d(10), by = e.Bounds.Y + d(30);
            using var track = new SolidBrush(Theme.Border); g.FillRectangle(track, bx, by, bw, d(5));
            using var fill = new SolidBrush(Theme.Accent); g.FillRectangle(fill, bx, by, (int)(bw * TranscriptionQueue.Progress / 100), d(5));
        }
    }

    private void OpenSelected()
    {
        if (_list.SelectedItem is Row { Kind: "ok", Detail: { } txt } && File.Exists(txt))
            Process.Start(new ProcessStartInfo(txt) { UseShellExecute = true });
    }

    private void ShowSelectedInFolder()
    {
        if (_list.SelectedItem is Row { Kind: "ok", Detail: { } txt } && File.Exists(txt))
            Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{txt}\"") { UseShellExecute = true });
    }

    private void RemoveSelected()
    {
        if (_list.SelectedItem is Row { Kind: "wait", Tag: TranscriptionQueue.Job j }) TranscriptionQueue.Remove(j);
    }

    protected override void OnVisibleChanged(EventArgs e) { base.OnVisibleChanged(e); if (Visible) { _dirty = false; RefreshList(); } }

    // ---------- Layout ----------

    private int D(int v) => (int)Math.Round(v * DeviceDpi / 96.0);

    protected override void OnLayout(LayoutEventArgs e)
    {
        base.OnLayout(e);
        int pad = D(20), gap = D(16);
        int leftW = (int)((Width - 2 * pad - gap) * 0.58);
        int rightW = Width - 2 * pad - gap - leftW;
        int x2 = pad + leftW + gap, h = Height - 2 * pad;

        _filesCard.SetBounds(pad, pad, leftW, h);
        int iw = leftW - D(32);
        _drop.SetBounds(D(16), D(50), iw, D(110));
        _pick.SetBounds(D(16) + (iw - D(190)) / 2, D(50) + D(64), D(190), D(34));
        _queueLbl.Location = new Point(D(16), D(176));
        int by = h - D(48);
        _list.SetBounds(D(16), D(202), iw, Math.Max(D(40), by - D(210)));
        _empty.SetBounds(D(18), D(206), iw - D(4), D(40));
        _openSel.SetBounds(D(16), by, D(104), D(32));
        _folderSel.SetBounds(D(16) + D(110), by, D(140), D(32));
        _removeSel.SetBounds(D(16) + D(256), by, D(116), D(32));
        _clear.SetBounds(D(16) + iw - D(150), D(170), D(150), D(30));
        _empty.BringToFront();
        _pick.BringToFront();

        _optCard.SetBounds(x2, pad, rightW, h);
        int ow = rightW - D(32), y = D(50);
        _langLbl.Location = new Point(D(16), y); y += D(22);
        _lang.SetBounds(D(16), y, ow, D(28)); y += D(44);
        _qualLbl.Location = new Point(D(16), y); y += D(22);
        _quality.SetBounds(D(16), y, ow, D(34)); y += D(40);
        _model.SetBounds(D(16), y + D(4), _download.Visible ? ow - D(140) : ow, D(36));
        _download.SetBounds(D(16) + ow - D(130), y, D(130), D(32)); y += D(48);
        _whereLbl.Location = new Point(D(16), y); y += D(22);
        _where.SetBounds(D(16), y, ow, D(34)); y += D(40);
        _folder.SetBounds(D(16), y + D(6), ow - D(100), D(20));
        _chooseFolder.SetBounds(D(16) + ow - D(92), y, D(92), D(30)); y += D(46);
        _auto.SetBounds(D(16), y, ow, D(44)); y += D(60);
        _info.SetBounds(D(16), y, ow, D(40));
    }

    /// <summary>Área tracejada "arraste arquivos aqui".</summary>
    private sealed class DropZone : Control
    {
        public bool Hot;
        public DropZone() { SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw | ControlStyles.SupportsTransparentBackColor, true); BackColor = Color.Transparent; Cursor = Cursors.Hand; }
        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics; Theme.Hq(g);
            using var path = Theme.Round(new RectangleF(1, 1, Width - 3, Height - 3), 12);
            using (var b = new SolidBrush(Hot ? Theme.AccentDim : Theme.Bg)) g.FillPath(b, path);
            using (var p = new Pen(Hot ? Theme.Accent : Theme.Border, 1.5f) { DashStyle = System.Drawing.Drawing2D.DashStyle.Dash }) g.DrawPath(p, path);
            using var f = Theme.F(10f);
            TextRenderer.DrawText(g, Hot ? "Solte para transcrever" : "Arraste vídeos ou áudios para cá", f, new Rectangle(0, (int)(14 * DeviceDpi / 96.0), Width, (int)(24 * DeviceDpi / 96.0)), Hot ? Theme.Text : Theme.Muted, TextFormatFlags.HorizontalCenter);
        }
    }
}
