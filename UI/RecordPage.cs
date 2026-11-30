using System.Diagnostics;

namespace GravadorTela.UI;

/// <summary>Página "Gravar": escolha da tela, áudio, qualidade e o botão de gravação.</summary>
internal sealed class RecordPage : UserControl
{
    private readonly Card _screenCard = new() { Title = "O que gravar" };
    private readonly Segmented _target = new() { Items = new[] { "🖥  Tela inteira", "🪟  Janela", "⬚  Região" } };
    private readonly ModernButton _pickRegion = new() { Text = "Escolher região", Icon = "⬚", Kind = ButtonKind.Ghost };
    private readonly MonitorPicker _picker = new();
    private readonly WindowPicker _windows = new() { EmptyText = "Nenhuma janela aberta para gravar" };
    private readonly Txt _targetHint = new("", 8.5f, true) { AutoSize = false, AutoEllipsis = true };
    private readonly Card _audioCard = new() { Title = "Áudio" };
    private readonly Segmented _audioMode = new() { Items = new[] { "Apps desta tela", "Escolher apps", "Todo o PC", "Sem áudio" } };
    private readonly Txt _audioHint = new("", 9f, true);
    private readonly FlowLayoutPanel _chips = new() { BackColor = Color.Transparent, AutoScroll = true, WrapContents = true };
    private readonly AppChecklist _apps = new();
    private readonly ToggleSwitch _silent = new() { Text = "Som só na gravação", Description = "Você não ouve os apps gravados" };
    private readonly ComboBox _silentDevice = new() { DropDownStyle = ComboBoxStyle.DropDownList, FlatStyle = FlatStyle.Flat, BackColor = Theme.Bg, ForeColor = Theme.Text };
    private readonly LinkLabel _cableLink = new() { Text = "Instalar VB-CABLE (grátis)", AutoSize = true, LinkColor = Theme.Accent, ActiveLinkColor = Theme.Accent, BackColor = Color.Transparent, Visible = false };
    private readonly ToggleSwitch _mic = new() { Text = "Microfone", Description = "Inclui a sua voz na gravação" };
    private readonly ToggleSwitch _noise = new() { Text = "Reduzir ruído", Description = "tira chiado e barulho de fundo" };
    private readonly Slider _appsVol = new() { Text = "Volume dos apps" };
    private readonly Slider _micVol = new() { Text = "Volume do microfone" };

    private readonly Card _videoCard = new() { Title = "Vídeo" };
    private readonly Segmented _resolution = new() { Items = new[] { "Nativa", "4K", "1440p", "1080p", "720p" } };
    private readonly Segmented _fps = new() { Items = new[] { "30 FPS", "60 FPS" } };
    private readonly ToggleSwitch _cursor = new() { Text = "Mouse", Description = "no vídeo" };
    private readonly ToggleSwitch _clicks = new() { Text = "Cliques", Description = "destacar" };
    private readonly ToggleSwitch _webcam = new() { Text = "Webcam", Description = "bolinha" };
    private WebcamBubble? _cam;
    private ClickHighlighter? _clickHl;

    private readonly Card _recCard = new() { Title = "Gravação" };
    private readonly RecordButton _recBtn = new();
    private readonly Txt _time = new("00:00:00", 22f, false, FontStyle.Bold);
    private readonly Txt _status = new("Pronto para gravar · Ctrl+Alt+R", 9f, true);
    private readonly ModernButton _pause = new() { Text = "Pausar", Icon = "⏸", Kind = ButtonKind.Ghost, Enabled = false };
    private readonly Txt _autoLbl = new("Parar sozinho", 9f, true);
    private readonly Segmented _autoStop = new() { Items = new[] { "Não", "15 min", "30 min", "1 h", "2 h", "Horário", "Duração" } };
    private readonly DateTimePicker _autoDur = new() { Format = DateTimePickerFormat.Custom, CustomFormat = "H'h' mm'min'", ShowUpDown = true, Visible = false };
    private readonly ComboBox _autoTime = new() { DropDownStyle = ComboBoxStyle.DropDownList, FlatStyle = FlatStyle.Flat, BackColor = Theme.Bg, ForeColor = Theme.Text, Visible = false };
    private DateTime _recStartedAt;
    private bool _regionAsked;
    private string _recTarget = "";
    private readonly Txt _folderLbl = new("", 8.5f, true) { AutoEllipsis = true, AutoSize = false };
    private readonly ModernButton _changeFolder = new() { Text = "Alterar…", Kind = ButtonKind.Ghost };
    private readonly Segmented _saveMode = new() { Items = new[] { "Salvar direto", "Perguntar a pasta" } };
    private readonly ModernButton _openFolder = new() { Text = "Abrir pasta", Kind = ButtonKind.Ghost };
    private readonly ModernButton _editLast = new() { Text = "Editar última", Icon = "✂", Kind = ButtonKind.Primary, Enabled = false };
    private readonly ListBox _log = new() { BorderStyle = BorderStyle.None, BackColor = Theme.Card, ForeColor = Theme.Muted, Font = Theme.F(8.5f), IntegralHeight = false, SelectionMode = SelectionMode.None };

