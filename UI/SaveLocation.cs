using System.Runtime.InteropServices;
using System.Text.Json;

namespace GravadorTela.UI;

/// <summary>Preferências salvas entre aberturas do programa.</summary>
internal sealed class AppSettings
{
    public string Folder { get; set; } = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyVideos), "Gravações");
    /// <summary>false = salvar direto na pasta; true = perguntar em qual subpasta salvar.</summary>
    public bool AskSubfolder { get; set; }
    /// <summary>Posição da barra compacta e se o programa abre direto nela.</summary>
    public int? CompactX { get; set; }
    public int? CompactY { get; set; }
    public bool StartCompact { get; set; }
    /// <summary>Último modo usado: gravar uma janela (true) ou a tela inteira (false).</summary>
    public bool WindowMode { get; set; }
    /// <summary>Durante a gravação, esconde tudo e deixa só o ícone perto do relógio.</summary>
    public bool HideWhileRecording { get; set; }
    /// <summary>Bolinha flutuante de pausa durante a gravação (e onde ela fica).</summary>
    public bool ShowBubble { get; set; } = true;
    public bool HighlightClicks { get; set; }
    public int WebcamSize { get; set; }
    /// <summary>Últimas escolhas da janela de legendas/transcrição.</summary>
    public int SubLanguage { get; set; }
    /// <summary>Transcrever automaticamente cada gravação ao terminar (fila em segundo plano).</summary>
    public bool AutoTranscribe { get; set; }
    /// <summary>Aba Transcrição: qualidade (0 = máxima precisão, 1 = rápida) e onde salvar.</summary>
    public int TxQuality { get; set; }
    public bool TxSameFolder { get; set; } = true;
    public string? TxFolder { get; set; }
    /// <summary>Duração escolhida para a gravação parar sozinha (minutos).</summary>
    public int AutoStopMinutes { get; set; } = 45;
    public int SubFormat { get; set; }
    public bool SubBurn { get; set; }
    public string? SubFolder { get; set; }
    public int? WebcamX { get; set; }
    public int? WebcamY { get; set; }
    public int AppsVolume { get; set; } = 100;
    public int MicVolume { get; set; } = 100;
    public bool MicNoiseReduction { get; set; } = true;
    /// <summary>Último modo: 0 = tela inteira, 1 = janela, 2 = região. Região salva (pixels relativos à tela).</summary>
    public int TargetMode { get; set; } = -1;
    public int[]? Region { get; set; }
    public string? RegionScreen { get; set; }
    public int? BubbleX { get; set; }
    public int? BubbleY { get; set; }

    private static readonly string FilePath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "GravadorTela", "config.json");
    public static AppSettings Current { get; } = Load();

    private static AppSettings Load()
    {
        try { if (File.Exists(FilePath)) return JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(FilePath)) ?? new(); }
        catch { }
        return new();
    }

    public void Save()
    {
        try { Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!); File.WriteAllText(FilePath, JsonSerializer.Serialize(this)); }
        catch { }
    }

    /// <summary>
    /// Decide o caminho final de um arquivo: direto na pasta padrão, ou pergunta a subpasta.
    /// Retorna null se o usuário cancelar.
    /// </summary>
    public static string? ResolveDestination(IWin32Window? owner, string suggestedName, string title)
    {
        var s = Current;
        Directory.CreateDirectory(s.Folder);
        if (!s.AskSubfolder) return UniquePath(Path.Combine(s.Folder, suggestedName));
        using var dlg = new SubfolderDialog(s.Folder, suggestedName, title);
        return dlg.ShowDialog(owner) == DialogResult.OK ? UniquePath(dlg.ResultPath!) : null;
    }

    public static string UniquePath(string path)
    {
        if (!File.Exists(path)) return path;
        string dir = Path.GetDirectoryName(path)!, name = Path.GetFileNameWithoutExtension(path), ext = Path.GetExtension(path);
        for (int i = 2; ; i++) { var p = Path.Combine(dir, $"{name} ({i}){ext}"); if (!File.Exists(p)) return p; }
    }
}

/// <summary>Janelinha: "em qual pasta dentro de [pasta padrão] salvar?" — com opção de criar pasta.</summary>
internal sealed class SubfolderDialog : Form
{
    [DllImport("dwmapi.dll")] private static extern int DwmSetWindowAttribute(IntPtr h, int a, ref int v, int s);

