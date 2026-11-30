using System.Runtime.InteropServices;

namespace GravadorTela.UI;

/// <summary>
/// Barra compacta: janelinha sempre por cima das outras, arrastável, que não aparece nas gravações.
/// Permite escolher a tela, o áudio, mouse e microfone, e gravar/parar sem a janela grande.
/// Ela comanda a mesma <see cref="RecordPage"/> da janela principal (as configurações são as mesmas).
/// </summary>
internal sealed class CompactBar : Form
{
    [DllImport("user32.dll")] private static extern bool ReleaseCapture();
    [DllImport("user32.dll")] private static extern IntPtr SendMessage(IntPtr h, int m, IntPtr w, IntPtr l);
    [DllImport("dwmapi.dll")] private static extern int DwmSetWindowAttribute(IntPtr h, int a, ref int v, int s);

    private readonly RecordPage _rp;
    private readonly Txt _title = new("Gravador", 10f, false, FontStyle.Bold);
    private readonly ModernButton _expand = new() { Text = "⤢", Kind = ButtonKind.Ghost, Font = Theme.F(11f) };
    private readonly ModernButton _close = new() { Text = "✕", Kind = ButtonKind.Ghost, Font = Theme.F(10f) };
    private readonly Txt _screenLbl = new("Gravar", 8.5f, true);
    private readonly Segmented _screens = new() { Font = Theme.F(9f) };
    private readonly Txt _audioLbl = new("Áudio", 8.5f, true);
    private readonly Segmented _audio = new() { Items = new[] { "Apps da tela", "Escolhidos", "Todo o PC", "Sem áudio" }, Font = Theme.F(8.5f) };
    private readonly PillToggle _cursor = new() { Text = "Mouse", Icon = "🖱" };
    private readonly PillToggle _mic = new() { Text = "Microfone", Icon = "🎤" };
    private readonly PillToggle _pause = new() { Text = "Pausar", Icon = "⏸", Toggles = false, Visible = false };
    private readonly PillToggle _auto = new() { Text = "Parar: não", Icon = "⏱", Toggles = false };
    private readonly PillToggle _cam = new() { Text = "", Icon = "📷" };
    private readonly Txt _status = new("", 8.5f, true) { AutoSize = false, AutoEllipsis = true };
    private readonly RecordButton _rec = new();
    private readonly Txt _time = new("Gravar agora", 9.5f, false, FontStyle.Bold) { AutoSize = false, TextAlign = ContentAlignment.MiddleCenter };
    private readonly System.Windows.Forms.Timer _sync = new() { Interval = 200 };
    private bool _syncing;

    public event Action? ExpandRequested;
    public event Action? CloseRequested;

    public CompactBar(RecordPage rp)
    {
        _rp = rp;
        Text = "Gravador de Tela";
        try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }
        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.Manual;
        TopMost = true;               // fica sempre por cima, mesmo mexendo no navegador
        ShowInTaskbar = true;
        BackColor = Theme.Card; ForeColor = Theme.Text; Font = Theme.F(9.5f);
        DoubleBuffered = true;
        AutoScaleMode = AutoScaleMode.None;

        Controls.AddRange(new Control[] { _title, _expand, _close, _screenLbl, _screens, _audioLbl, _audio, _cursor, _mic, _pause, _auto, _cam, _status, _rec, _time });
        _cam.CheckedChanged += (_, _) => { if (!_syncing) _rp.Webcam = _cam.Checked; };
        var tip = new ToolTip();
        tip.SetToolTip(_expand, "Abrir a janela completa");
        tip.SetToolTip(_close, "Fechar o programa");
        tip.SetToolTip(_rec, "Gravar / parar (Ctrl+Alt+R)");
        tip.SetToolTip(_cursor, "Mostrar o cursor do mouse na gravação");
        tip.SetToolTip(_mic, "Incluir o microfone");
        tip.SetToolTip(_cam, "Webcam numa bolinha (entra no vídeo)");
        tip.SetToolTip(_pause, "Pausar / continuar (Ctrl+Alt+P)");
        tip.SetToolTip(_auto, "Parar a gravação sozinho depois de um tempo ou num horário");
        _pause.Click += (_, _) => { _rp.TogglePause(); SyncFromPage(); };
        _auto.Click += (_, _) => OpenAutoMenu();

