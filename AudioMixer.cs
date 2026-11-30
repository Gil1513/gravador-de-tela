using System.Diagnostics;
using NAudio.CoreAudioApi;
using NAudio.Wave;

namespace GravadorTela;

/// <summary>
/// Captura o áudio de processos específicos (WASAPI "process loopback", Windows 10 2004+)
/// e mistura tudo num único fluxo PCM 48 kHz / estéreo / 16 bits, no ritmo do relógio da gravação.
/// </summary>
internal sealed class AudioMixer : IDisposable
{
    public const int SampleRate = 48000;
    public const int Channels = 2;
    public const int BytesPerFrame = Channels * 2; // 16 bits

    // Atraso fixo do mixer: dá tempo das fontes entregarem os dados antes de misturar.
    private static readonly int DelayFrames = SampleRate * 150 / 1000;
    private static readonly int MaxQueueFrames = DelayFrames + SampleRate * 120 / 1000;

    private sealed class Source
    {
        public required WasapiRecorder Recorder;
        public readonly FloatRing Ring = new(SampleRate * Channels * 2);
        public volatile bool Active = true;
        public float Gain = 1f;
        public bool IsMic;
        // Redução de ruído do microfone: filtro passa-alta (tira zumbido grave) + "noise gate" suave.
        public float HpPrev0, HpPrev1, HpOut0, HpOut1, GateGain = 1f;
    }

    /// <summary>Volume dos apps e do microfone (1 = 100%). Podem mudar durante a gravação.</summary>
    public volatile float AppsGain = 1f, MicGain = 1f;
    public volatile bool MicNoiseReduction;

    private readonly Stopwatch _clock;
    private readonly Dictionary<string, Source> _sources = new();
    private readonly object _lock = new();
    private readonly FloatRing _output = new(SampleRate * Channels * 4);
    private readonly object _outLock = new();
    private readonly AutoResetEvent _outSignal = new(false);
    private readonly Thread _thread;
    private volatile bool _running = true;
    private long _producedFrames;

    public event Action<string>? Log;
    /// <summary>Gravação pausada: o som que chega é descartado.</summary>
    public volatile bool Paused;

    public AudioMixer(Stopwatch clock)
    {
        _clock = clock;
        _thread = new Thread(MixLoop) { IsBackground = true, Name = "AudioMixer", Priority = ThreadPriority.AboveNormal };
        _thread.Start();
    }

    public IReadOnlyCollection<string> SourceKeys { get { lock (_lock) return _sources.Where(s => s.Value.Active).Select(s => s.Key).ToList(); } }

    /// <summary>Captura o som de um processo (e dos filhos dele, ex.: o serviço de áudio do Chrome).</summary>
    public Task AddProcessAsync(uint pid, string label) =>
        AddAsync("proc:" + pid, label, b => b.WithProcessLoopback(pid, ProcessLoopbackMode.IncludeTargetProcessTree));

    /// <summary>Todo o som do PC, exceto o deste programa.</summary>
    public Task AddSystemAsync() =>
        AddAsync("system", "Sistema", b => b.WithProcessLoopback((uint)Environment.ProcessId, ProcessLoopbackMode.ExcludeTargetProcessTree));

    /// <summary>Tudo que toca num dispositivo de saída (usado com o cabo virtual do modo silencioso).</summary>
    public Task AddDeviceLoopbackAsync(string deviceId, string label) =>
        AddAsync("dev:" + deviceId, label, b => b.WithDevice(new MMDeviceEnumerator().GetDevice(deviceId)).WithLoopbackCapture());

    /// <summary>Microfone padrão.</summary>
    public Task AddMicrophoneAsync(float gain = 1f) =>
        AddAsync("mic", "Microfone", b => b.WithDevice(new MMDeviceEnumerator().GetDefaultAudioEndpoint(DataFlow.Capture, Role.Communications)), gain, isMic: true);