    private readonly System.Windows.Forms.Timer _uiTimer = new() { Interval = 250 };
    private readonly System.Windows.Forms.Timer _thumbTimer = new() { Interval = 2000 };
    private ScreenRecorder? _recorder;
    private bool _busy;
    private CountdownOverlay? _countdown;
    private string _folder => AppSettings.Current.Folder;
    private string? _lastFile;

    public event Action<string>? EditRequested;
    /// <summary>A gravação começou de fato / terminou (arquivo salvo).</summary>
    public event Action? RecordingStarted;
    public event Action? RecordingStopped;
    public bool IsRecording => _recorder != null;

    // ---------- Estado compartilhado com a barra compacta ----------
    /// <summary>Disparado quando a contagem começa (a janela grande pode sair da frente).</summary>
    public event Action? StartRequested;
    public bool IsCountingDown => _countdown != null;
    public bool IsBusy => _busy;
    public TimeSpan Elapsed => _recorder?.Elapsed ?? TimeSpan.Zero;
    public string StatusText => _status.Text;
    public IReadOnlyList<Screen> Screens => _picker.Screens;
    public int SelectedScreenIndex => _picker.SelectedIndex;
    public int AudioModeIndex { get => _audioMode.SelectedIndex; set { if (_recorder == null) _audioMode.SelectedIndex = value; } }
    public bool Webcam { get => _webcam.Checked; set => _webcam.Checked = value; }

    private async Task SetWebcamAsync(bool on)
    {
        if (!on) { _cam?.Close(); _cam?.Dispose(); _cam = null; return; }
        if (_cam != null) return;
        _cam = new WebcamBubble();
        _cam.CloseRequested += () => _webcam.Checked = false;
        var err = await _cam.StartAsync();
        if (err != null)
        {
            _cam.Close(); _cam.Dispose(); _cam = null;
            _webcam.Checked = false;
            AppendLog(err);
            MessageBox.Show(FindForm(), err, "Webcam", MessageBoxButtons.OK, MessageBoxIcon.Information);
        }
    }

    public bool HighlightClicks { get => _clicks.Checked; set { if (_recorder == null) _clicks.Checked = value; } }
    public bool ShowCursor { get => _cursor.Checked; set { if (_recorder == null) _cursor.Checked = value; } }
    public bool Microphone { get => _mic.Checked; set { if (_recorder == null) _mic.Checked = value; } }
    public bool SilentSound => _silent.Checked;
    public string ResolutionText => _resolution.Items[_resolution.SelectedIndex] + " · " + _fps.Items[_fps.SelectedIndex];
    public void RefreshScreens() { if (_recorder == null) _picker.RefreshScreens(); }

    // ---------- Pausa e parada automática ----------
    public bool IsPaused => _recorder?.IsPaused == true;
    public void TogglePause()
    {
        if (_recorder == null || _busy) return;
        if (_recorder.IsPaused) _recorder.Resume(); else _recorder.Pause();
        UpdateRecordingUi();
    }
    public string[] AutoStopItems => _autoStop.Items;
    public int AutoStopIndex { get => _autoStop.SelectedIndex; set => _autoStop.SelectedIndex = value; }
    /// <summary>Horários oferecidos para "parar num horário" (a cada 15 min, nas próximas 12 h).</summary>
    public IReadOnlyList<string> AutoStopTimes => _autoTime.Items.Cast<string>().ToList();
    public string? AutoStopTime { get => _autoTime.SelectedItem as string; set { if (value != null && _autoTime.Items.Contains(value)) _autoTime.SelectedItem = value; } }
    /// <summary>Texto curto: "não", "30 min", "às 21:30".</summary>
    public string AutoStopText => _autoStop.SelectedIndex switch
    {
        0 => "não",
        5 => "às " + (AutoStopTime ?? "?"),
        6 => "após " + DurText(AutoStopDuration),
        _ => _autoStop.Items[_autoStop.SelectedIndex],
    };

    /// <summary>Duração escolhida ("Duração"): de 1 minuto a 23 h 59 min.</summary>
    public TimeSpan AutoStopDuration
    {
        get => _autoDur.Value.TimeOfDay;
        set
        {
            var v = value < TimeSpan.FromMinutes(1) ? TimeSpan.FromMinutes(1) : value > new TimeSpan(23, 59, 0) ? new TimeSpan(23, 59, 0) : value;
            _autoDur.Value = DateTime.Today + v;
        }
    }
    public static string DurText(TimeSpan d) => d.Hours > 0 ? (d.Minutes > 0 ? $"{d.Hours} h {d.Minutes} min" : $"{d.Hours} h") : $"{d.Minutes} min";