        _expand.Click += (_, _) => ExpandRequested?.Invoke();
        _close.Click += (_, _) => CloseRequested?.Invoke();
        _rec.Click += async (_, _) => await _rp.ToggleAsync();
        _time.Click += async (_, _) => await _rp.ToggleAsync();
        _time.Cursor = Cursors.Hand;
        _screens.SelectedIndexChanged += (_, _) =>
        {
            if (_syncing) return;
            if (_screens.SelectedIndex < _rp.Screens.Count) { _rp.WindowMode = false; _rp.SelectScreen(_screens.SelectedIndex); }
            else if (_screens.SelectedIndex == _rp.Screens.Count) _rp.WindowMode = true;
            else _rp.RegionMode = true;
        };
        // Clicar em "Janela" (mesmo se já estiver selecionado) abre o painel com as janelas abertas.
        _screens.MouseClick += (_, _) =>
        {
            if (_syncing || !_screens.Enabled) return;
            if (_screens.SelectedIndex == _rp.Screens.Count) OpenWindowPanel();
            else if (_screens.SelectedIndex == _rp.Screens.Count + 1) { _rp.PickRegion(); SyncFromPage(); }
        };
        _audio.SelectedIndexChanged += (_, _) => { if (!_syncing) _rp.AudioModeIndex = _audio.SelectedIndex; };
        // Clicar em "Escolhidos" abre o painel para marcar os apps.
        _audio.MouseClick += (_, _) => { if (!_syncing && _audio.Enabled && _audio.SelectedIndex == 1) OpenAppsPanel(); };
        _cursor.CheckedChanged += (_, _) => { if (!_syncing) _rp.ShowCursor = _cursor.Checked; };
        _mic.CheckedChanged += (_, _) => { if (!_syncing) _rp.Microphone = _mic.Checked; };

        // Arrastar a barra pelo fundo ou pelo título.
        foreach (Control c in new Control[] { this, _title, _screenLbl, _audioLbl, _status })
            c.MouseDown += (_, e) => { if (e.Button == MouseButtons.Left) { ReleaseCapture(); SendMessage(Handle, 0xA1, (IntPtr)2, IntPtr.Zero); } };