    private async Task AddAsync(string key, string label, Func<WasapiRecorderBuilder, WasapiRecorderBuilder> configure, float gain = 1f, bool isMic = false)
    {
        lock (_lock)
        {
            if (_sources.TryGetValue(key, out var existing))
            {
                if (!existing.Active) { existing.Ring.Clear(); existing.Ring.WriteSilence(DelayFrames * Channels); existing.Active = true; }
                return;
            }
        }

        WasapiRecorder rec;
        try
        {
            var builder = configure(new WasapiRecorderBuilder())
                .WithFormat(WaveFormat.CreateIeeeFloatWaveFormat(SampleRate, Channels))
                .WithBufferLength(20);
            rec = await builder.BuildAsync();
        }
        catch (Exception ex)
        {
            Log?.Invoke($"Falha ao capturar áudio de {label}: {ex.Message}");
            return;
        }

        var src = new Source { Recorder = rec, Gain = gain, IsMic = isMic };
        // Fonte adicionada no meio da gravação: pré-enche com silêncio para ficar sincronizada.
        if (_producedFrames > 0) src.Ring.WriteSilence(DelayFrames * Channels);

        var fmt = rec.WaveFormat;
        bool isFloat = fmt.Encoding == WaveFormatEncoding.IeeeFloat || (fmt is WaveFormatExtensible && fmt.BitsPerSample == 32);
        int srcCh = fmt.Channels;

        rec.DataAvailable += (buffer, flags, _, _) =>
        {
            if (!src.Active || Paused) return;
            int bytesPerSample = fmt.BitsPerSample / 8;
            int frames = buffer.Length / (bytesPerSample * srcCh);
            if ((flags & AudioClientBufferFlags.Silent) != 0) { src.Ring.WriteSilence(frames * Channels); return; }
            var tmp = new float[frames * Channels];
            for (int f = 0; f < frames; f++)
            {
                for (int c = 0; c < Channels; c++)
                {
                    int sc = Math.Min(c, srcCh - 1);
                    int off = (f * srcCh + sc) * bytesPerSample;
                    tmp[f * Channels + c] = isFloat
                        ? BitConverter.ToSingle(buffer.Slice(off, 4))
                        : BitConverter.ToInt16(buffer.Slice(off, 2)) / 32768f;
                }
            }
            if (src.IsMic && MicNoiseReduction) ReduceNoise(src, tmp, frames);
            src.Ring.Write(tmp, tmp.Length);
        };
        rec.RecordingStopped += (_, e) => { if (e.Exception != null) Log?.Invoke($"Áudio de {label} parou: {e.Exception.Message}"); };

        lock (_lock)
        {
            if (!_running) { rec.Dispose(); return; }
            _sources[key] = src;
        }
        rec.StartRecording();
        Log?.Invoke($"Capturando áudio: {label}");
    }

    /// <summary>Passa-alta ~90 Hz + gate: abaixo de um nível (ruído de fundo) o som é abaixado suavemente.</summary>
    private static void ReduceNoise(Source s, float[] buf, int frames)
    {
        const float a = 0.988f; // ~90 Hz em 48 kHz
        double sum = 0;
        for (int f = 0; f < frames; f++)
        {
            float x0 = buf[f * 2], x1 = buf[f * 2 + 1];
            float y0 = a * (s.HpOut0 + x0 - s.HpPrev0), y1 = a * (s.HpOut1 + x1 - s.HpPrev1);
            s.HpPrev0 = x0; s.HpPrev1 = x1; s.HpOut0 = y0; s.HpOut1 = y1;
            buf[f * 2] = y0; buf[f * 2 + 1] = y1;
            sum += y0 * y0 + y1 * y1;
        }
        float rms = (float)Math.Sqrt(sum / Math.Max(1, frames * 2));
        float target = rms < 0.006f ? 0.08f : 1f;   // ~-44 dBFS
        float step = (target - s.GateGain) / Math.Max(1, frames);
        float speed = target > s.GateGain ? 1f : 0.25f; // abre rápido, fecha devagar
        for (int f = 0; f < frames; f++)
        {
            s.GateGain += step * speed;
            buf[f * 2] *= s.GateGain; buf[f * 2 + 1] *= s.GateGain;
        }
    }

    /// <summary>Desativa as fontes de processo que não estão mais na lista (ex.: a janela saiu do monitor).</summary>
    public void KeepOnlyProcesses(ISet<uint> pids)
    {
        lock (_lock)
        {
            foreach (var (key, src) in _sources)
            {
                if (!key.StartsWith("proc:")) continue;
                uint pid = uint.Parse(key[5..]);
                if (!pids.Contains(pid) && src.Active) { src.Active = false; src.Ring.Clear(); }
            }
        }
    }

