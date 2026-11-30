using System.Runtime.InteropServices;
using GravadorTela.Editor;
using GravadorTela.UI;

namespace GravadorTela;

public sealed class MainForm : Form
{
    private const int HkRecord = 0x4700, HkPause = 0x4710, HkDraw = 0x4711;
    private AnnotationOverlay? _draw;
    private const uint MOD_CONTROL = 0x2, MOD_ALT = 0x1, MOD_NOREPEAT = 0x4000;
    [DllImport("dwmapi.dll")] private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);
    private const uint WDA_EXCLUDEFROMCAPTURE = 0x11;

    private readonly Panel _sidebar = new() { BackColor = Theme.Sidebar };
    private readonly NavItem _navRecord = new() { Text = "Gravar", Icon = "●", Selected = true };
    private readonly NavItem _navEditor = new() { Text = "Editor", Icon = "✂" };
    private readonly NavItem _navTx = new() { Text = "Transcrição", Icon = "✎" };
    private readonly NavItem _navCompact = new() { Text = "Modo compacto", Icon = "▭" };
    private readonly Txt _compactHint = new("Barra pequena, sempre por\ncima, para gravar sem esta\njanela na frente.", 8.5f, true);
    private CompactBar? _compact;
    private bool _startCompact;
    private readonly Txt _brand = new("Gravador", 14f, false, FontStyle.Bold);
    private readonly Txt _brandSub = new("de Tela", 10f, true);
    private readonly Txt _hidden = new("", 8.5f, true) { AutoSize = false };
    private readonly RecordPage _record = new();
    private readonly EditorPage _editor = new() { Visible = false };
    private readonly TranscriptionPage _tx = new() { Visible = false };

    // Ícone perto do relógio (bandeja do sistema).
    private readonly NotifyIcon _tray = new() { Text = "Gravador de Tela" };
    private readonly ContextMenuStrip _trayMenu = new() { Renderer = new DarkMenuRenderer(), ShowImageMargin = false, ShowCheckMargin = true, Font = Theme.F(9.5f) };
    private readonly ToolStripMenuItem _tRec = new("Gravar  (Ctrl+Alt+R)") { Font = Theme.F(9.5f, FontStyle.Bold) };
    private readonly ToolStripMenuItem _tPause = new("Pausar  (Ctrl+Alt+P)");
    private readonly ToolStripMenuItem _tHide = new("Esconder tudo enquanto grava");
    private readonly ToolStripMenuItem _tBubble = new("Bolinha de pausa ao gravar");
    private RecordingBubble? _bubble;
    private readonly System.Windows.Forms.Timer _trayTimer = new() { Interval = 1000 };
    private Icon? _iconIdle, _iconRec, _iconPause;
    private bool _hiddenForRecording;
    private bool _trayTipShown;

    public MainForm(string? openInEditor = null)
    {
        Text = "Gravador de Tela";
        try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }
        BackColor = Theme.Bg;
        ForeColor = Theme.Text;
        Font = Theme.F(9.5f);
        StartPosition = FormStartPosition.CenterScreen;
        DoubleBuffered = true;
        KeyPreview = true;

        _sidebar.Controls.AddRange(new Control[] { _brand, _brandSub, _navRecord, _navEditor, _navTx, _navCompact, _compactHint, _hidden });
        Controls.AddRange(new Control[] { _record, _editor, _tx, _sidebar });

        _navRecord.Click += (_, _) => ShowPage(false);
        _navEditor.Click += (_, _) => ShowPage(true);
        _navTx.Click += (_, _) => ShowPage(Page.Transcription);
        if (Environment.GetEnvironmentVariable("GRAVADOR_PAGE") == "tx") Shown += (_, _) => // teste
        {
            ShowPage(Page.Transcription);
            if (Environment.GetEnvironmentVariable("GRAVADOR_TXFILES") is { Length: > 0 } fs)
                foreach (var f in fs.Split('|')) Editor.TranscriptionQueue.Enqueue(f, "pt", 0);
        };
        _navCompact.Click += (_, _) => ShowCompact();
        // Ao apertar Gravar na janela grande, ela sai da frente e fica só a barra compacta.
        _record.StartRequested += () => { if (Visible && WindowState != FormWindowState.Minimized) ShowCompact(); };
        _startCompact = AppSettings.Current.StartCompact && openInEditor == null;
        if (_startCompact) Opacity = 0;
        Shown += (_, _) => { if (_startCompact) { ShowCompact(); Opacity = 1; } };
        _record.EditRequested += async f => { ShowPage(true); await _editor.OpenAsync(f); };
        _record.RecordingStarted += OnRecordingStarted;
        _record.RecordingStopped += OnRecordingStopped;
        SetupTray();
        // Transcrições: avisa quando terminam e retoma a fila que ficou pendente.
        Editor.TranscriptionQueue.Finished += (video, txt) => BeginInvoke(() =>
        {
            _tray.Tag = txt;
            if (Quiet()) return;
            _tray.ShowBalloonTip(5000, "Transcrição pronta", Path.GetFileName(txt) + " (clique para abrir a pasta)", ToolTipIcon.Info);
        });
        Editor.TranscriptionQueue.Failed += (video, err) => BeginInvoke(() =>
            { if (!Quiet()) _tray.ShowBalloonTip(6000, "Não consegui transcrever", Path.GetFileName(video) + ": " + err, ToolTipIcon.Warning); });
        _tray.BalloonTipClicked += (_, _) =>
        {
            if (_tray.Tag is string f && File.Exists(f))
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("explorer.exe", $"/select,\"{f}\"") { UseShellExecute = true });
        };
        Shown += (_, _) => Editor.TranscriptionQueue.Start();

        if (openInEditor != null) Shown += async (_, _) => { ShowPage(true); await _editor.OpenAsync(openInEditor); };
        FormClosed += (_, _) => { _tray.Visible = false; _tray.Dispose(); };
        FormClosing += async (s, e) =>
        {
            AppSettings.Current.StartCompact = _compact?.Visible == true;
            AppSettings.Current.Save();
            if (_record.IsRecording)
            {
                e.Cancel = true;
                await _record.StopIfRecordingAsync();
                Close();
            }
        };
    }

    private int D(int v) => (int)Math.Round(v * DeviceDpi / 96.0);

    protected override void OnLoad(EventArgs e)
    {
        base.OnLoad(e);
        var wa = Screen.FromControl(this).WorkingArea;
        ClientSize = new Size(Math.Min(D(1180), wa.Width - 40), Math.Min(D(780), wa.Height - 40));
        MinimumSize = new Size(D(980), D(700));
        CenterToScreen();
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        int dark = 1;
        DwmSetWindowAttribute(Handle, 20 /*DWMWA_USE_IMMERSIVE_DARK_MODE*/, ref dark, 4);
        // A janela do programa não aparece em gravações, capturas de tela nem nas miniaturas.
        bool ok = Native.HideFromCapture(Handle);
        _hidden.Text = ok ? "🛡  Esta janela não aparece\n     nas gravações" : "Aviso: não foi possível\nocultar a janela das gravações";
        Native.RegisterHotKey(Handle, HkRecord, MOD_CONTROL | MOD_ALT | MOD_NOREPEAT, (uint)Keys.R);
        for (int i = 1; i <= 9; i++) Native.RegisterHotKey(Handle, HkRecord + i, MOD_CONTROL | MOD_ALT | MOD_NOREPEAT, (uint)(Keys.D0 + i));
        Native.RegisterHotKey(Handle, HkPause, MOD_CONTROL | MOD_ALT | MOD_NOREPEAT, (uint)Keys.P);
        Native.RegisterHotKey(Handle, HkDraw, MOD_CONTROL | MOD_ALT | MOD_NOREPEAT, (uint)Keys.D);
    }

    protected override void OnHandleDestroyed(EventArgs e)
    {
        for (int i = 0; i <= 9; i++) Native.UnregisterHotKey(Handle, HkRecord + i);
        Native.UnregisterHotKey(Handle, HkPause);
        Native.UnregisterHotKey(Handle, HkDraw);
        base.OnHandleDestroyed(e);
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == 0x0312 /*WM_HOTKEY*/)
        {
            int id = m.WParam.ToInt32();
            if (id == HkRecord) _ = _record.ToggleAsync();
            else if (id == HkPause) { _record.TogglePause(); UpdateTray(); }
            else if (id == HkDraw) ToggleDraw();
            else if (id > HkRecord && id <= HkRecord + 9) { ShowPage(false); _record.SelectScreen(id - HkRecord - 1); }
        }
        base.WndProc(ref m);
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if (_editor.Visible && !(ActiveControl is TextBoxBase) && _editor.HandleKey(keyData)) return true;
        return base.ProcessCmdKey(ref msg, keyData);
    }

    // ---------- Bandeja ----------
    private void SetupTray()
    {
        _iconIdle = TrayIcon(Theme.Accent, false);
        _iconRec = TrayIcon(Theme.Red, false);
        _iconPause = TrayIcon(Color.FromArgb(240, 180, 40), true);
        _tray.Icon = _iconIdle;
        _tRec.Click += (_, _) => _ = _record.ToggleAsync();
        _tPause.Click += (_, _) => { _record.TogglePause(); UpdateTray(); };
        _tHide.Checked = AppSettings.Current.HideWhileRecording;
        _tHide.Click += (_, _) =>
        {
            AppSettings.Current.HideWhileRecording = _tHide.Checked = !_tHide.Checked;
            AppSettings.Current.Save();
            if (_record.IsRecording) { if (_tHide.Checked) HideForRecording(); else RestoreAfterRecording(); }
        };
        _tBubble.Checked = AppSettings.Current.ShowBubble;
        _tBubble.Click += (_, _) =>
        {
            AppSettings.Current.ShowBubble = _tBubble.Checked = !_tBubble.Checked;
            AppSettings.Current.Save();
            if (_record.IsRecording) { if (_tBubble.Checked) ShowBubble(); else CloseBubble(); }
        };
        var open = new ToolStripMenuItem("Abrir janela completa"); open.Click += (_, _) => ShowMain();
        var compact = new ToolStripMenuItem("Barra compacta"); compact.Click += (_, _) => ShowCompact();
        var exit = new ToolStripMenuItem("Sair"); exit.Click += (_, _) => Close();
        _trayMenu.Items.AddRange(new ToolStripItem[] { _tRec, _tPause, new ToolStripSeparator(), _tHide, _tBubble, new ToolStripSeparator(), open, compact, exit });
        _trayMenu.Opening += (_, _) => UpdateTray();
        _tray.ContextMenuStrip = _trayMenu;
        // Clique no ícone: mostra o que estava escondido (barra compacta ou janela).
        _tray.MouseClick += (_, e) =>
        {
            if (e.Button != MouseButtons.Left) return;
            if (_hiddenForRecording) { _hiddenForRecording = false; _compact?.ShowNearTop(); }
            else if (_compact?.Visible == true) _compact.Activate();
            else ShowMain();
        };
        _trayTimer.Tick += (_, _) => UpdateTray();
        _trayTimer.Start();
        _tray.Visible = true;
        // Teste: abre o menu do ícone num ponto da tela (GRAVADOR_TRAYMENU=x,y).
        if (Environment.GetEnvironmentVariable("GRAVADOR_TRAYMENU") is { } pt && pt.Split(',') is [var x, var y])
            Shown += async (_, _) => { await Task.Delay(1500); UpdateTray(); _trayMenu.Show(new Point(int.Parse(x), int.Parse(y))); };
    }

    private void UpdateTray()
    {
        bool rec = _record.IsRecording, paused = _record.IsPaused;
        _tRec.Text = rec ? "Parar e salvar  (Ctrl+Alt+R)" : "Gravar  (Ctrl+Alt+R)";
        _tPause.Text = paused ? "Continuar  (Ctrl+Alt+P)" : "Pausar  (Ctrl+Alt+P)";
        _tPause.Enabled = rec;
        _tRec.Enabled = !_record.IsBusy;
        var icon = !rec ? _iconIdle : paused ? _iconPause : _iconRec;
        if (_tray.Icon != icon) _tray.Icon = icon;
        string text = !rec ? "Gravador de Tela" : (paused ? "Pausado " : "Gravando ") + _record.Elapsed.ToString(@"hh\:mm\:ss");
        if (_record.AutoStopRemaining is { } left) text += " · para em " + (left < TimeSpan.Zero ? TimeSpan.Zero : left).ToString(@"hh\:mm\:ss");
        if (Editor.TranscriptionQueue.StatusText is { } tx) text += " · " + tx;
        _tray.Text = text.Length > 63 ? text[..63] : text;
    }

    /// <summary>Ícone 32x32 desenhado: círculo colorido (vermelho = gravando, amarelo com ❚❚ = pausado).</summary>
    private static Icon TrayIcon(Color color, bool pause)
    {
        using var bmp = new Bitmap(32, 32);
        using (var g = Graphics.FromImage(bmp))
        {
            g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            using var bg = new SolidBrush(Color.FromArgb(30, 34, 44));
            using var path = Theme.Round(new RectangleF(1, 1, 30, 30), 7);
            g.FillPath(bg, path);
            using var b = new SolidBrush(color);
            if (pause) { g.FillRectangle(b, 9, 8, 5, 16); g.FillRectangle(b, 18, 8, 5, 16); }
            else g.FillEllipse(b, 7, 7, 18, 18);
        }
        return Icon.FromHandle(bmp.GetHicon());
    }

    /// <summary>Não mostrar avisos: gravando ou com um programa em tela cheia na frente.</summary>
    private bool Quiet() => _record.IsRecording || Native.FullScreenBusy();

    private void OnRecordingStarted()
    {
        UpdateTray();
        // Durante a gravação fica só a bolinha (pausar/parar ao clicar nela). Sem a bolinha, a barra só some se pedido.
        if (AppSettings.Current.ShowBubble) { ShowBubble(); HideForRecording(); }
        else if (AppSettings.Current.HideWhileRecording) HideForRecording();
    }

    private void ShowBubble()
    {
        if (_bubble != null) { _bubble.Show(); return; }
        _bubble = new RecordingBubble(_record);
        _bubble.StopRequested += () => _ = _record.ToggleAsync();
        _bubble.ShowBarRequested += () => { _hiddenForRecording = false; ShowCompact(); };
        _bubble.DrawRequested += ToggleDraw;
        _bubble.Show();
    }

    /// <summary>Liga/desliga o modo desenho na tela onde está o mouse.</summary>
    public void ToggleDraw()
    {
        if (_draw != null && !_draw.IsDisposed) { _draw.Close(); _draw = null; return; }
        _draw = new AnnotationOverlay(Screen.FromPoint(Cursor.Position));
        _draw.FormClosed += (_, _) => { _draw?.Dispose(); _draw = null; };
        _draw.Show();
    }

    private void CloseBubble() { _bubble?.Close(); _bubble?.Dispose(); _bubble = null; }

    private void OnRecordingStopped()
    {
        UpdateTray();
        CloseBubble();
        _draw?.Close();
        if (_hiddenForRecording) RestoreAfterRecording();
    }

    private void HideForRecording()
    {
        _hiddenForRecording = true;
        _compact?.Hide();
        Hide();
        if (!_trayTipShown && !AppSettings.Current.ShowBubble && !Native.FullScreenBusy())
        {
            _trayTipShown = true;
            _tray.ShowBalloonTip(4000, "Gravando", "Ctrl+Alt+R para parar, Ctrl+Alt+P para pausar. Clique no ícone perto do relógio para ver a barra.", ToolTipIcon.None);
        }
    }

    private void RestoreAfterRecording()
    {
        _hiddenForRecording = false;
        ShowCompact();
    }

    /// <summary>Esconde a janela grande e mostra a barra compacta.</summary>
    public void ShowCompact()
    {
        if (_compact == null)
        {
            _compact = new CompactBar(_record);
            _compact.ExpandRequested += ShowMain;
            _compact.CloseRequested += () => Close();
        }
        ShowPage(false);
        Hide();
        _compact.ShowNearTop();
    }

    /// <summary>Volta para a janela completa.</summary>
    public void ShowMain()
    {
        _compact?.Hide();
        Show();
        if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
        Activate();
    }

    private enum Page { Record, Editor, Transcription }
    private void ShowPage(bool editor) => ShowPage(editor ? Page.Editor : Page.Record);
    private void ShowPage(Page p)
    {
        _navRecord.Selected = p == Page.Record; _navEditor.Selected = p == Page.Editor; _navTx.Selected = p == Page.Transcription;
        _record.Visible = p == Page.Record; _editor.Visible = p == Page.Editor; _tx.Visible = p == Page.Transcription;
    }

    protected override void OnLayout(LayoutEventArgs e)
    {
        base.OnLayout(e);
        int sw = D(200);
        _sidebar.SetBounds(0, 0, sw, ClientSize.Height);
        _brand.Location = new Point(D(20), D(22));
        _brandSub.Location = new Point(D(22), D(50));
        _navRecord.SetBounds(D(12), D(96), sw - D(24), D(44));
        _navEditor.SetBounds(D(12), D(146), sw - D(24), D(44));
        _navTx.SetBounds(D(12), D(196), sw - D(24), D(44));
        _navCompact.SetBounds(D(12), D(262), sw - D(24), D(44));
        _compactHint.Location = new Point(D(22), D(310));
        _hidden.SetBounds(D(16), ClientSize.Height - D(56), sw - D(24), D(44));
        _record.SetBounds(sw, 0, ClientSize.Width - sw, ClientSize.Height);
        _editor.SetBounds(sw, 0, ClientSize.Width - sw, ClientSize.Height);
        _tx.SetBounds(sw, 0, ClientSize.Width - sw, ClientSize.Height);
    }
}