        _sync.Tick += (_, _) => SyncFromPage();
        LocationChanged += (_, _) => { if (Visible) { AppSettings.Current.CompactX = Left; AppSettings.Current.CompactY = Top; } };
        LoadScreens();
        LayoutBar();
    }

    private int D(int v) => (int)Math.Round(v * DeviceDpi / 96.0);

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        Native.HideFromCapture(Handle);
        int dark = 1; DwmSetWindowAttribute(Handle, 20, ref dark, 4);
        int round = 2; DwmSetWindowAttribute(Handle, 33 /*DWMWA_WINDOW_CORNER_PREFERENCE*/, ref round, 4); // cantos arredondados (Win11)
    }

    protected override void OnDpiChanged(DpiChangedEventArgs e) { base.OnDpiChanged(e); LayoutBar(); }

    private void LayoutBar()
    {
        int w = D(560), h = D(168);
        ClientSize = new Size(w, h);
        int left = D(14), recArea = D(118), cw = w - left - recArea - D(10);
        _title.Location = new Point(left, D(9));
        _close.SetBounds(w - D(38), D(6), D(30), D(26));
        _expand.SetBounds(w - D(72), D(6), D(30), D(26));
        _screenLbl.Location = new Point(left, D(40));
        _screens.SetBounds(left + D(48), D(36), cw - D(48), D(30));
        _audioLbl.Location = new Point(left, D(78));
        _audio.SetBounds(left + D(48), D(74), cw - D(48), D(30));
        _cursor.SetBounds(left + D(48), D(114), D(96), D(28));
        _mic.SetBounds(left + D(152), D(114), D(118), D(28));
        _pause.SetBounds(left + D(48), D(114), D(118), D(28));
        _auto.SetBounds(left + D(278), D(114), cw - D(278) - D(48), D(28));
        _cam.SetBounds(left + cw - D(42), D(114), D(42), D(28));
        _status.SetBounds(left, D(146), cw + D(30), D(18));
        int rx = w - recArea;
        _rec.SetBounds(rx + (recArea - D(78)) / 2, D(36), D(78), D(78));
        _time.SetBounds(rx - D(6), D(116), recArea, D(24));
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern bool ShowWindow(IntPtr h, int cmd);

    public void ShowNearTop()
    {
        var s = AppSettings.Current;
        var wa = Screen.PrimaryScreen!.WorkingArea;
        var pos = s.CompactX.HasValue && s.CompactY.HasValue ? new Point(s.CompactX.Value, s.CompactY.Value) : new Point(wa.Left + (wa.Width - Width) / 2, wa.Top + D(16));
        // Garante que a barra fique visível em alguma tela.
        if (!Screen.AllScreens.Any(sc => sc.WorkingArea.IntersectsWith(new Rectangle(pos, Size)))) pos = new Point(wa.Left + (wa.Width - Width) / 2, wa.Top + D(16));
        Location = pos;
        LoadScreens();
        SyncFromPage();
        // Com um programa em tela cheia na frente, aparece sem tirar o foco dele (a barra de tarefas não sobe).
        if (Native.FullScreenBusy()) { ShowWindow(Handle, 4 /*SW_SHOWNOACTIVATE*/); Visible = true; }
        else { Show(); Activate(); }
        _sync.Start();
    }

    public new void Hide() { _sync.Stop(); AppSettings.Current.Save(); base.Hide(); }

    private void LoadScreens()
    {
        _rp.RefreshScreens();
        var scr = _rp.Screens;
        _syncing = true;
        _screens.Items = scr.Select((s, i) => scr.Count <= 2 ? $"🖥 Tela {i + 1}{(s.Primary ? " ★" : "")}" : $"🖥 {i + 1}")
                            .Append("🪟 Janela").Append("⬚ Região").ToArray();
        _screens.SelectedIndex = _rp.WindowMode ? scr.Count : _rp.RegionMode ? scr.Count + 1 : _rp.SelectedScreenIndex;
        _syncing = false;
    }

    private void SyncFromPage()
    {
        _syncing = true;
        try
        {
            bool rec = _rp.IsRecording, counting = _rp.IsCountingDown;
            bool editable = !rec && !counting && !_rp.IsBusy;
            int targetIdx = _rp.WindowMode ? _rp.Screens.Count : _rp.RegionMode ? _rp.Screens.Count + 1 : _rp.SelectedScreenIndex;
            if (_screens.SelectedIndex != targetIdx) _screens.SelectedIndex = targetIdx;
            var audioItems = _audio.Items.ToArray();
            audioItems[0] = _rp.WindowMode ? "App da janela" : "Apps da tela";
            if (!audioItems.SequenceEqual(_audio.Items)) _audio.Items = audioItems;
            if (_audio.SelectedIndex != _rp.AudioModeIndex) _audio.SelectedIndex = _rp.AudioModeIndex;
            _cursor.Checked = _rp.ShowCursor;
            _mic.Checked = _rp.Microphone;
            _cam.Checked = _rp.Webcam;
            _screens.Enabled = _audio.Enabled = _cursor.Enabled = _mic.Enabled = editable;
            // Gravando: no lugar de Mouse/Microfone aparece o botão de pausa.
            _cursor.Visible = _mic.Visible = !rec;
            _pause.Visible = rec;
            bool paused = _rp.IsPaused;
            _pause.Text = paused ? "Continuar" : "Pausar"; _pause.Icon = paused ? "▶" : "⏸"; _pause.Checked = paused;
            var left = _rp.AutoStopRemaining;
            _auto.Text = rec && left is { } l ? "Para em " + (l < TimeSpan.Zero ? TimeSpan.Zero : l).ToString(l.TotalHours >= 1 ? @"h\:mm\:ss" : @"mm\:ss") : "Parar: " + _rp.AutoStopText;
            _auto.Checked = _rp.AutoStopIndex != 0;
            if (_rec.Recording != rec) { _rec.Recording = rec; Invalidate(); }
            if (rec) { _time.Text = "■  " + _rp.Elapsed.ToString(@"hh\:mm\:ss"); _time.ForeColor = _rp.IsPaused ? Theme.Muted : Theme.Red; }
            else if (counting) { _time.Text = "Cancelar"; _time.ForeColor = Theme.Muted; }
            else { _time.Text = "Gravar agora"; _time.ForeColor = Theme.Text; }
            string extra = _rp.SilentSound && _rp.AudioModeIndex <= 1 ? " · som só na gravação" : "";
            string target = _rp.WindowMode ? (_rp.SelectedWindowLabel is { } wl ? "Janela: " + wl : "Clique em 🪟 Janela e escolha qual gravar")
                : _rp.RegionMode ? (_rp.RegionLabel is { } rl ? "Região: " + rl + " · clique em ⬚ para mudar" : "Clique em ⬚ Região e arraste na tela") : "";
            _status.Text = rec || counting || _rp.IsBusy ? _rp.StatusText
                : target.Length > 0 ? target + extra
                : _rp.TranscriptionStatus is { } tx ? "📝 " + tx
                : $"{_rp.ResolutionText}{extra} · Ctrl+Alt+R grava/para";
            _status.ForeColor = _rp.WindowMode && _rp.SelectedWindowLabel == null && !rec ? Theme.Accent : Theme.Muted;
        }
        finally { _syncing = false; }
    }

    private PopupPanel? _popup;

    private void OpenWindowPanel()
    {
        _popup?.Close();
        var picker = new WindowPicker();
        _popup = new PopupPanel("Qual janela gravar?", "Ela é gravada mesmo com outras janelas na frente, com o som do app dela.", picker, new Size(640, 430));
        picker.Reload();
        picker.Selected = _rp.SelectedWindow;
        picker.WindowSelected += h => { _rp.SelectWindow(h); SyncFromPage(); _popup?.Close(); };
        _popup.ShowBelow(_screens);
    }

    private void OpenAutoMenu()
    {
        var menu = new ContextMenuStrip { Renderer = new DarkMenuRenderer(), ShowImageMargin = false, ShowCheckMargin = true, Font = Theme.F(9.5f) };
        var items = _rp.AutoStopItems;
        for (int i = 0; i < 5; i++)
        {
            int idx = i;
            var it = new ToolStripMenuItem(i == 0 ? "Não parar sozinho" : "Depois de " + items[i]) { Checked = _rp.AutoStopIndex == i };
            it.Click += (_, _) => { _rp.AutoStopIndex = idx; SyncFromPage(); };
            menu.Items.Add(it);
        }
        _rp.LoadAutoTimes();
        var at = new ToolStripMenuItem("Num horário") { Checked = _rp.AutoStopIndex == 5 };
        foreach (var t in _rp.AutoStopTimes)
        {
            var ti = new ToolStripMenuItem("às " + t) { Checked = _rp.AutoStopIndex == 5 && _rp.AutoStopTime == t };
            ti.Click += (_, _) => { _rp.AutoStopIndex = 5; _rp.AutoStopTime = t; SyncFromPage(); };
            at.DropDownItems.Add(ti);
        }
        if (at.DropDown is ToolStripDropDownMenu dd) { dd.ShowImageMargin = false; dd.ShowCheckMargin = true; }
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(at);
        var dur = new ToolStripMenuItem(_rp.AutoStopIndex == 6 ? "Por quanto tempo… (" + RecordPage.DurText(_rp.AutoStopDuration) + ")" : "Por quanto tempo…") { Checked = _rp.AutoStopIndex == 6 };
        dur.Click += (_, _) => BeginInvoke(() =>
        {
            if (AskDuration(_rp.AutoStopDuration) is { } d) { _rp.AutoStopDuration = d; _rp.AutoStopIndex = 6; SyncFromPage(); }
        });
        menu.Items.Add(dur);
        menu.Closed += (_, _) => BeginInvoke(menu.Dispose);
        menu.Show(_auto, new Point(0, _auto.Height + D(2)));
    }

    /// <summary>Janelinha "Gravar por quanto tempo?" (horas e minutos).</summary>
    private TimeSpan? AskDuration(TimeSpan initial)
    {
        using var f = new Form
        {
            Text = "Gravar por quanto tempo?", BackColor = Theme.Card, ForeColor = Theme.Text, Font = Theme.F(10f), FormBorderStyle = FormBorderStyle.FixedDialog,
            MaximizeBox = false, MinimizeBox = false, ShowInTaskbar = false, StartPosition = FormStartPosition.CenterScreen, TopMost = true,
            ClientSize = new Size(320, 150), AutoScaleMode = AutoScaleMode.Dpi,
        };
        f.HandleCreated += (_, _) => Native.HideFromCapture(f.Handle);
        var h = new NumericUpDown { Minimum = 0, Maximum = 23, Value = initial.Hours, Bounds = new Rectangle(20, 44, 70, 28), BackColor = Theme.Bg, ForeColor = Theme.Text };
        var m = new NumericUpDown { Minimum = 0, Maximum = 59, Value = initial.Minutes, Bounds = new Rectangle(150, 44, 70, 28), BackColor = Theme.Bg, ForeColor = Theme.Text };
        var ok = new Button { Text = "OK", DialogResult = DialogResult.OK, Bounds = new Rectangle(210, 100, 90, 32), FlatStyle = FlatStyle.Flat, BackColor = Theme.Accent, ForeColor = Color.White };
        f.Controls.AddRange(new Control[]
        {
            new Txt("A gravação para sozinha depois de:", 9.5f, true) { Location = new Point(18, 14) },
            h, new Txt("horas") { Location = new Point(96, 48) }, m, new Txt("min") { Location = new Point(226, 48) }, ok,
        });
        f.AcceptButton = ok;
        if (f.ShowDialog(this) != DialogResult.OK) return null;
        var d = new TimeSpan((int)h.Value, (int)m.Value, 0);
        return d < TimeSpan.FromMinutes(1) ? TimeSpan.FromMinutes(1) : d;
    }

    private void OpenAppsPanel()
    {
        _popup?.Close();
        var list = new AppChecklist();
        _popup = new PopupPanel("Som de quais apps?", "Toque para marcar. O som deles vai para a gravação.", list, new Size(440, 420));
        list.Reload(_rp.CheckedApps);
        list.CheckedChanged += () => { _rp.SetCheckedApps(list.CheckedPids); SyncFromPage(); };
        _popup.ShowBelow(_audio);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        var g = e.Graphics; Theme.Hq(g);
        using var pen = new Pen(Theme.Border);
        g.DrawRectangle(pen, 0, 0, Width - 1, Height - 1);
        using var dot = new SolidBrush(_rp.IsRecording ? Theme.Red : Theme.Accent);
        g.FillEllipse(dot, D(14) + TextRenderer.MeasureText("Gravador", _title.Font).Width + D(2), D(15), D(8), D(8));
        using var line = new Pen(Theme.Border);
        g.DrawLine(line, Width - D(118) - D(4), D(40), Width - D(118) - D(4), D(140));
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        // Alt+F4 na barra = fechar o programa (a janela principal cuida de parar a gravação).
        if (e.CloseReason == CloseReason.UserClosing) { e.Cancel = true; CloseRequested?.Invoke(); }
        base.OnFormClosing(e);
    }
}