    private void MixLoop()
    {
        var mix = new float[SampleRate * Channels];
        var tmp = new float[SampleRate * Channels];
        while (_running)
        {
            Thread.Sleep(5);
            long target = (long)(_clock.Elapsed.TotalSeconds * SampleRate) - DelayFrames;
            int n = (int)Math.Min(target - _producedFrames, SampleRate / 2);
            if (n <= 0) continue;
            int count = n * Channels;
            Array.Clear(mix, 0, count);
            lock (_lock)
            {
                foreach (var src in _sources.Values)
                {
                    if (!src.Active) continue;
                    // Correção de deriva: se a fila crescer demais, descarta o excesso mais antigo.
                    int queued = src.Ring.Count / Channels;
                    if (queued > MaxQueueFrames) src.Ring.Skip((queued - DelayFrames) * Channels);
                    int got = src.Ring.Read(tmp, count);
                    float g = src.Gain * (src.IsMic ? MicGain : AppsGain);
                    for (int i = 0; i < got; i++) mix[i] += tmp[i] * g;
                }
            }
            for (int i = 0; i < count; i++) mix[i] = Math.Clamp(mix[i], -1f, 1f);
            lock (_outLock) _output.Write(mix, count);
            _producedFrames += n;
            _outSignal.Set();
        }
        _outSignal.Set();
    }

    /// <summary>Bloqueia até ter <paramref name="frames"/> quadros prontos e devolve PCM 16 bits. Null quando parar.</summary>
    public byte[]? ReadPcm16(int frames, Func<bool> shouldStop)
    {
        int count = frames * Channels;
        var f = new float[count];
        while (true)
        {
            lock (_outLock)
            {
                if (_output.Count >= count)
                {
                    _output.Read(f, count);
                    var bytes = new byte[count * 2];
                    for (int i = 0; i < count; i++)
                        BitConverter.TryWriteBytes(bytes.AsSpan(i * 2), (short)(f[i] * 32767f));
                    return bytes;
                }
            }
            if (shouldStop() || !_running) return null;
            _outSignal.WaitOne(50);
        }
    }

    public void Dispose()
    {
        _running = false;
        _thread.Join(500);
        List<Source> all;
        lock (_lock) { all = _sources.Values.ToList(); _sources.Clear(); }
        foreach (var s in all)
        {
            try { s.Recorder.StopRecording(); } catch { }
            try { s.Recorder.Dispose(); } catch { }
        }
    }
}

/// <summary>Buffer circular simples de floats (thread-safe).</summary>
internal sealed class FloatRing
{
    private float[] _buf;
    private int _head, _count;
    private readonly object _l = new();
    public FloatRing(int capacity) => _buf = new float[capacity];
    public int Count { get { lock (_l) return _count; } }

    public void Write(float[] data, int n)
    {
        lock (_l)
        {
            EnsureCapacity(_count + n);
            for (int i = 0; i < n; i++) _buf[(_head + _count + i) % _buf.Length] = data[i];
            _count += n;
        }
    }

    public void WriteSilence(int n)
    {
        lock (_l)
        {
            EnsureCapacity(_count + n);
            for (int i = 0; i < n; i++) _buf[(_head + _count + i) % _buf.Length] = 0f;
            _count += n;
        }
    }

    public int Read(float[] dst, int n)
    {
        lock (_l)
        {
            int m = Math.Min(n, _count);
            for (int i = 0; i < m; i++) dst[i] = _buf[(_head + i) % _buf.Length];
            _head = (_head + m) % _buf.Length; _count -= m;
            return m;
        }
    }

    public void Skip(int n) { lock (_l) { int m = Math.Min(n, _count); _head = (_head + m) % _buf.Length; _count -= m; } }
    public void Clear() { lock (_l) { _head = 0; _count = 0; } }

    private void EnsureCapacity(int needed)
    {
        if (needed <= _buf.Length) return;
        var nb = new float[Math.Max(needed, _buf.Length * 2)];
        for (int i = 0; i < _count; i++) nb[i] = _buf[(_head + i) % _buf.Length];
        _buf = nb; _head = 0;
    }
}