    public void LoadAutoTimes()
    {
        if (_recorder != null) return;
        var keep = _autoTime.SelectedItem as string;
        var now = DateTime.Now;
        var t = now.Date.AddMinutes(Math.Ceiling((now - now.Date).TotalMinutes / 15) * 15 + 15);
        _autoTime.Items.Clear();
        for (int i = 0; i < 48; i++) _autoTime.Items.Add(t.AddMinutes(15 * i).ToString("HH:mm"));
        if (keep != null && _autoTime.Items.Contains(keep)) _autoTime.SelectedItem = keep;
        else _autoTime.SelectedIndex = 3; // daqui a ~1 h
    }

    /// <summary>Quanto falta para parar sozinho (null = sem parada automática).</summary>
    public TimeSpan? AutoStopRemaining
    {
        get
        {
            if (_recorder == null) return null;
            switch (_autoStop.SelectedIndex)
            {
                case 1: return TimeSpan.FromMinutes(15) - _recorder.Elapsed;
                case 2: return TimeSpan.FromMinutes(30) - _recorder.Elapsed;
                case 3: return TimeSpan.FromHours(1) - _recorder.Elapsed;
                case 4: return TimeSpan.FromHours(2) - _recorder.Elapsed;
                case 6: return AutoStopDuration - _recorder.Elapsed;
                case 5:
                    if (AutoStopTime == null || !TimeSpan.TryParse(AutoStopTime, out var tod)) return null;
                    var at = _recStartedAt.Date + tod;
                    if (at <= _recStartedAt) at = at.AddDays(1);
                    return at - DateTime.Now;
                default: return null;
            }
        }
    }

    /// <summary>Texto da fila de transcrição (ou null).</summary>
    public string? TranscriptionStatus => Editor.TranscriptionQueue.StatusText;

    private void UpdateRecordingUi()
    {
        bool rec = _recorder != null;
        _pause.Enabled = rec && !_busy;
        bool paused = IsPaused;
        _pause.Text = paused ? "Continuar" : "Pausar";
        _pause.Icon = paused ? "▶" : "⏸";
        if (!rec || _busy) return;
        _time.ForeColor = paused ? Theme.Muted : Theme.Red;
        var left = AutoStopRemaining;
        string auto = left is { } l ? " · para em " + (l < TimeSpan.Zero ? TimeSpan.Zero : l).ToString(@"hh\:mm\:ss") : "";
        _status.Text = paused ? $"Pausado · Ctrl+Alt+P continua{auto}" : $"Gravando {_recTarget} · Ctrl+Alt+R para parar{auto}";
    }

    // Modo janela
    public bool WindowMode { get => _target.SelectedIndex == 1; set { if (_recorder == null) _target.SelectedIndex = value ? 1 : 0; } }
    public bool RegionMode { get => _target.SelectedIndex == 2; set { if (_recorder == null) _target.SelectedIndex = value ? 2 : 0; } }
    /// <summary>Região escolhida e a tela dela (null se ainda não escolheu).</summary>
    public (Screen Screen, Rectangle Rect)? Region
    {
        get
        {
            var s = AppSettings.Current;
            if (s.Region is not [var x, var y, var w, var h]) return null;
            var scr = _picker.Screens.FirstOrDefault(sc => sc.DeviceName == s.RegionScreen) ?? _picker.SelectedScreen;
            return (scr, new Rectangle(x, y, w, h));
        }
    }
    public string? RegionLabel => Region is { } r ? $"{r.Rect.Width}×{r.Rect.Height} na tela {_picker.Screens.ToList().IndexOf(r.Screen) + 1}" : null;

    /// <summary>Abre a tela escurecida para desenhar a área a gravar.</summary>
    public void PickRegion()
    {
        if (_recorder != null) return;
        var scr = Region?.Screen ?? _picker.SelectedScreen;
        var r = RegionSelector.Pick(scr, Region?.Rect);
        if (r is { } rect)
        {
            AppSettings.Current.Region = new[] { rect.X, rect.Y, rect.Width, rect.Height };
            AppSettings.Current.RegionScreen = scr.DeviceName;
            AppSettings.Current.Save();
        }
        if (Region != null) _target.SelectedIndex = 2;
        UpdateTargetUi(); RefreshAudioPreview();
    }
    public IntPtr SelectedWindow => _windows.Selected;
    public string? SelectedWindowLabel => _windows.SelectedInfo is { } w ? $"{w.ProcessName} — {w.Title}" : null;
    public void SelectWindow(IntPtr hwnd)
    {
        if (_recorder != null) return;
        _target.SelectedIndex = 1;
        _windows.Reload();
        _windows.Selected = hwnd;
        UpdateTargetUi(); RefreshAudioPreview();
    }
    public IReadOnlyCollection<uint> CheckedApps => _apps.CheckedPids;
    public void SetCheckedApps(IEnumerable<uint> pids) { if (_recorder == null) _apps.Reload(pids); }
    private sealed record DevItem(string Id, string Name) { public override string ToString() => Name; }