    private readonly string _root;
    private readonly ListBox _list = new() { BorderStyle = BorderStyle.None, BackColor = Theme.Bg, ForeColor = Theme.Text, Font = Theme.F(10f), IntegralHeight = false, ItemHeight = 30, DrawMode = DrawMode.OwnerDrawFixed };
    private readonly TextBox _name = new() { BorderStyle = BorderStyle.FixedSingle, BackColor = Theme.Bg, ForeColor = Theme.Text, Font = Theme.F(10f) };
    private readonly ModernButton _newFolder = new() { Text = "Nova pasta", Icon = "+", Kind = ButtonKind.Ghost };
    private readonly TextBox _newName = new() { BorderStyle = BorderStyle.FixedSingle, BackColor = Theme.Bg, ForeColor = Theme.Text, Visible = false };
    private readonly ModernButton _create = new() { Text = "Criar", Kind = ButtonKind.Primary, Visible = false };
    private readonly ModernButton _createCancel = new() { Text = "✕", Kind = ButtonKind.Ghost, Visible = false };
    private int _loadId;
    private readonly ModernButton _ok = new() { Text = "Salvar", Kind = ButtonKind.Primary };
    private readonly ModernButton _cancel = new() { Text = "Cancelar" };
    public string? ResultPath { get; private set; }

    public SubfolderDialog(string root, string fileName, string title)
    {
        _root = root;
        Text = title;
        BackColor = Theme.Card; ForeColor = Theme.Text; Font = Theme.F(9.5f);
        FormBorderStyle = FormBorderStyle.FixedDialog; MaximizeBox = MinimizeBox = false; ShowInTaskbar = false;
        StartPosition = FormStartPosition.CenterScreen;
        TopMost = true;
        AutoScaleMode = AutoScaleMode.Dpi;
        ClientSize = new Size(460, 440);

        var head = new Txt("Salvar em qual pasta?", 12f, false, FontStyle.Bold) { Location = new Point(18, 14) };
        var sub = new Txt("Dentro de: " + root, 8.5f, true) { Location = new Point(20, 42), AutoSize = false, AutoEllipsis = true, Size = new Size(420, 18) };
        _list.SetBounds(18, 68, 424, 230);
        _newFolder.SetBounds(18, 306, 130, 32);
        _newName.SetBounds(18, 309, 250, 26);
        _create.SetBounds(276, 306, 90, 32);
        _createCancel.SetBounds(372, 306, 40, 32);
        var nameLbl = new Txt("Nome do arquivo", 9f, true) { Location = new Point(18, 348) };
        _name.SetBounds(18, 368, 424, 26);
        _name.Text = Path.GetFileNameWithoutExtension(fileName);
        _cancel.SetBounds(212, 402, 110, 32);
        _ok.SetBounds(332, 402, 110, 32);
        Controls.AddRange(new Control[] { head, sub, _list, _newFolder, _newName, _create, _createCancel, nameLbl, _name, _cancel, _ok });
        Tag = Path.GetExtension(fileName);

        _list.DrawItem += DrawItem;
        _list.DoubleClick += (_, _) => Accept();
        _newFolder.Click += (_, _) => NewFolderMode(true);
        _create.Click += (_, _) => CreateFolder();
        _createCancel.Click += (_, _) => NewFolderMode(false);
        _ok.Click += (_, _) => Accept();
        _cancel.Click += (_, _) => { DialogResult = DialogResult.Cancel; Close(); };
        AcceptButton = null;
        KeyPreview = true;
        KeyDown += (_, e) =>
        {
            if (_newName.Visible)
            {
                if (e.KeyCode == Keys.Enter) { CreateFolder(); e.Handled = e.SuppressKeyPress = true; }
                if (e.KeyCode == Keys.Escape) { NewFolderMode(false); e.Handled = e.SuppressKeyPress = true; }
                return;
            }
            if (e.KeyCode == Keys.Enter) { Accept(); e.Handled = true; }
            if (e.KeyCode == Keys.Escape) { DialogResult = DialogResult.Cancel; Close(); }
        };
        LoadFolders(null);
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        int dark = 1; DwmSetWindowAttribute(Handle, 20, ref dark, 4);
        Native.HideFromCapture(Handle); // também não aparece nas gravações
    }

    private sealed record FolderItem(string Path, string Label, int Depth);

    private async void LoadFolders(string? select)
    {
        int id = ++_loadId;
        _list.Items.Clear();
        _list.Items.Add(new FolderItem(_root, "(pasta principal)  " + System.IO.Path.GetFileName(_root), 0));
        _list.Items.Add(new FolderItem(_root, "carregando pastas…", 1));
        _list.SelectedIndex = 0;
        var found = await Task.Run(() => ListFolders());
        if (id != _loadId || IsDisposed) return;
        _list.BeginUpdate();
        _list.Items.RemoveAt(1);
        foreach (var f in found) _list.Items.Add(f);
        _list.EndUpdate();
        int idx = 0;
        for (int i = 0; i < _list.Items.Count; i++) if (((FolderItem)_list.Items[i]).Path == select) idx = i;
        _list.SelectedIndex = idx;
    }