/// <summary>Botão de liga/desliga em formato de pílula, com ícone.</summary>
internal sealed class PillToggle : SmoothControl
{
    private bool _checked;
    public string Icon { get; set; } = "";
    /// <summary>false = só um botão (o clique não liga/desliga).</summary>
    public bool Toggles { get; set; } = true;
    public event EventHandler? CheckedChanged;
    public bool Checked { get => _checked; set { if (_checked == value) return; _checked = value; Invalidate(); CheckedChanged?.Invoke(this, EventArgs.Empty); } }
    public PillToggle() { Cursor = Cursors.Hand; Font = Theme.F(8.5f); }
    protected override void OnClick(EventArgs e) { if (Enabled && Toggles) Checked = !Checked; base.OnClick(e); }
    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics; Theme.Hq(g);
        using var path = Theme.Round(new RectangleF(0, 0, Width - 1, Height - 1), (Height - 1) / 2f);
        var bg = _checked ? Theme.AccentDim : Theme.Bg;
        if (Hover && Enabled) bg = _checked ? Color.FromArgb(70, Theme.Accent) : Theme.CardHover;
        using (var b = new SolidBrush(bg)) g.FillPath(b, path);
        using (var p = new Pen(_checked ? Theme.Accent : Theme.Border)) g.DrawPath(p, path);
        var fc = !Enabled ? Theme.Muted : _checked ? Theme.Text : Theme.Muted;
        TextRenderer.DrawText(g, $"{Icon} {Text}", Font, ClientRectangle, fc, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
        if (_checked && Toggles) using (var d = new SolidBrush(Theme.Green)) g.FillEllipse(d, Width - 14, Height / 2f - 3, 6, 6);
    }
}

