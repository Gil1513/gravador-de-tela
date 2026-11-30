using System.Drawing.Imaging;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DXGI;
using Windows.Graphics.DirectX.Direct3D11;
using Windows.Media.Core;
using Windows.Media.Playback;
using Windows.Storage;

namespace GravadorTela.Editor;

/// <summary>
/// Reprodutor para a prévia do editor: usa o MediaPlayer do Windows (com som) em modo
/// "frame server" e converte cada quadro em Bitmap para mostrar num PictureBox.
/// </summary>
internal sealed class VideoPreview : IDisposable
{
    private readonly MediaPlayer _player = new() { IsVideoFrameServerEnabled = true, AutoPlay = false };
    private ID3D11Device? _device;
    private ID3D11DeviceContext? _ctx;
    private IDirect3DDevice? _winrt;
    private ID3D11Texture2D? _target, _staging;
    private IDirect3DSurface? _targetSurface;
    private readonly object _lock = new();
    private int _w, _h;

    public event Action<Bitmap>? FrameReady;
    public event Action? Ended;
    public TimeSpan Duration { get; private set; }
    public Size VideoSize { get; private set; }
    public bool IsPlaying => _player.PlaybackSession.PlaybackState == MediaPlaybackState.Playing;
    public TimeSpan Position
    {
        get => _player.PlaybackSession.Position;
        set => _player.PlaybackSession.Position = value;
    }

    public VideoPreview()
    {
        _player.VideoFrameAvailable += (_, _) => GrabFrame();
        _player.PlaybackSession.SeekCompleted += (_, _) => GrabFrame();
        _player.MediaEnded += (_, _) => Ended?.Invoke();
    }

    public async Task OpenAsync(string path, int maxPreviewWidth = 1280)
    {
        var file = await StorageFile.GetFileFromPathAsync(Path.GetFullPath(path));
        var opened = new TaskCompletionSource<bool>();
        void ok(MediaPlayer s, object a) => opened.TrySetResult(true);
        void fail(MediaPlayer s, MediaPlayerFailedEventArgs a) => opened.TrySetException(new Exception(a.ErrorMessage));
        _player.MediaOpened += ok; _player.MediaFailed += fail;
        _player.Source = MediaSource.CreateFromStorageFile(file);
        try { await opened.Task; }
        finally { _player.MediaOpened -= ok; _player.MediaFailed -= fail; }

        var s = _player.PlaybackSession;
        Duration = s.NaturalDuration;
        VideoSize = new Size((int)s.NaturalVideoWidth, (int)s.NaturalVideoHeight);
        double k = Math.Min(1.0, maxPreviewWidth / (double)Math.Max(1, VideoSize.Width));
        CreateTargets(Math.Max(2, (int)(VideoSize.Width * k)) & ~1, Math.Max(2, (int)(VideoSize.Height * k)) & ~1);
        s.Position = TimeSpan.Zero;
    }

    private void CreateTargets(int w, int h)
    {
        lock (_lock)
        {
            if (_device == null)
            {
                D3D11.D3D11CreateDevice(null, DriverType.Hardware, DeviceCreationFlags.BgraSupport | DeviceCreationFlags.VideoSupport,
                    new[] { FeatureLevel.Level_11_1, FeatureLevel.Level_11_0 }, out _device, out _ctx).CheckError();
                using (var mt = _device!.QueryInterface<ID3D11Multithread>()) mt.SetMultithreadProtected(true);
                using var dxgi = _device.QueryInterface<IDXGIDevice>();
                _winrt = Native.CreateWinRTDevice(dxgi);
            }
            _targetSurface?.Dispose(); _target?.Dispose(); _staging?.Dispose();
            _w = w; _h = h;
            var desc = new Texture2DDescription
            {
                Width = (uint)w, Height = (uint)h, MipLevels = 1, ArraySize = 1, Format = Format.B8G8R8A8_UNorm,
                SampleDescription = new SampleDescription(1, 0), Usage = ResourceUsage.Default,
                BindFlags = BindFlags.RenderTarget | BindFlags.ShaderResource,
            };
            _target = _device.CreateTexture2D(desc);
            desc.Usage = ResourceUsage.Staging; desc.BindFlags = BindFlags.None; desc.CPUAccessFlags = CpuAccessFlags.Read;
            _staging = _device.CreateTexture2D(desc);
            using var surf = _target.QueryInterface<IDXGISurface>();
            _targetSurface = Native.CreateWinRTSurface(surf);
        }
    }

    private void GrabFrame()
    {
        Bitmap bmp;
        lock (_lock)
        {
            if (_targetSurface == null) return;
            try { _player.CopyFrameToVideoSurface(_targetSurface); } catch { return; }
            _ctx!.CopyResource(_staging, _target);
            var map = _ctx.Map(_staging!, 0, MapMode.Read);
            try
            {
                bmp = new Bitmap(_w, _h, PixelFormat.Format32bppRgb);
                var bd = bmp.LockBits(new Rectangle(0, 0, _w, _h), ImageLockMode.WriteOnly, PixelFormat.Format32bppRgb);
                unsafe
                {
                    for (int y = 0; y < _h; y++)
                        Buffer.MemoryCopy((byte*)map.DataPointer + y * map.RowPitch, (byte*)bd.Scan0 + y * bd.Stride, bd.Stride, _w * 4);
                }
                bmp.UnlockBits(bd);
            }
            finally { _ctx.Unmap(_staging!, 0); }
        }
        FrameReady?.Invoke(bmp);
    }

    public void Play() => _player.Play();
    public void Pause() => _player.Pause();

    public void Close()
    {
        _player.Pause();
        _player.Source = null;
    }

    public void Dispose()
    {
        _player.Dispose();
        lock (_lock)
        {
            _targetSurface?.Dispose(); _target?.Dispose(); _staging?.Dispose();
            _winrt?.Dispose(); _ctx?.Dispose(); _device?.Dispose();
            _targetSurface = null;
        }
    }
}