    public RecordPage()
    {
        BackColor = Theme.Bg;
        DoubleBuffered = true;

        _screenCard.Controls.AddRange(new Control[] { _target, _picker, _windows, _targetHint, _pickRegion });
        _target.SelectedIndex = AppSettings.Current.TargetMode is >= 0 and <= 2 ? AppSettings.Current.TargetMode : AppSettings.Current.WindowMode ? 1 : 0;
        _pickRegion.Click += (_, _) => PickRegion();
        // Escolher "Região" sem nenhuma salva já abre a seleção.
        _target.MouseClick += (_, _) => { if (RegionMode && _recorder == null && (Region == null || !_regionAsked)) { _regionAsked = true; if (Region == null) PickRegion(); } };
        if (WindowMode) _windows.Reload();
        _target.SelectedIndexChanged += (_, _) => { AppSettings.Current.WindowMode = WindowMode; AppSettings.Current.TargetMode = _target.SelectedIndex; AppSettings.Current.Save(); if (WindowMode) _windows.Reload(); UpdateTargetUi(); UpdateAudioUi(); RefreshAudioPreview(); };
        _windows.WindowSelected += _ => { UpdateTargetUi(); RefreshAudioPreview(); };
        _audioCard.Controls.AddRange(new Control[] { _audioMode, _audioHint, _chips, _apps, _silent, _silentDevice, _cableLink, _appsVol, _mic, _noise, _micVol });
        var st = AppSettings.Current;
        _appsVol.Value = st.AppsVolume; _micVol.Value = st.MicVolume; _noise.Checked = st.MicNoiseReduction;
        _appsVol.ValueChanged += (_, _) => { st.AppsVolume = _appsVol.Value; _recorder?.SetVolumes(_appsVol.Value / 100f, _micVol.Value / 100f); };
        _micVol.ValueChanged += (_, _) => { st.MicVolume = _micVol.Value; _recorder?.SetVolumes(_appsVol.Value / 100f, _micVol.Value / 100f); };
        _appsVol.MouseUp += (_, _) => st.Save();
        _micVol.MouseUp += (_, _) => st.Save();
        _noise.CheckedChanged += (_, _) => { st.MicNoiseReduction = _noise.Checked; st.Save(); };
        void MicUi() { _noise.Enabled = _mic.Checked && _recorder == null; _micVol.Enabled = _mic.Checked; }
        _mic.CheckedChanged += (_, _) => MicUi();
        MicUi();
        _videoCard.Controls.AddRange(new Control[] { new Txt("Resolução", 9f, true), _resolution, new Txt("Quadros por segundo", 9f, true), _fps, _cursor, _clicks, _webcam });
        new ToolTip().SetToolTip(_webcam, "Mostra a sua webcam numa bolinha na tela (arraste para posicionar). Ela entra no vídeo.");
        _webcam.CheckedChanged += async (_, _) => await SetWebcamAsync(_webcam.Checked);
        _clicks.Checked = AppSettings.Current.HighlightClicks;
        _clicks.CheckedChanged += (_, _) => { AppSettings.Current.HighlightClicks = _clicks.Checked; AppSettings.Current.Save(); };
        _recCard.Controls.AddRange(new Control[] { _recBtn, _time, _status, _pause, _autoLbl, _autoStop, _autoTime, _autoDur, _folderLbl, _changeFolder, _saveMode, _openFolder, _editLast, _log });
        Controls.AddRange(new Control[] { _screenCard, _audioCard, _videoCard, _recCard });

        _resolution.SelectedIndex = 3; // 1080p
        _folderLbl.Text = "Pasta padrão: " + _folder;
        _saveMode.SelectedIndex = AppSettings.Current.AskSubfolder ? 1 : 0;
        _saveMode.SelectedIndexChanged += (_, _) => { AppSettings.Current.AskSubfolder = _saveMode.SelectedIndex == 1; AppSettings.Current.Save(); };

        _picker.SelectionChanged += (_, _) => { UpdateTargetUi(); RefreshAudioPreview(); };
        _audioMode.SelectedIndexChanged += (_, _) => { UpdateAudioUi(); RefreshAudioPreview(); };
        _silent.CheckedChanged += (_, _) => { if (_silent.Checked) LoadSilentDevices(); UpdateAudioUi(); };
        _cableLink.LinkClicked += (_, _) =>
        {
            if (_defaultIsVirtual)
            {
                // Abre Configurações → Som para escolher os alto-falantes/fones como saída padrão.
                Process.Start(new ProcessStartInfo("ms-settings:sound") { UseShellExecute = true });
                _status.Text = "Escolha seus alto-falantes ou fones em \"Saída\" e ligue a opção de novo.";
                _silent.Checked = false;
            }
            else Process.Start(new ProcessStartInfo("https://vb-audio.com/Cable/") { UseShellExecute = true });
        };
        _recBtn.Click += async (_, _) => await ToggleAsync();
        _pause.Click += (_, _) => TogglePause();
        LoadAutoTimes();
        _autoDur.MinDate = DateTime.Today; _autoDur.MaxDate = DateTime.Today.AddMinutes(23 * 60 + 59);
        AutoStopDuration = TimeSpan.FromMinutes(Math.Max(1, AppSettings.Current.AutoStopMinutes));
        _autoDur.ValueChanged += (_, _) =>
        {
            AppSettings.Current.AutoStopMinutes = (int)AutoStopDuration.TotalMinutes; AppSettings.Current.Save();
            UpdateRecordingUi();
        };
        new ToolTip().SetToolTip(_autoDur, "Por quanto tempo gravar (horas e minutos). Use as setas ou digite.");
        _autoStop.SelectedIndexChanged += (_, _) =>
        {
            if (_autoStop.SelectedIndex == 5) LoadAutoTimes();
            _autoTime.Visible = _autoStop.SelectedIndex == 5;
            _autoDur.Visible = _autoStop.SelectedIndex == 6;
            PerformLayout();
            UpdateRecordingUi();
        };
        _changeFolder.Click += (_, _) =>
        {
            using var dlg = new FolderBrowserDialog { SelectedPath = _folder };
            if (dlg.ShowDialog(this) == DialogResult.OK)
            {
                AppSettings.Current.Folder = dlg.SelectedPath; AppSettings.Current.Save();
                _folderLbl.Text = "Pasta padrão: " + _folder;
            }
        };
        _openFolder.Click += (_, _) =>
        {
            Directory.CreateDirectory(_folder);
            Process.Start(new ProcessStartInfo("explorer.exe", _lastFile != null ? $"/select,\"{_lastFile}\"" : $"\"{_folder}\"") { UseShellExecute = true });
        };
        _editLast.Click += (_, _) => { if (_lastFile != null) EditRequested?.Invoke(_lastFile); };

        _uiTimer.Tick += (_, _) =>
        {
            if (_recorder == null) return;
            _time.Text = _recorder.Elapsed.ToString(@"hh\:mm\:ss");
            UpdateRecordingUi();
            // Parada automática (tempo de gravação, sem contar pausas, ou horário do relógio).
            if (!_busy && AutoStopRemaining is { } left && left <= TimeSpan.Zero)
            {
                AppendLog("Parada automática: " + AutoStopText);
                _ = ToggleAsync();
            }
        };
        _uiTimer.Start();
        _thumbTimer.Tick += (_, _) =>
        {
            if (!Visible) return;
            if (WindowMode) { if (_recorder == null) _windows.Reload(); }
            else _picker.RefreshThumbnails();
            if (_recorder == null)
            {
                if (Mode == AudioMode.SelectedApps) _apps.Reload();
                RefreshAudioPreview();
            }
        };
        _thumbTimer.Start();

        UpdateTargetUi();
        UpdateAudioUi();
        RefreshAudioPreview();
    }