/// <summary>Menu escuro combinando com o tema.</summary>
internal sealed class DarkMenuRenderer : ToolStripProfessionalRenderer
{
    public DarkMenuRenderer() : base(new DarkColors()) { RoundedEdges = false; }
    protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e) { e.TextColor = Theme.Text; base.OnRenderItemText(e); }
    protected override void OnRenderArrow(ToolStripArrowRenderEventArgs e) { e.ArrowColor = Theme.Muted; base.OnRenderArrow(e); }
    protected override void OnRenderItemCheck(ToolStripItemImageRenderEventArgs e)
    {
        var r = e.ImageRectangle;
        TextRenderer.DrawText(e.Graphics, "✓", e.Item.Font, r, Theme.Accent, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
    }
    private sealed class DarkColors : ProfessionalColorTable
    {
        public override Color ToolStripDropDownBackground => Theme.Card;
        public override Color MenuBorder => Theme.Border;
        public override Color MenuItemBorder => Theme.AccentDim;
        public override Color MenuItemSelected => Theme.CardHover;
        public override Color MenuItemSelectedGradientBegin => Theme.CardHover;
        public override Color MenuItemSelectedGradientEnd => Theme.CardHover;
        public override Color ImageMarginGradientBegin => Theme.Card;
        public override Color ImageMarginGradientMiddle => Theme.Card;
        public override Color ImageMarginGradientEnd => Theme.Card;
        public override Color SeparatorDark => Theme.Border;
        public override Color SeparatorLight => Theme.Border;
        public override Color CheckBackground => Theme.Card;
        public override Color CheckSelectedBackground => Theme.CardHover;
        public override Color CheckPressedBackground => Theme.CardHover;
    }
}
