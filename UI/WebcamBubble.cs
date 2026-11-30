using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using Windows.Media.Capture;
using Windows.Media.Capture.Frames;
using Windows.Media.MediaProperties;

namespace GravadorTela.UI;

/// <summary>
/// Webcam numa bolinha redonda, sempre por cima, arrastável. Ela APARECE na gravação
/// (fica na tela, como no Loom). Botão direito: tamanho e fechar.
/// </summary>
internal sealed class WebcamBubble : Form
{
    private MediaCapture? _capture;
    private MediaFrameReader? _reader;
    private Bitmap? _frame;
    private readonly object _lock = new();
    private readonly System.Windows.Forms.Timer _timer = new() { Interval = 33 };
    private bool _down, _dragging;
    private Point _downScreen, _downLoc;
    private int _size;

    public event Action? CloseRequested;
    public int FrameCount { get; private set; }
    public Size LastSize { get; private set; }

    public WebcamBubble()
    {
        FormBorderStyle = FormBorderStyle.None; ShowInTaskbar = false; StartPosition = FormStartPosition.Manual; TopMost = true;
        Cursor = Cursors.SizeAll;
        SetSizeLogical(AppSettings.Current.WebcamSize is >= 120 and <= 400 ? AppSettings.Current.WebcamSize : 200);
        var s = AppSettings.Current;
        var wa = Screen.PrimaryScreen!.WorkingArea;
        var pos = s.WebcamX.HasValue && s.WebcamY.HasValue ? new Point(s.WebcamX.Value, s.WebcamY.Value) : new Point(wa.Left + 30, wa.Bottom - _size - 30);
        if (!Screen.AllScreens.Any(sc => sc.WorkingArea.IntersectsWith(new Rectangle(pos, Size)))) pos = new Point(wa.Left + 30, wa.Bottom - _size - 30);
        Location = pos;
        _timer.Tick += (_, _) => Render();
    }

    private void SetSizeLogical(int logical)
    {
        _size = (int)Math.Round(logical * DeviceDpi / 96.0);
        Size = new Size(_size, _size);
    }

    protected override bool ShowWithoutActivation => true;
    protected override CreateParams CreateParams
    {
        get { var cp = base.CreateParams; cp.ExStyle |= 0x80000 | 0x80 | 0x8 | 0x08000000; return cp; }
    }

    /// <summary>Liga a câmera. Devolve uma mensagem de erro (ou null se deu certo).</summary>
    public async Task<string?> StartAsync()
    {
        try
        {
            var groups = await MediaFrameSourceGroup.FindAllAsync();
            var pick = groups.Select(g => (g, info: g.SourceInfos.FirstOrDefault(i => i.SourceKind == MediaFrameSourceKind.Color)))
                             .FirstOrDefault(x => x.info != null);
            if (pick.g == null) return "Nenhuma webcam encontrada.";
            _capture = new MediaCapture();
            await _capture.InitializeAsync(new MediaCaptureInitializationSettings
            {
                SourceGroup = pick.g, SharingMode = MediaCaptureSharingMode.SharedReadOnly,
                MemoryPreference = MediaCaptureMemoryPreference.Cpu, StreamingCaptureMode = StreamingCaptureMode.Video,
            });
            var source = _capture.FrameSources[pick.info!.Id];
            _reader = await _capture.CreateFrameReaderAsync(source, MediaEncodingSubtypes.Bgra8);
            _reader.AcquisitionMode = MediaFrameReaderAcquisitionMode.Realtime;
            _reader.FrameArrived += OnFrame;
            var st = await _reader.StartAsync();
            if (st != MediaFrameReaderStartStatus.Success) return "Não foi possível ligar a webcam (" + st + "). Ela pode estar em uso por outro app.";
            Show();
            Render();
            _timer.Start();
            return null;
        }
        catch (UnauthorizedAccessException)
        {
            return "O Windows bloqueou a câmera. Em Configurações → Privacidade → Câmera, ligue \"Permitir que aplicativos da área de trabalho acessem a câmera\".";
        }
        catch (Exception ex) { return "Erro na webcam: " + ex.Message; }
    }