    private void UpdateTargetUi()
    {
        bool win = WindowMode;
        _picker.Visible = !win;
        _windows.Visible = win;
        _pickRegion.Visible = RegionMode;
        _targetHint.Text = win
            ? (_windows.SelectedInfo is { } w ? $"Grava só esta janela, mesmo com outras na frente: {w.ProcessName}" : "Clique na janela que você quer gravar")
            : RegionMode ? (RegionLabel is { } rl ? $"Grava só a área de {rl}" : "Clique em \"Escolher região\" e arraste na tela")
            : $"Tela {_picker.SelectedIndex + 1} inteira: grava o que estiver na frente · Ctrl+Alt+1, 2, 3…";
        var items = _audioMode.Items.ToArray();
        items[0] = win ? "App da janela" : "Apps desta tela";
        if (!items.SequenceEqual(_audioMode.Items)) _audioMode.Items = items;
    }

    private int D(int v) => (int)Math.Round(v * DeviceDpi / 96.0);

    protected override void OnLayout(LayoutEventArgs e)
    {
        base.OnLayout(e);
        int pad = D(20), gap = D(16);
        int leftW = (int)((Width - 2 * pad - gap) * 0.58);
        int rightW = Width - 2 * pad - gap - leftW;
        int x2 = pad + leftW + gap;

        _screenCard.SetBounds(pad, pad, leftW, D(250));
        _target.SetBounds(leftW - D(16) - D(330), D(10), D(330), D(32));
        _picker.SetBounds(D(16), D(50), leftW - D(32), D(250) - D(84));
        _windows.SetBounds(D(10), D(50), leftW - D(20), D(250) - D(84));
        _targetHint.SetBounds(D(16), D(250) - D(30), leftW - D(32) - (RegionMode ? D(160) : 0), D(20));
        _pickRegion.SetBounds(leftW - D(16) - D(150), D(250) - D(36), D(150), D(30));

        int ay = pad + D(250) + gap;
        _audioCard.SetBounds(pad, ay, leftW, Height - ay - pad);
        int iw = leftW - D(32), y = D(48);
        _audioMode.SetBounds(D(16), y, iw, D(36)); y += D(46);
        _audioHint.Location = new Point(D(16), y); y += D(24);
        int listH = Math.Max(D(60), _audioCard.Height - y - D(222));
        _chips.SetBounds(D(14), y, iw, listH);
        _apps.SetBounds(D(16), y, iw, listH);
        y += listH + D(8);
        _silent.SetBounds(D(16), y, iw - D(170), D(44));
        _silentDevice.SetBounds(D(16) + iw - D(165), y + D(9), D(165), D(26));
        _cableLink.Location = new Point(D(16) + iw - _cableLink.PreferredWidth, y + D(13));
        y += D(48);
        _appsVol.SetBounds(D(16), y, iw, D(30)); y += D(38);
        _mic.SetBounds(D(16), y, iw / 2 - D(4), D(44));
        _noise.SetBounds(D(16) + iw / 2 + D(4), y, iw / 2 - D(4), D(44)); y += D(48);
        _micVol.SetBounds(D(16), y, iw, D(30));

        _videoCard.SetBounds(x2, pad, rightW, D(250));
        var vc = _videoCard.Controls;
        int vw = rightW - D(32);
        vc[0].Location = new Point(D(16), D(46));
        _resolution.SetBounds(D(16), D(68), vw, D(36));
        vc[2].Location = new Point(D(16), D(114));
        _fps.SetBounds(D(16), D(136), vw, D(36));
        int third = (vw - D(16)) / 3;
        _cursor.SetBounds(D(16), D(186), third, D(44));
        _clicks.SetBounds(D(16) + third + D(8), D(186), third, D(44));
        _webcam.SetBounds(D(16) + 2 * (third + D(8)), D(186), third, D(44));

        _recCard.SetBounds(x2, ay, rightW, Height - ay - pad);
        _recBtn.SetBounds(D(16), D(46), D(84), D(84));
        _time.Location = new Point(D(110), D(54));
        _status.Location = new Point(D(113), D(98));
        _pause.SetBounds(D(16) + vw - D(120), D(58), D(120), D(34));
        _autoLbl.Location = new Point(D(16), D(142));
        bool timeVisible = _autoStop.SelectedIndex == 5;
        _autoStop.SetBounds(D(16), D(164), _autoDur.Visible ? vw - D(118) : timeVisible ? vw - D(92) : vw, D(34));
        _autoTime.SetBounds(D(16) + vw - D(84), D(169), D(84), D(26));
        _autoDur.SetBounds(D(16) + vw - D(110), D(169), D(110), D(26));
        int y0 = D(72);
        _folderLbl.SetBounds(D(16), y0 + D(142), vw - D(96), D(20));
        _changeFolder.SetBounds(D(16) + vw - D(90), y0 + D(136), D(90), D(30));
        _saveMode.SetBounds(D(16), y0 + D(172), vw, D(34));
        _openFolder.SetBounds(D(16), y0 + D(216), D(110), D(32));
        _editLast.SetBounds(D(16) + vw - D(140), y0 + D(216), D(140), D(32));
        _log.SetBounds(D(16), y0 + D(260), vw, Math.Max(D(20), _recCard.Height - y0 - D(274)));
    }