    /// <summary>Subpastas (até 3 níveis), lidas fora da tela para não travar.</summary>
    private List<FolderItem> ListFolders()
    {
        var result = new List<FolderItem>();
        void Add(string dir, int depth)
        {
            if (depth > 3 || result.Count > 2000) return;
            string[] subs;
            try { subs = Directory.GetDirectories(dir).OrderBy(d => d, StringComparer.CurrentCultureIgnoreCase).ToArray(); } catch { return; }
            foreach (var d in subs)
            {
                if ((new DirectoryInfo(d).Attributes & FileAttributes.Hidden) != 0) continue;
                result.Add(new FolderItem(d, System.IO.Path.GetFileName(d), depth));
                Add(d, depth + 1);
            }
        }
        Add(_root, 1);
        return result;
    }

    private void NewFolderMode(bool on)
    {
        _newFolder.Visible = !on;
        _newName.Visible = _create.Visible = _createCancel.Visible = on;
        if (on) { _newName.Text = "Nova pasta"; _newName.Focus(); _newName.SelectAll(); }
        else _list.Focus();
    }

    private void DrawItem(object? s, DrawItemEventArgs e)
    {
        if (e.Index < 0) return;
        var it = (FolderItem)_list.Items[e.Index];
        bool sel = (e.State & DrawItemState.Selected) != 0;
        using (var b = new SolidBrush(sel ? Theme.AccentDim : Theme.Bg)) e.Graphics.FillRectangle(b, e.Bounds);
        if (sel) using (var a = new SolidBrush(Theme.Accent)) e.Graphics.FillRectangle(a, e.Bounds.X, e.Bounds.Y + 6, 3, e.Bounds.Height - 12);
        int x = e.Bounds.X + 12 + it.Depth * 18;
        TextRenderer.DrawText(e.Graphics, (it.Depth == 0 ? "🏠  " : "📁  ") + it.Label, _list.Font, new Rectangle(x, e.Bounds.Y, e.Bounds.Width - x, e.Bounds.Height),
            sel ? Theme.Text : (it.Depth == 0 ? Theme.Muted : Theme.Text), TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
    }

    private async void CreateFolder()
    {
        var parent = ((FolderItem?)_list.SelectedItem)?.Path ?? _root;
        var name = _newName.Text;
        if (string.IsNullOrWhiteSpace(name)) return;
        foreach (var c in System.IO.Path.GetInvalidFileNameChars()) name = name.Replace(c, '_');
        var path = System.IO.Path.Combine(parent, name.Trim());
        _create.Enabled = false;
        try
        {
            await Task.Run(() => Directory.CreateDirectory(path));
            NewFolderMode(false);
            // Mostra a pasta nova na hora, selecionada, sem esperar reler tudo.
            int at = Math.Max(0, _list.SelectedIndex);
            int depth = parent == _root ? 1 : ((FolderItem)_list.Items[at]).Depth + 1;
            _list.Items.Insert(at + 1, new FolderItem(path, System.IO.Path.GetFileName(path), depth));
            _list.SelectedIndex = at + 1;
        }
        catch (Exception ex) { MessageBox.Show(this, ex.Message, Text); }
        finally { _create.Enabled = true; }
    }

    private string? Prompt(string label, string initial)
    {
        using var f = new Form
        {
            Text = "Nova pasta", BackColor = Theme.Card, ForeColor = Theme.Text, Font = Theme.F(9.5f), FormBorderStyle = FormBorderStyle.FixedDialog,
            MaximizeBox = false, MinimizeBox = false, ShowInTaskbar = false, StartPosition = FormStartPosition.CenterParent, ClientSize = new Size(340, 120), AutoScaleMode = AutoScaleMode.Dpi,
        };
        f.HandleCreated += (_, _) => { int d = 1; DwmSetWindowAttribute(f.Handle, 20, ref d, 4); Native.HideFromCapture(f.Handle); };
        var tb = new TextBox { Text = initial, BorderStyle = BorderStyle.FixedSingle, BackColor = Theme.Bg, ForeColor = Theme.Text, Bounds = new Rectangle(16, 38, 308, 26) };
        var ok = new Button { Text = "Criar", DialogResult = DialogResult.OK, Bounds = new Rectangle(234, 78, 90, 30), FlatStyle = FlatStyle.Flat, BackColor = Theme.Accent, ForeColor = Color.White };
        f.Controls.AddRange(new Control[] { new Txt(label) { Location = new Point(14, 12) }, tb, ok });
        f.AcceptButton = ok;
        tb.SelectAll();
        return f.ShowDialog(this) == DialogResult.OK ? tb.Text : null;
    }

    private void Accept()
    {
        var folder = ((FolderItem?)_list.SelectedItem)?.Path ?? _root;
        var name = _name.Text.Trim();
        if (name.Length == 0) { _name.Focus(); return; }
        foreach (var c in System.IO.Path.GetInvalidFileNameChars()) name = name.Replace(c, '_');
        ResultPath = System.IO.Path.Combine(folder, name + (string)Tag!);
        DialogResult = DialogResult.OK;
        Close();
    }
}
