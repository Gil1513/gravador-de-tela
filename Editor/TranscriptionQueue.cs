using System.Text.Json;

namespace GravadorTela.Editor;

/// <summary>
/// Fila de transcrições: cada vídeo/áudio entra aqui e é transcrito em segundo plano, um de cada vez,
/// salvando .txt e .srt com o mesmo nome do arquivo (na mesma pasta dele ou na pasta escolhida).
/// A fila fica salva em disco: se o programa fechar, continua na próxima vez.
/// </summary>
internal static class TranscriptionQueue
{
    public sealed record Job(string Video, string Language, int Quality, string? OutDir = null);
    /// <summary>Transcrição já terminada (Txt != null) ou que falhou (Error != null).</summary>
    public sealed record Done(string Video, string? Txt, string? Error, DateTime When);

    private static readonly string FilePath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "GravadorTela", "fila_transcricao.json");
    private static readonly object Lock = new();
    private static readonly List<Job> Jobs = Load();
    private static readonly List<Done> History = new();
    private static bool _running;
    private static int _doneCount;

    /// <summary>Algo mudou (andamento, fila). Pode vir de outra thread.</summary>
    public static event Action? Changed;
    /// <summary>Uma transcrição terminou (vídeo, arquivo .txt) ou falhou (vídeo, mensagem de erro).</summary>
    public static event Action<string, string>? Finished;
    public static event Action<string, string>? Failed;

    public static Job? Current { get; private set; }
    public static double Progress { get; private set; }
    public static int Pending { get { lock (Lock) return Jobs.Count; } }
    public static List<Job> PendingJobs() { lock (Lock) return Jobs.Where(j => j != Current).ToList(); }
    public static List<Done> Finished_() { lock (Lock) return History.ToList(); }

    /// <summary>Texto curto para a interface, ou null se não há nada na fila.</summary>
    public static string? StatusText
    {
        get
        {
            int n = Pending;
            if (n == 0 || Current == null) return null;
            int total = _doneCount + n;
            return $"Transcrevendo {_doneCount + 1} de {total} · {Progress:0}%";
        }
    }

    public static void Enqueue(string video, string language, int quality, string? outDir = null)
    {
        lock (Lock) { Jobs.Add(new Job(video, language, quality, outDir)); Save(); }
        Changed?.Invoke();
        Start();
    }

    /// <summary>Tira da fila um arquivo que ainda não começou.</summary>
    public static void Remove(Job job)
    {
        lock (Lock) { if (job == Current) return; Jobs.Remove(job); Save(); }
        Changed?.Invoke();
    }

    public static void ClearHistory() { lock (Lock) History.Clear(); Changed?.Invoke(); }

    /// <summary>Retoma a fila salva (chamado ao abrir o programa).</summary>
    public static void Start()
    {
        lock (Lock) { if (_running || Jobs.Count == 0) return; _running = true; }
        var t = new Thread(Worker) { IsBackground = true, Name = "Transcricao", Priority = ThreadPriority.BelowNormal };
        t.Start();
    }

    /// <summary>Onde ficam o .txt e o .srt de um arquivo (mesmo nome).</summary>
    public static string OutputBase(Job job) =>
        Path.Combine(job.OutDir is { Length: > 0 } d ? d : Path.GetDirectoryName(job.Video)!, Path.GetFileNameWithoutExtension(job.Video));

    private static void Worker()
    {
        while (true)
        {
            Job job;
            lock (Lock)
            {
                if (Jobs.Count == 0) { _running = false; _doneCount = 0; Current = null; Changed?.Invoke(); return; }
                job = Jobs[0];
            }
            Current = job; Progress = 0; Changed?.Invoke();
            string? txtOut = null, err = null;
            try
            {
                if (!File.Exists(job.Video)) throw new FileNotFoundException("O arquivo não foi encontrado (foi movido ou apagado?).");
                var q = Subtitles.Qualities[Math.Clamp(job.Quality, 0, Subtitles.Qualities.Length - 1)];
                if (!Subtitles.HasModel(q)) throw new InvalidOperationException("O modelo de reconhecimento de fala não está baixado (aba Transcrição).");
                var segs = Subtitles.TranscribeAsync(job.Video, q, job.Language, new Progress<double>(p => { Progress = p; Changed?.Invoke(); }), CancellationToken.None)
                                    .GetAwaiter().GetResult();
                string b = OutputBase(job);
                Directory.CreateDirectory(Path.GetDirectoryName(b)!);
                var utf8 = new System.Text.UTF8Encoding(true);
                txtOut = b + ".txt";
                File.WriteAllText(txtOut, Subtitles.Transcript(segs), utf8);
                File.WriteAllText(b + ".srt", Subtitles.ToSrt(segs), utf8);
                Finished?.Invoke(job.Video, txtOut);
            }
            catch (Exception ex) { err = ex.Message; Failed?.Invoke(job.Video, ex.Message); }
            lock (Lock)
            {
                Jobs.Remove(job); _doneCount++; Save();
                History.Insert(0, new Done(job.Video, txtOut, err, DateTime.Now));
                if (History.Count > 50) History.RemoveAt(History.Count - 1);
            }
            Current = null;
            Changed?.Invoke();
        }
    }

    private static List<Job> Load()
    {
        try { if (File.Exists(FilePath)) return JsonSerializer.Deserialize<List<Job>>(File.ReadAllText(FilePath)) ?? new(); }
        catch { }
        return new();
    }

    private static void Save()
    {
        try { Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!); File.WriteAllText(FilePath, JsonSerializer.Serialize(Jobs)); }
        catch { }
    }
}