    // ---------- Áudio ----------
    private AudioMode Mode => _audioMode.SelectedIndex switch { 0 => AudioMode.MonitorApps, 1 => AudioMode.SelectedApps, 2 => AudioMode.System, _ => AudioMode.None };

    private void UpdateAudioUi()
    {
        var m = Mode;
        _apps.Visible = m == AudioMode.SelectedApps;
        _chips.Visible = m != AudioMode.SelectedApps;
        bool appMode = m is AudioMode.MonitorApps or AudioMode.SelectedApps;
        _silent.Enabled = appMode && _recorder == null;
        if (!appMode) _silent.Checked = false;
        bool hasDevice = _silentDevice.Items.Count > 0 && !_defaultIsVirtual;
        _silentDevice.Visible = _silent.Checked && hasDevice;
        _cableLink.Visible = _silent.Checked && !hasDevice;
        _cableLink.Text = _defaultIsVirtual ? "⚠ Saída padrão é o cabo virtual — trocar" : "Instalar VB-CABLE (grátis)";
        PerformLayout();
        _audioHint.Text = m switch
        {
            AudioMode.MonitorApps => WindowMode ? "Será gravado só o som do app da janela escolhida:" : "Será gravado o som destes apps (atualiza sozinho se você mover janelas):",
            AudioMode.SelectedApps => "Toque nos apps cujo som vai para a gravação:",
            AudioMode.System => "Todo o som do computador será gravado.",
            _ => "Nenhum som do computador será gravado.",
        };
        if (m == AudioMode.SelectedApps) _apps.Reload();
    }

    private bool _defaultIsVirtual;

