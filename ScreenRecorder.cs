using System.Diagnostics;
using System.Runtime.InteropServices.WindowsRuntime;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DXGI;
using Windows.Graphics.Capture;
using Windows.Graphics.DirectX;
using Windows.Graphics.DirectX.Direct3D11;
using Windows.Media.Core;
using Windows.Media.MediaProperties;
using Windows.Media.Transcoding;
using Windows.Storage;

namespace GravadorTela;

public enum AudioMode { MonitorApps, SelectedApps, System, None }

public sealed class RecorderOptions
{
    /// <summary>Prepara tudo (captura, codificador, áudio/VB-CABLE) mas só começa a contar o tempo ao chamar Resume().</summary>
    public bool StartPaused;
    public required IntPtr Monitor;
    /// <summary>Se definido, grava só esta janela (em vez do monitor inteiro).</summary>
    public IntPtr Window;
    /// <summary>Se definido, grava só este retângulo do monitor (pixels, relativo ao canto do monitor).</summary>
    public Rectangle? Region;
    public required string OutputFile;
    public bool ShowCursor;
    public int Fps = 30;
    public uint BitrateMbps = 0; // 0 = automático
    public AudioMode Audio = AudioMode.MonitorApps;
    public IReadOnlyList<uint> SelectedPids = Array.Empty<uint>();
    public bool Microphone;
    public float AppsVolume = 1f, MicVolume = 1f;
    public bool MicNoiseReduction;
    /// <summary>Altura de saída (2160, 1440, 1080, 720) ou 0 = resolução nativa da tela.</summary>
    public int OutputHeight;
    /// <summary>Se definido, os apps gravados tocam neste dispositivo (cabo virtual) e você não os ouve.</summary>
    public string? SilentDeviceId;
}

/// <summary>
/// Grava um monitor com Windows.Graphics.Capture (cursor opcional, sem borda amarela)
/// e codifica em MP4 (H.264 por hardware + AAC) com MediaTranscoder.
/// </summary>
public sealed class ScreenRecorder : IAsyncDisposable
{
    private readonly RecorderOptions _opt;
    private readonly Stopwatch _clock = new();
    private ID3D11Device? _device;
    private ID3D11DeviceContext? _context;
    private IDirect3DDevice? _winrtDevice;
    private GraphicsCaptureItem? _item;
    private Direct3D11CaptureFramePool? _pool;
    private GraphicsCaptureSession? _session;
    private ID3D11Texture2D? _latest;
    private readonly object _d3dLock = new();
    private readonly ManualResetEventSlim _firstFrame = new(false);
    private AudioMixer? _mixer;
    private volatile bool _stopping;
    private long _videoFrameIndex, _audioChunkIndex;
    private Task? _transcodeTask;
    private System.Threading.Timer? _appWatcher;
    private int _width, _height, _rx, _ry;
    private SilentRouting? _routing;
    private Windows.Graphics.SizeInt32 _poolSize;
    private ID3D11RenderTargetView? _latestRtv;

    public event Action<string>? Log;
    public TimeSpan Elapsed => _clock.Elapsed;
    public bool IsPaused { get; private set; }

    /// <summary>Muda os volumes durante a gravação.</summary>
    public void SetVolumes(float apps, float mic)
    {
        if (_mixer == null) return;
        _mixer.AppsGain = apps; _mixer.MicGain = mic;
    }

    /// <summary>Pausa: o relógio da gravação para, nenhum quadro/som novo entra no arquivo.</summary>
    public void Pause()
    {
        if (IsPaused || _stopping) return;
        if (_mixer != null) _mixer.Paused = true;
        _clock.Stop();
        IsPaused = true;
        Log?.Invoke("Gravação pausada");
    }

    public void Resume()
    {
        if (!IsPaused || _stopping) return;
        _clock.Start();
        if (_mixer != null) _mixer.Paused = false;
        IsPaused = false;
        Log?.Invoke("Gravação retomada");
    }
    public IReadOnlyCollection<string> AudioSources => _mixer?.SourceKeys ?? Array.Empty<string>();

    public ScreenRecorder(RecorderOptions opt) => _opt = opt;