    private void OnFrame(MediaFrameReader sender, MediaFrameArrivedEventArgs args)
    {
        using var fr = sender.TryAcquireLatestFrame();
        var sb = fr?.VideoMediaFrame?.SoftwareBitmap;
        if (sb == null) return;
        using var bgra = Windows.Graphics.Imaging.SoftwareBitmap.Convert(sb, Windows.Graphics.Imaging.BitmapPixelFormat.Bgra8, Windows.Graphics.Imaging.BitmapAlphaMode.Ignore);
        var bytes = new byte[bgra.PixelWidth * bgra.PixelHeight * 4];
        bgra.CopyToBuffer(System.Runtime.InteropServices.WindowsRuntime.WindowsRuntimeBufferExtensions.AsBuffer(bytes));
        var bmp = new Bitmap(bgra.PixelWidth, bgra.PixelHeight, PixelFormat.Format32bppRgb);
        var data = bmp.LockBits(new Rectangle(0, 0, bmp.Width, bmp.Height), ImageLockMode.WriteOnly, PixelFormat.Format32bppRgb);
        for (int y = 0; y < bmp.Height; y++) Marshal.Copy(bytes, y * bmp.Width * 4, data.Scan0 + y * data.Stride, bmp.Width * 4);
        bmp.UnlockBits(data);
        lock (_lock) { _frame?.Dispose(); _frame = bmp; FrameCount++; LastSize = bmp.Size; }
    }

    private void Render()
    {
        if (!IsHandleCreated) return;
        int s = _size;
        using var bmp = new Bitmap(s, s, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(bmp))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.InterpolationMode = InterpolationMode.HighQualityBilinear;
            g.Clear(Color.Transparent);
            float m = s * 0.04f;
            var circle = new RectangleF(m, m, s - 2 * m, s - 2 * m);
            using (var sh = new SolidBrush(Color.FromArgb(60, 0, 0, 0))) g.FillEllipse(sh, circle.X, circle.Y + m * 0.6f, circle.Width, circle.Height);
            using var path = new GraphicsPath(); path.AddEllipse(circle);
            lock (_lock)
            {
                if (_frame != null)
                {
                    // Recorta o centro em quadrado e espelha (como um espelho).
                    int side = Math.Min(_frame.Width, _frame.Height);
                    var src = new Rectangle((_frame.Width - side) / 2, (_frame.Height - side) / 2, side, side);
                    g.SetClip(path);
                    g.DrawImage(_frame, new RectangleF(circle.Right, circle.Top, -circle.Width, circle.Height), src, GraphicsUnit.Pixel);
                    g.ResetClip();
                }
                else using (var b = new SolidBrush(Color.FromArgb(240, 30, 34, 44))) g.FillPath(b, path);
            }
            if (_frame == null) TextRenderer.DrawText(g, "Ligando a câmera…", Theme.F(9f), Rectangle.Round(circle), Color.White, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
            using var ring = new Pen(Color.FromArgb(235, 255, 255, 255), Math.Max(2f, s * 0.018f));
            g.DrawEllipse(ring, circle);
        }
        Layered.Apply(Handle, Location, bmp);
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        if (e.Button == MouseButtons.Left) { _down = true; _dragging = false; _downScreen = Cursor.Position; _downLoc = Location; }
        base.OnMouseDown(e);
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        if (_down)
        {
            var p = Cursor.Position;
            int dx = p.X - _downScreen.X, dy = p.Y - _downScreen.Y;
            if (!_dragging && Math.Abs(dx) + Math.Abs(dy) > 3) _dragging = true;
            if (_dragging) { Location = new Point(_downLoc.X + dx, _downLoc.Y + dy); Render(); }
        }
        base.OnMouseMove(e);
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        if (e.Button == MouseButtons.Left && _down)
        {
            _down = false;
            if (_dragging) { AppSettings.Current.WebcamX = Left; AppSettings.Current.WebcamY = Top; AppSettings.Current.Save(); }
        }
        else if (e.Button == MouseButtons.Right)
        {
            var menu = new ContextMenuStrip { Renderer = new DarkMenuRenderer(), ShowImageMargin = false, ShowCheckMargin = true, Font = Theme.F(9.5f) };
            foreach (var (label, px) in new[] { ("Pequena", 150), ("Média", 200), ("Grande", 280) })
            {
                var it = new ToolStripMenuItem(label) { Checked = AppSettings.Current.WebcamSize == px || (AppSettings.Current.WebcamSize == 0 && px == 200) };
                it.Click += (_, _) => { AppSettings.Current.WebcamSize = px; AppSettings.Current.Save(); SetSizeLogical(px); Render(); };
                menu.Items.Add(it);
            }
            menu.Items.Add(new ToolStripSeparator());
            var close = new ToolStripMenuItem("Desligar a webcam");
            close.Click += (_, _) => CloseRequested?.Invoke();
            menu.Items.Add(close);
            menu.Closed += (_, _) => BeginInvoke(menu.Dispose);
            menu.Show(Cursor.Position);
        }
        base.OnMouseUp(e);
    }

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        _timer.Stop();
        try { _reader?.StopAsync().AsTask().Wait(1000); } catch { }
        _reader?.Dispose(); _capture?.Dispose();
        lock (_lock) { _frame?.Dispose(); _frame = null; }
        base.OnFormClosed(e);
    }

    protected override void Dispose(bool disposing) { if (disposing) _timer.Dispose(); base.Dispose(disposing); }
}