    private void LoadSilentDevices()
    {
        _silentDevice.Items.Clear();
        var outputs = AudioRouter.ListOutputs();
        var defId = new NAudio.CoreAudioApi.MMDeviceEnumerator().GetDefaultAudioEndpoint(NAudio.CoreAudioApi.DataFlow.Render, NAudio.CoreAudioApi.Role.Multimedia).ID;
        // Se a saída padrão do Windows for o próprio cabo virtual, você não ouviria nada: avisa e pede para trocar.
        _defaultIsVirtual = outputs.Any(d => d.Id == defId && d.Virtual);
        foreach (var d in outputs.Where(d => d.Id != defId).OrderByDescending(d => d.Virtual).ThenByDescending(d => d.Name.StartsWith("CABLE Input")))
            _silentDevice.Items.Add(new DevItem(d.Id, d.Name));
        if (_silentDevice.Items.Count > 0) _silentDevice.SelectedIndex = 0;
    }

    private void RefreshAudioPreview()
    {
        if (Mode == AudioMode.SelectedApps) return;
        var names = Mode != AudioMode.MonitorApps ? new List<string>()
            : WindowMode ? (_windows.SelectedInfo is { } w ? new List<string> { w.ProcessName } : new List<string>())
            : Native.GetVisibleWindows(Native.MonitorHandleFor(_picker.SelectedScreen)).Select(w => w.ProcessName).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (Mode == AudioMode.System) names.Add("Todo o PC");
        var current = _chips.Controls.Cast<Control>().Select(c => c.Text).ToList();
        if (current.SequenceEqual(names)) return;
        _chips.SuspendLayout();
        foreach (Control c in _chips.Controls) c.Dispose();
        _chips.Controls.Clear();
        foreach (var n in names) _chips.Controls.Add(new Chip(n));
        if (names.Count == 0 && Mode == AudioMode.MonitorApps)
            _chips.Controls.Add(new Txt(WindowMode ? "Escolha uma janela acima" : "Nenhum app aberto nesta tela", 9f, true) { Margin = new Padding(4) });
        _chips.ResumeLayout();
    }

    // ---------- Gravação ----------
    public void SelectScreen(int index) { if (_recorder == null) _picker.Select(index); }

    public async Task ToggleAsync()
    {
        if (_countdown != null) { _countdown.Cancel(); return; } // clicar de novo cancela a contagem
        if (_busy) return;
        _busy = true; _recBtn.Enabled = false;
        try { if (_recorder == null) await StartAsync(); else await StopAsync(); }
        finally { _busy = false; _recBtn.Enabled = true; }
    }

    private void AppendLog(string msg)
    {
        if (InvokeRequired) { BeginInvoke(() => AppendLog(msg)); return; }
        if (Environment.GetEnvironmentVariable("GRAVADOR_LOG") is { Length: > 0 } lf)
            try { File.AppendAllText(lf, $"{DateTime.Now:HH:mm:ss.fff}  {msg}  (rec={_recorder?.Elapsed:hh\\:mm\\:ss\\.f})\r\n"); } catch { }
        _log.Items.Add($"{DateTime.Now:HH:mm:ss}  {msg}");
        _log.TopIndex = Math.Max(0, _log.Items.Count - 1);
    }

    private void SetEditing(bool enabled)
    {
        foreach (Control c in new Control[] { _target, _pickRegion, _picker, _windows, _audioMode, _apps, _mic, _noise, _resolution, _fps, _cursor, _changeFolder, _saveMode, _silentDevice })
            c.Enabled = enabled;
        _noise.Enabled = enabled && _mic.Checked;
        UpdateAudioUi();
    }