    public async Task StartAsync()
    {
        if (!GraphicsCaptureSession.IsSupported()) throw new NotSupportedException("Captura de tela não suportada neste Windows.");

        // Dispositivo Direct3D 11 (compartilhado com o encoder de hardware).
        D3D11.D3D11CreateDevice(null, DriverType.Hardware, DeviceCreationFlags.BgraSupport | DeviceCreationFlags.VideoSupport,
            new[] { FeatureLevel.Level_11_1, FeatureLevel.Level_11_0 }, out _device, out _context).CheckError();
        using (var mt = _device!.QueryInterface<ID3D11Multithread>()) mt.SetMultithreadProtected(true);
        using (var dxgi = _device.QueryInterface<IDXGIDevice>()) _winrtDevice = Native.CreateWinRTDevice(dxgi);

        if (_opt.Window != IntPtr.Zero)
        {
            _item = Native.CreateItemForWindow(_opt.Window);
            _item.Closed += (_, _) => Log?.Invoke("A janela gravada foi fechada — a gravação mantém a última imagem.");
            // Modo janela: o áudio automático é o do app dessa janela (e dos processos filhos dele).
            if (_opt.Audio == AudioMode.MonitorApps)
            {
                _opt.Audio = AudioMode.SelectedApps;
                _opt.SelectedPids = new[] { Native.WindowProcess(_opt.Window) };
            }
        }
        else _item = Native.CreateItemForMonitor(_opt.Monitor);
        _poolSize = _item.Size;
        _width = _item.Size.Width & ~1;
        _height = _item.Size.Height & ~1;
        if (_opt.Window == IntPtr.Zero && _opt.Region is { } reg)
        {
            // Região: recorta o monitor (limitado ao tamanho dele).
            _rx = Math.Clamp(reg.X, 0, _width - 32); _ry = Math.Clamp(reg.Y, 0, _height - 32);
            _width = Math.Min(reg.Width, _width - _rx) & ~1;
            _height = Math.Min(reg.Height, _height - _ry) & ~1;
        }

        _latest = _device.CreateTexture2D(new Texture2DDescription
        {
            Width = (uint)_width, Height = (uint)_height, MipLevels = 1, ArraySize = 1,
            Format = Format.B8G8R8A8_UNorm, SampleDescription = new SampleDescription(1, 0),
            Usage = ResourceUsage.Default, BindFlags = BindFlags.ShaderResource | BindFlags.RenderTarget,
        });

        _latestRtv = _device.CreateRenderTargetView(_latest);
        _pool = Direct3D11CaptureFramePool.CreateFreeThreaded(_winrtDevice, DirectXPixelFormat.B8G8R8A8UIntNormalized, 2, _item.Size);
        _pool.FrameArrived += OnFrameArrived;
        _session = _pool.CreateCaptureSession(_item);
        _session.IsCursorCaptureEnabled = _opt.ShowCursor;
        try { _session.IsBorderRequired = false; } catch { /* Windows 10: borda amarela não pode ser removida */ }

        // Áudio
        bool hasAudio = _opt.Audio != AudioMode.None || _opt.Microphone;
        if (hasAudio)
        {
            _mixer = new AudioMixer(_clock) { AppsGain = _opt.AppsVolume, MicGain = _opt.MicVolume, MicNoiseReduction = _opt.MicNoiseReduction, Paused = _opt.StartPaused };
            _mixer.Log += m => Log?.Invoke(m);
        }

        // Arquivo de saída
        var folder = await StorageFolder.GetFolderFromPathAsync(Path.GetDirectoryName(Path.GetFullPath(_opt.OutputFile))!);
        var file = await folder.CreateFileAsync(Path.GetFileName(_opt.OutputFile), CreationCollisionOption.GenerateUniqueName);
        var stream = await file.OpenAsync(FileAccessMode.ReadWrite);

        // Perfil de codificação
        var profile = new MediaEncodingProfile();
        profile.Container.Subtype = "MPEG4";
        profile.Video.Subtype = "H264";
        int outH = _opt.OutputHeight > 0 ? _opt.OutputHeight : _height;
        int outW = (int)Math.Round(_width * (double)outH / _height) & ~1;
        profile.Video.Width = (uint)outW;
        profile.Video.Height = (uint)outH;
        // Taxa de bits proporcional à resolução e ao FPS (~0,1 bit por pixel).
        uint autoBitrate = (uint)Math.Clamp(outW * (long)outH * _opt.Fps * 0.1, 4_000_000, 80_000_000);
        profile.Video.Bitrate = _opt.BitrateMbps > 0 ? _opt.BitrateMbps * 1_000_000 : autoBitrate;
        profile.Video.FrameRate.Numerator = (uint)_opt.Fps;
        profile.Video.FrameRate.Denominator = 1;
        profile.Video.PixelAspectRatio.Numerator = 1;
        profile.Video.PixelAspectRatio.Denominator = 1;
        profile.Audio = hasAudio ? AudioEncodingProperties.CreateAac(AudioMixer.SampleRate, AudioMixer.Channels, 192_000) : null;

        var videoDesc = new VideoStreamDescriptor(VideoEncodingProperties.CreateUncompressed(MediaEncodingSubtypes.Bgra8, (uint)_width, (uint)_height));
        MediaStreamSource mss = hasAudio
            ? new MediaStreamSource(videoDesc, new AudioStreamDescriptor(AudioEncodingProperties.CreatePcm(AudioMixer.SampleRate, AudioMixer.Channels, 16)))
            : new MediaStreamSource(videoDesc);
        mss.BufferTime = TimeSpan.Zero;
        mss.Starting += (_, a) => a.Request.SetActualStartPosition(TimeSpan.Zero);
        mss.SampleRequested += OnSampleRequested;

        var transcoder = new MediaTranscoder { HardwareAccelerationEnabled = true };
        var prep = await transcoder.PrepareMediaStreamSourceTranscodeAsync(mss, stream, profile);
        if (!prep.CanTranscode) throw new InvalidOperationException("Não foi possível preparar o codificador: " + prep.FailureReason);

        // Começando pausado, o relógio fica parado: nada entra no vídeo até Resume().
        if (_opt.StartPaused) IsPaused = true; else _clock.Start();
        _session.StartCapture();

        if (_mixer != null)
        {
            bool silent = _opt.SilentDeviceId != null && _opt.Audio is AudioMode.MonitorApps or AudioMode.SelectedApps;
            if (silent)
            {
                _routing = new SilentRouting(_opt.SilentDeviceId!);
                _routing.Log += m => Log?.Invoke(m);
                await _mixer.AddDeviceLoopbackAsync(_opt.SilentDeviceId!, "Saída silenciosa");
            }
            switch (_opt.Audio)
            {
                case AudioMode.System: await _mixer.AddSystemAsync(); break;
                case AudioMode.SelectedApps:
                    if (_routing != null)
                    {
                        var apps = _opt.SelectedPids.Select(p => (p, Native.GetProcessName(p))).ToList();
                        _routing.Sync(apps);
                        _appWatcher = new System.Threading.Timer(_ => { try { _routing?.Sync(apps); } catch { } }, null, 1000, 1000);
                    }
                    else await Task.WhenAll(_opt.SelectedPids.Select(pid => _mixer.AddProcessAsync(pid, Native.GetProcessName(pid))));
                    break;
                case AudioMode.MonitorApps:
                    await RefreshMonitorAppsAsync();
                    // Reavalia a cada 1,5 s quais apps estão nesta tela (janelas movidas/abertas/fechadas).
                    _appWatcher = new System.Threading.Timer(_ => _ = RefreshMonitorAppsAsync(), null, 1000, 1000);
                    break;
            }
            if (_opt.Microphone) await _mixer.AddMicrophoneAsync();
        }

        _transcodeTask = prep.TranscodeAsync().AsTask();
        Log?.Invoke($"Gravando {outW}x{outH} @ {_opt.Fps} fps → {file.Path}");
        OutputPath = file.Path;
    }

