using System.Text;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;
using Whisper.net;

namespace GravadorTela.Editor;

/// <summary>
/// Legendas automáticas com o Whisper (roda no próprio computador, sem enviar o áudio para a internet).
/// O modelo é baixado uma vez para %LOCALAPPDATA%\GravadorTela\modelos.
/// </summary>
internal static class Subtitles
{
    public sealed record Quality(string Name, string File, int SizeMb, string Label);
    public static readonly Quality[] Qualities =
    {
        // Large-v3-turbo (8 bits): praticamente a mesma precisão do maior modelo do Whisper, bem mais rápido.
        new("precisa", "ggml-large-v3-turbo-q8_0.bin", 874, "Máxima precisão · recomendada (baixa 874 MB uma vez)"),
        new("rapida", "ggml-small.bin", 488, "Rápida · um pouco menos precisa (baixa 488 MB uma vez)"),
    };
    public static readonly (string Code, string Label)[] Languages =
    {
        ("auto", "Detectar sozinho"), ("pt", "Português"), ("fr", "Francês"), ("en", "Inglês"), ("es", "Espanhol"),
        // Aulas de idioma: fala em português com frases na língua estrangeira, que ficam como foram ditas (sem traduzir).
        ("pt+fr", "Português com francês (mantém o francês)"), ("pt+en", "Português com inglês (mantém o inglês)"), ("pt+es", "Português com espanhol (mantém o espanhol)"),
    };

    /// <summary>Motor usado na última transcrição (Vulkan = placa de vídeo, Cpu = processador).</summary>
    public static string Engine { get; private set; } = "";

    private sealed record GpuDevice(int Index, string Name, bool Dedicated);
    private static readonly List<GpuDevice> Devices = new();
    private static int? _bestGpu;
    private static bool _watching;

    /// <summary>Lê a lista de placas que o Whisper mostra no log ("ggml_vulkan: 1 = NVIDIA ... | uma: 0").</summary>
    private static void WatchDevices()
    {
        if (_watching) return;
        _watching = true;
        var rx = new System.Text.RegularExpressions.Regex(@"ggml_vulkan:\s*(\d+)\s*=\s*([^|]+)\|\s*uma:\s*(\d)");
        Whisper.net.Logger.LogProvider.AddLogger((_, m) =>
        {
            var mt = rx.Match(m);
            if (!mt.Success) return;
            int idx = int.Parse(mt.Groups[1].Value);
            lock (Devices)
                if (!Devices.Any(d => d.Index == idx))
                    Devices.Add(new GpuDevice(idx, mt.Groups[2].Value.Trim(), mt.Groups[3].Value == "0"));
        });
    }

    public sealed record Segment(TimeSpan Start, TimeSpan End, string Text);