    private async Task StartAsync()
    {
        if (WindowMode && (_windows.Selected == IntPtr.Zero || !Native.IsWindow(_windows.Selected)))
        {
            _status.Text = "Escolha a janela que você quer gravar.";
            return;
        }
        if (RegionMode && Region == null) { PickRegion(); if (Region == null) { _status.Text = "Escolha a região que você quer gravar."; return; } }
        if (Mode == AudioMode.SelectedApps && _apps.CheckedPids.Count == 0)
        {
            _status.Text = "Marque pelo menos um app na lista de áudio.";
            return;
        }
        if (_silent.Checked && (_silentDevice.SelectedItem == null || _defaultIsVirtual))
        {
            _status.Text = "Instale um cabo de áudio virtual para usar \"Som só na gravação\".";
            return;
        }
        // Contagem regressiva de 3 s na tela que será gravada.
        _status.Text = "Começando em 3 s… (Esc ou clique para cancelar)";
        var region = RegionMode ? Region : null;
        var countdownScreen = WindowMode ? Screen.FromHandle(_windows.Selected) : region?.Screen ?? _picker.SelectedScreen;
        string targetName = WindowMode ? $"a janela {_windows.SelectedInfo?.ProcessName}" : region != null ? "a região" : $"a tela {_picker.SelectedIndex + 1}";
        _countdown = new CountdownOverlay(countdownScreen);
        StartRequested?.Invoke();
        _recBtn.Enabled = true;

        Directory.CreateDirectory(_folder);
        var opt = new RecorderOptions
        {
            StartPaused = true,
            Monitor = Native.MonitorHandleFor(region?.Screen ?? _picker.SelectedScreen),
            Region = region?.Rect,
            Window = WindowMode ? _windows.Selected : IntPtr.Zero,
            OutputFile = Path.Combine(_folder, $"Gravação {DateTime.Now:yyyy-MM-dd HH-mm-ss}.mp4"),
            ShowCursor = _cursor.Checked,
            Fps = _fps.SelectedIndex == 1 ? 60 : 30,
            OutputHeight = _resolution.SelectedIndex switch { 1 => 2160, 2 => 1440, 3 => 1080, 4 => 720, _ => 0 },
            Audio = Mode,
            SelectedPids = _apps.CheckedPids.ToList(),
            Microphone = _mic.Checked,
            AppsVolume = _appsVol.Value / 100f,
            MicVolume = _micVol.Value / 100f,
            MicNoiseReduction = _noise.Checked,
            SilentDeviceId = _silent.Checked ? ((DevItem)_silentDevice.SelectedItem!).Id : null,
        };
        var rec = new ScreenRecorder(opt);
        rec.Log += AppendLog;
        SetEditing(false);
        // O gravador (captura, codificador, troca para o VB-CABLE) se prepara DURANTE a contagem;
        // no "0" ele só solta o relógio, então a gravação começa na hora.
        var prepare = rec.StartAsync();
        bool go = await _countdown.RunAsync(3);
        _countdown = null;
        if (!go)
        {
            _status.Text = "Contagem cancelada.";
            try { await prepare; await rec.StopAsync(); } catch { }
            await rec.DisposeAsync();
            try { if (rec.OutputPath != null) File.Delete(rec.OutputPath); } catch { }
            SetEditing(true);
            return;
        }
        _recBtn.Enabled = false;
        try
        {
            if (!prepare.IsCompleted) _status.Text = "Iniciando…";
            await prepare;
            rec.Resume();
            _recorder = rec;
            _recStartedAt = DateTime.Now;
            _recTarget = targetName;
            _recBtn.Recording = true;
            _time.ForeColor = Theme.Red;
            UpdateRecordingUi();
            UpdateAudioUi();
            if (_clicks.Checked) _clickHl = new ClickHighlighter();
            RecordingStarted?.Invoke();
        }
        catch (Exception ex)
        {
            AppendLog("Não foi possível iniciar: " + ex.Message);
            _status.Text = "Falha ao iniciar a gravação.";
            await rec.DisposeAsync();
            SetEditing(true);
        }
    }

    private async Task StopAsync()
    {
        var rec = _recorder!;
        _status.Text = "Finalizando o arquivo…";
        _pause.Enabled = false;
        _clickHl?.Dispose(); _clickHl = null;
        await rec.StopAsync();
        await rec.DisposeAsync();
        _recorder = null;
        UpdateRecordingUi();
        _recBtn.Recording = false;
        _time.ForeColor = Theme.Text;
        _lastFile = rec.OutputPath;
        // "Perguntar a pasta": pergunta em qual subpasta guardar (cancelar = fica na pasta padrão).
        if (_lastFile != null && AppSettings.Current.AskSubfolder)
        {
            var dest = AppSettings.ResolveDestination(FindForm(), Path.GetFileName(_lastFile), "Salvar gravação");
            if (dest != null && !string.Equals(Path.GetFullPath(dest), Path.GetFullPath(_lastFile), StringComparison.OrdinalIgnoreCase))
            {
                try { File.Move(_lastFile, dest); _lastFile = dest; }
                catch (Exception ex) { AppendLog("Não consegui mover: " + ex.Message); }
            }
        }
        _editLast.Enabled = _lastFile != null;
        AppendLog("Salvo: " + _lastFile);
        // Aba Transcrição: "Transcrever cada gravação" põe o vídeo na fila.
        if (_lastFile != null && TranscriptionPage.AutoEnqueue(_lastFile))
            AppendLog("Transcrição na fila: " + Path.GetFileName(_lastFile));
        _status.Text = "Gravação salva ✓";
        SetEditing(true);
        RecordingStopped?.Invoke();
    }

    public async Task StopIfRecordingAsync() { if (_recorder != null) await StopAsync(); }
}

/// <summary>Etiqueta arredondada com o nome de um app.</summary>
internal sealed class Chip : SmoothControl
{
    public Chip(string text)
    {
        Text = text; Font = Theme.F(9f);
        var sz = TextRenderer.MeasureText(text, Font);
        Size = new Size(sz.Width + 34, sz.Height + 12);
        Margin = new Padding(3);
    }
    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics; Theme.Hq(g);
        using var path = Theme.Round(new RectangleF(0, 0, Width - 1, Height - 1), (Height - 1) / 2f);
        using (var b = new SolidBrush(Theme.AccentDim)) g.FillPath(b, path);
        using (var d = new SolidBrush(Theme.Green)) g.FillEllipse(d, 10, Height / 2f - 4, 8, 8);
        TextRenderer.DrawText(g, Text, Font, new Rectangle(22, 0, Width - 22, Height), Theme.Text, TextFormatFlags.VerticalCenter);
    }
}