    public string? OutputPath { get; private set; }

    private int _refreshing;
    private async Task RefreshMonitorAppsAsync()
    {
        if (_mixer == null || _stopping || Interlocked.Exchange(ref _refreshing, 1) == 1) return;
        try
        {
            var wins = Native.GetVisibleWindows(_opt.Monitor);
            var pids = wins.Select(w => w.Pid).ToHashSet();
            if (_routing != null)
            {
                _routing.Sync(wins.GroupBy(w => w.Pid).Select(g => (g.Key, g.First().ProcessName)).ToList());
                return;
            }
            _mixer.KeepOnlyProcesses(pids);
            // Liga a captura de todos os apps ao mesmo tempo (mais rápido para começar).
            await Task.WhenAll(wins.GroupBy(w => w.Pid).Select(g => g.First()).Select(w => _mixer.AddProcessAsync(w.Pid, w.ProcessName)));
        }
        catch (Exception ex) { Log?.Invoke("Erro ao atualizar apps: " + ex.Message); }
        finally { Interlocked.Exchange(ref _refreshing, 0); }
    }

    private void OnFrameArrived(Direct3D11CaptureFramePool sender, object args)
    {
        using var frame = sender.TryGetNextFrame();
        if (frame == null || _latest == null) return;
        var size = frame.ContentSize;
        // A janela mudou de tamanho: recria o pool e limpa a imagem (o vídeo mantém o tamanho inicial).
        if (size.Width != _poolSize.Width || size.Height != _poolSize.Height)
        {
            _poolSize = size;
            try { sender.Recreate(_winrtDevice, DirectXPixelFormat.B8G8R8A8UIntNormalized, 2, size); } catch { }
            lock (_d3dLock) _context!.ClearRenderTargetView(_latestRtv!, new Vortice.Mathematics.Color4(0, 0, 0, 1));
        }
        var ptr = Native.GetTexturePointer(frame.Surface);
        using var tex = new ID3D11Texture2D(ptr);
        lock (_d3dLock)
        {
            var desc = tex.Description;
            int right = Math.Min(Math.Min((int)desc.Width, size.Width), _rx + _width);
            int bottom = Math.Min(Math.Min((int)desc.Height, size.Height), _ry + _height);
            if (right <= _rx || bottom <= _ry) return;
            _context!.CopySubresourceRegion(_latest, 0, 0, 0, 0, tex, 0, new Vortice.Mathematics.Box(_rx, _ry, 0, right, bottom, 1));
        }
        _firstFrame.Set();
    }