    private static string ModelDir => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "GravadorTela", "modelos");
    public static string ModelPath(Quality q) => Path.Combine(ModelDir, q.File);
    public static bool HasModel(Quality q) => File.Exists(ModelPath(q));

    /// <summary>Baixa o modelo (só na primeira vez). Progresso 0–100.</summary>
    public static async Task DownloadModelAsync(Quality q, IProgress<double> progress, CancellationToken ct)
    {
        Directory.CreateDirectory(ModelDir);
        string url = $"https://huggingface.co/ggerganov/whisper.cpp/resolve/main/{q.File}";
        string part = ModelPath(q) + ".part";
        using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(30) };
        using var resp = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct);
        resp.EnsureSuccessStatusCode();
        long total = resp.Content.Headers.ContentLength ?? q.SizeMb * 1024L * 1024L;
        await using (var src = await resp.Content.ReadAsStreamAsync(ct))
        await using (var dst = File.Create(part))
        {
            var buf = new byte[1 << 16];
            long done = 0; int n;
            while ((n = await src.ReadAsync(buf, ct)) > 0)
            {
                await dst.WriteAsync(buf.AsMemory(0, n), ct);
                done += n;
                progress.Report(done * 100.0 / total);
            }
        }
        File.Move(part, ModelPath(q), overwrite: true);
    }

    /// <summary>Tira o áudio do vídeo em 16 kHz mono (formato que o Whisper usa), num arquivo temporário.</summary>
    private static string ExtractWav16k(string video)
    {
        string tmp = Path.Combine(Path.GetTempPath(), $"gravador_legenda_{Environment.ProcessId}.wav");
        using var reader = new MediaFoundationReader(video);
        ISampleProvider sp = reader.ToSampleProvider();
        if (sp.WaveFormat.Channels == 2) sp = sp.ToMono();
        sp = new WdlResamplingSampleProvider(sp, 16000);
        // PCM 16 bits: o formato que o leitor de WAV do Whisper aceita.
        WaveFileWriter.CreateWaveFile(tmp, new SampleToWaveProvider16(sp));
        return tmp;
    }

    /// <summary>Reconhece a fala do vídeo. Progresso 0–100 pelo tempo já processado.</summary>
    public static async Task<List<Segment>> TranscribeAsync(string video, Quality q, string language, IProgress<double> progress, CancellationToken ct)
    {
        TimeSpan duration;
        using (var r = new MediaFoundationReader(video)) duration = r.TotalTime;
        string wavPath = await Task.Run(() => ExtractWav16k(video), ct);
        await using var wav = new FileStream(wavPath, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16, FileOptions.DeleteOnClose);
        // Usa a placa de vídeo (Vulkan) quando houver; senão, o processador.
        // Em notebooks a placa 0 costuma ser a integrada (Intel): escolhe a dedicada (NVIDIA/AMD).
        WatchDevices();
        int gpu = int.TryParse(Environment.GetEnvironmentVariable("GRAVADOR_GPU"), out var gd) ? gd : _bestGpu ?? 0;
        var factory = WhisperFactory.FromPath(ModelPath(q), new WhisperFactoryOptions { UseGpu = true, GpuDevice = gpu });
        if (_bestGpu == null)
        {
            lock (Devices) _bestGpu = Devices.FirstOrDefault(d => d.Dedicated)?.Index ?? 0;
            if (_bestGpu != gpu)
            {
                factory.Dispose();
                gpu = _bestGpu.Value;
                factory = WhisperFactory.FromPath(ModelPath(q), new WhisperFactoryOptions { UseGpu = true, GpuDevice = gpu });
            }
        }
        using var _f = factory;
        Engine = (Whisper.net.LibraryLoader.RuntimeOptions.LoadedLibrary?.ToString() ?? "?")
                 + (Devices.FirstOrDefault(d => d.Index == gpu) is { } dev ? " · " + dev.Name : "");
        var builder = factory.CreateBuilder()
            .WithLanguage(language.Split('+')[0])
            .WithThreads(Math.Max(1, Environment.ProcessorCount - 1));
        // Busca em feixe (5 caminhos): mais lenta, mas erra bem menos que a busca simples.
        builder.WithBeamSearchSamplingStrategy(b => b.WithBeamSize(5));
        // Um exemplo de texto pontuado faz o modelo escrever com maiúsculas, vírgulas e pontos.
        builder.WithPrompt(language switch
        {
            "fr" => "Oui, c'est ça. Et donc, voilà : c'est important, d'accord ?",
            "en" => "Yes, that's right. And so, here it is: it's important, okay?",
            "es" => "Sí, eso es. Y entonces, mira: es importante, ¿de acuerdo?",
            // Mistura: o exemplo já traz as frases estrangeiras escritas no original, então o modelo as mantém.
            "pt+fr" => "Bonjour, bienvenue ! Então, hoje a gente vai ver a diferença entre le et les, tá? Por exemplo: « Je suis allé chez mes amis. » D'accord ? Isso é importante.",
            "pt+en" => "Hello, welcome! Então, hoje a gente vai ver o present perfect, tá? Por exemplo: \"I have been to London.\" Okay? Isso é importante.",
            "pt+es" => "¡Hola, bienvenidos! Então, hoje a gente vai ver a diferença entre ser y estar, tá? Por exemplo: \"Estoy muy cansado.\" ¿De acuerdo? Isso é importante.",
            _ => "Sim, é isso. E então, veja: é importante, certo?",
        });        using var proc = builder.Build();
        var list = new List<Segment>();
        await foreach (var s in proc.ProcessAsync(wav, ct))
        {
            var text = s.Text.Trim();
            if (text.Length == 0 || text.StartsWith('[') && text.EndsWith(']')) continue; // ignora [Música] etc.
            list.Add(new Segment(s.Start, s.End, text));
            progress.Report(Math.Min(100, s.End.TotalSeconds * 100 / Math.Max(1, duration.TotalSeconds)));
        }
        return MergeShort(list).SelectMany(x => SplitLong(x)).ToList();
    }

    /// <summary>
    /// Junta trechos muito curtos (às vezes o Whisper solta uma palavra por vez) em legendas de leitura confortável:
    /// até ~84 letras e ~7 s, sem atravessar pausas maiores que 0,8 s nem o fim de uma frase.
    /// </summary>
    private static List<Segment> MergeShort(List<Segment> segs)
    {
        var result = new List<Segment>();
        Segment? cur = null;
        foreach (var s in segs)
        {
            if (cur != null)
            {
                bool sentenceEnd = cur.Text.EndsWith('.') || cur.Text.EndsWith('?') || cur.Text.EndsWith('!');
                bool fits = cur.Text.Length + 1 + s.Text.Length <= 84 && (s.End - cur.Start).TotalSeconds <= 7 && (s.Start - cur.End).TotalSeconds <= 0.8;
                bool shortOne = cur.Text.Length < 30 || s.Text.Length < 15;
                if (fits && shortOne && !(sentenceEnd && cur.Text.Length >= 30))
                {
                    cur = new Segment(cur.Start, s.End, cur.Text + " " + s.Text);
                    continue;
                }
                result.Add(cur);
            }
            cur = s;
        }
        if (cur != null) result.Add(cur);
        return result;
    }

    /// <summary>Divide falas longas em legendas de até ~84 letras (2 linhas), repartindo o tempo pelas palavras.</summary>
    private static IEnumerable<Segment> SplitLong(Segment s, int max = 84)
    {
        if (s.Text.Length <= max) { yield return s; yield break; }
        var words = s.Text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var parts = new List<string>();
        var cur = new StringBuilder();
        foreach (var w in words)
        {
            if (cur.Length > 0 && cur.Length + 1 + w.Length > max) { parts.Add(cur.ToString()); cur.Clear(); }
            if (cur.Length > 0) cur.Append(' ');
            cur.Append(w);
            // Prefere quebrar depois de pontuação.
            if (cur.Length > max * 0.6 && (w.EndsWith('.') || w.EndsWith(',') || w.EndsWith('?') || w.EndsWith('!'))) { parts.Add(cur.ToString()); cur.Clear(); }
        }
        if (cur.Length > 0) parts.Add(cur.ToString());
        // Evita sobrar um pedacinho no fim ("francês."): gruda na parte anterior.
        if (parts.Count > 1 && parts[^1].Length < 25 && parts[^2].Length + 1 + parts[^1].Length <= max + 24)
        { parts[^2] += " " + parts[^1]; parts.RemoveAt(parts.Count - 1); }
        double total = parts.Sum(p => p.Length), t = s.Start.TotalSeconds, len = (s.End - s.Start).TotalSeconds;
        foreach (var p in parts)
        {
            double d = len * p.Length / total;
            yield return new Segment(TimeSpan.FromSeconds(t), TimeSpan.FromSeconds(t + d), p);
            t += d;
        }
    }

    /// <summary>Formatos de exportação: SRT (o mais comum), WebVTT (web/YouTube) e texto simples.</summary>
    public static string Format(IEnumerable<Segment> segs, string extension) => extension.ToLowerInvariant() switch
    {
        ".vtt" => "WEBVTT\n\n" + string.Join("\n", segs.Select(s => $"{Vtt(s.Start)} --> {Vtt(s.End)}\n{s.Text}\n")),
        ".txt" => Transcript(segs),
        _ => ToSrt(segs),
    };
    /// <summary>Transcrição em parágrafos: nova linha quando a fala para por mais de 1,5 s.</summary>
    public static string Transcript(IEnumerable<Segment> segs)
    {
        var sb = new StringBuilder();
        Segment? prev = null;
        foreach (var s in segs)
        {
            if (prev != null) sb.Append((s.Start - prev.End).TotalSeconds > 1.5 ? Environment.NewLine + Environment.NewLine : " ");
            if (prev == null || (s.Start - prev.End).TotalSeconds > 1.5) sb.Append($"[{(int)s.Start.TotalMinutes:00}:{s.Start.Seconds:00}] ");
            sb.Append(s.Text);
            prev = s;
        }
        return sb.ToString();
    }

    private static string Vtt(TimeSpan t) => $"{(int)t.TotalHours:00}:{t.Minutes:00}:{t.Seconds:00}.{t.Milliseconds:000}";

    public static string ToSrt(IEnumerable<Segment> segs)
    {
        var sb = new StringBuilder();
        int i = 1;
        foreach (var s in segs)
        {
            sb.AppendLine((i++).ToString());
            sb.AppendLine($"{Fmt(s.Start)} --> {Fmt(s.End)}");
            sb.AppendLine(s.Text);
            sb.AppendLine();
        }
        return sb.ToString();
        static string Fmt(TimeSpan t) => $"{(int)t.TotalHours:00}:{t.Minutes:00}:{t.Seconds:00},{t.Milliseconds:000}";
    }
}