    private void OnSampleRequested(MediaStreamSource sender, MediaStreamSourceSampleRequestedEventArgs args)
    {
        try
        {
            if (args.Request.StreamDescriptor is VideoStreamDescriptor) args.Request.Sample = NextVideoSample();
            else args.Request.Sample = NextAudioSample();
        }
        catch (Exception ex)
        {
            Log?.Invoke("Erro na gravação: " + ex.Message);
            args.Request.Sample = null;
        }
    }

    private MediaStreamSample? NextVideoSample()
    {
        while (!_firstFrame.Wait(50)) if (_stopping) return null;

        // Taxa de quadros constante: espera o instante do próximo quadro e repete a última imagem se nada mudou.
        var ts = TimeSpan.FromSeconds((double)_videoFrameIndex / _opt.Fps);
        while (_clock.Elapsed < ts)
        {
            if (_stopping) return null;
            var wait = ts - _clock.Elapsed;
            if (wait > TimeSpan.Zero) Thread.Sleep(wait < TimeSpan.FromMilliseconds(15) ? wait : TimeSpan.FromMilliseconds(15));
        }
        if (_stopping) return null;

        // Se o codificador atrasou, pula quadros para não acumular atraso.
        long expected = (long)(_clock.Elapsed.TotalSeconds * _opt.Fps);
        if (expected > _videoFrameIndex + 2) { _videoFrameIndex = expected; ts = TimeSpan.FromSeconds((double)_videoFrameIndex / _opt.Fps); }

        ID3D11Texture2D copy;
        lock (_d3dLock)
        {
            copy = _device!.CreateTexture2D(_latest!.Description);
            _context!.CopyResource(copy, _latest);
        }
        using var dxgiSurface = copy.QueryInterface<IDXGISurface>();
        var surface = Native.CreateWinRTSurface(dxgiSurface);
        var sample = MediaStreamSample.CreateFromDirect3D11Surface(surface, ts);
        sample.Duration = TimeSpan.FromSeconds(1.0 / _opt.Fps);
        sample.Processed += (_, _) => { surface.Dispose(); copy.Dispose(); };
        _videoFrameIndex++;
        return sample;
    }

    private MediaStreamSample? NextAudioSample()
    {
        const int frames = AudioMixer.SampleRate / 50; // 20 ms
        var pcm = _mixer!.ReadPcm16(frames, () => _stopping);
        if (pcm == null) return null;
        var ts = TimeSpan.FromSeconds((double)_audioChunkIndex * frames / AudioMixer.SampleRate);
        _audioChunkIndex++;
        var sample = MediaStreamSample.CreateFromBuffer(pcm.AsBuffer(), ts);
        sample.Duration = TimeSpan.FromSeconds((double)frames / AudioMixer.SampleRate);
        return sample;
    }

    public async Task StopAsync()
    {
        if (IsPaused) { _clock.Start(); IsPaused = false; }
        _stopping = true;
        _appWatcher?.Dispose();
        _routing?.Dispose(); // devolve o som dos apps para a saída original
        _routing = null;
        if (_transcodeTask != null)
        {
            try { await _transcodeTask; }
            catch (Exception ex) { Log?.Invoke("Erro ao finalizar o arquivo: " + ex.Message); }
        }
        _clock.Stop();
    }

    public async ValueTask DisposeAsync()
    {
        if (!_stopping) await StopAsync();
        _session?.Dispose();
        _pool?.Dispose();
        _mixer?.Dispose();
        lock (_d3dLock)
        {
            _latestRtv?.Dispose();
            _latest?.Dispose();
            _context?.Dispose();
            _device?.Dispose();
        }
        _winrtDevice?.Dispose();
    }
}
