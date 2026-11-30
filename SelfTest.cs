using NAudio.Wave;

namespace GravadorTela;

/// <summary>Grava alguns segundos sem interface e mede o arquivo gerado (usado para testes).</summary>
internal static class SelfTest
{
    public static void Run(string[] args)
    {
        var log = new List<string>();
        var muted = new List<NAudio.CoreAudioApi.MMDevice>();
        int seconds = int.Parse(args[1]);
        int screen = int.Parse(args[2]);
        var mode = Enum.Parse<AudioMode>(args[3]);
        var pids = args.Length > 4 && args[4] != "-" ? new[] { uint.Parse(args[4]) } : Array.Empty<uint>();
        string outFile = args.Length > 5 ? args[5] : Path.Combine(Path.GetTempPath(), "gravador_teste.mp4");
        string logFile = outFile + ".log.txt";
        try
        {
            var ep = new NAudio.CoreAudioApi.MMDeviceEnumerator().GetDefaultAudioEndpoint(NAudio.CoreAudioApi.DataFlow.Render, NAudio.CoreAudioApi.Role.Multimedia);
            log.Add($"Alto-falante padrão: {ep.FriendlyName} mudo={ep.AudioEndpointVolume.Mute}");
            log.Add($"Roteamento por app suportado: {AudioRouter.IsSupported}; saída atual do pid {(pids.Length > 0 ? pids[0] : 0)}: {(pids.Length > 0 ? AudioRouter.GetProcessOutput(pids[0]) ?? "padrão" : "-")}");
            if (Environment.GetEnvironmentVariable("ROUTE_TEST") == "1" && pids.Length > 0)
            {
                AudioRouter.SetProcessOutput(pids[0], ep.ID);
                log.Add("Após redirecionar: " + AudioRouter.GetProcessOutput(pids[0]));
                AudioRouter.SetProcessOutput(pids[0], null);
                log.Add("Após restaurar: " + (AudioRouter.GetProcessOutput(pids[0]) ?? "padrão"));
            }
            log.Add("Telas: " + string.Join(" | ", Screen.AllScreens.Select(s => $"{s.DeviceName} {s.Bounds} primary={s.Primary}")));
            var s = Screen.AllScreens[screen];
            var hmon = Native.MonitorHandleFor(s);
            log.Add("Janelas nesta tela: " + string.Join(", ", Native.GetVisibleWindows(hmon).Select(w => $"{w.ProcessName}({w.Pid})").Distinct()));
            if (File.Exists(outFile)) File.Delete(outFile);
            if (Environment.GetEnvironmentVariable("MUTE_TEST") == "1")
            {
                var en = new NAudio.CoreAudioApi.MMDeviceEnumerator();
                foreach (var d in en.EnumerateAudioEndPoints(NAudio.CoreAudioApi.DataFlow.Render, NAudio.CoreAudioApi.DeviceState.Active))
                {
                    log.Add("Saída: " + d.FriendlyName);
                    if (Environment.GetEnvironmentVariable("MUTE_EP") == "1") { d.AudioEndpointVolume.Mute = true; log.Add("  endpoint mutado"); muted.Add(d); }
                    var ss = d.AudioSessionManager.Sessions;
                    for (int i = 0; i < ss.Count; i++)
                        if (Environment.GetEnvironmentVariable("MUTE_EP") != "1" && pids.Contains(ss[i].GetProcessID)) { ss[i].SimpleAudioVolume.Mute = Environment.GetEnvironmentVariable("UNMUTE") != "1"; log.Add("  sessão mute=" + ss[i].SimpleAudioVolume.Mute + " pid " + ss[i].GetProcessID); }
                }
            }
            var rec = new ScreenRecorder(new RecorderOptions
            {
                Monitor = hmon, OutputFile = outFile, StartPaused = Environment.GetEnvironmentVariable("START_PAUSED") == "1",
                Window = Environment.GetEnvironmentVariable("WIN_TITLE") is { } wt
                    ? Native.GetVisibleWindows(IntPtr.Zero).First(w => w.Title.Contains(wt, StringComparison.OrdinalIgnoreCase)).Hwnd : IntPtr.Zero, ShowCursor = false, Fps = 30, Audio = mode, SelectedPids = pids,
                OutputHeight = int.Parse(Environment.GetEnvironmentVariable("OUT_H") ?? "0"),
                Region = Environment.GetEnvironmentVariable("REGION") is { } rg && rg.Split(',').Select(int.Parse).ToArray() is [var rx, var ry, var rw, var rh] ? new Rectangle(rx, ry, rw, rh) : null,
                SilentDeviceId = Environment.GetEnvironmentVariable("SILENT") == "1"
                    ? AudioRouter.ListOutputs().First(d => d.Name.StartsWith("CABLE Input")).Id : null,
            });
            rec.Log += m => log.Add(m);
            // Mede o que sai nos alto-falantes padrão durante a gravação (deve ser silêncio no modo silencioso).
            double spkSum = 0; long spkN = 0;
            var spk = new NAudio.Wave.WasapiLoopbackCapture();
            spk.DataAvailable += (_, e) =>
            {
                var wf = spk.WaveFormat; if (wf.BitsPerSample != 32) return;
                for (int i = 0; i + 4 <= e.BytesRecorded; i += 4) { float v = BitConverter.ToSingle(e.Buffer, i); spkSum += v * v; spkN++; }
            };
            spk.StartRecording();
            Task.Run(async () =>
            {
                var sw0 = System.Diagnostics.Stopwatch.StartNew();
                await rec.StartAsync();
                log.Add($"Preparação: {sw0.ElapsedMilliseconds} ms");
                if (rec.IsPaused)
                {
                    // Simula a contagem: fica pronto e pausado por 3 s, depois solta o relógio na hora.
                    await Task.Delay(3000);
                    log.Add($"Tempo contado durante a espera: {rec.Elapsed.TotalSeconds:F2} s");
                    rec.Resume();
                }
                if (Environment.GetEnvironmentVariable("PAUSE_TEST") == "1")
                {
                    // grava 2 s, pausa 4 s, grava o resto: o vídeo deve ter (seconds) s, não seconds+4.
                    await Task.Delay(2000); rec.Pause(); await Task.Delay(4000); rec.Resume();
                    await Task.Delay(Math.Max(0, seconds - 2) * 1000);
                    log.Add($"Tempo gravado (sem a pausa): {rec.Elapsed.TotalSeconds:F1} s");
                }
                else await Task.Delay(seconds * 1000);
                log.Add("Fontes de áudio ativas: " + string.Join(", ", rec.AudioSources));
                if (pids.Length > 0) log.Add("Saída do app durante a gravação: " + (AudioRouter.GetProcessOutput(pids[0]) ?? "padrão"));
                await rec.StopAsync();
                await rec.DisposeAsync();
                log.Add("Arquivo: " + rec.OutputPath);
                spk.StopRecording();
                log.Add($"Alto-falantes durante a gravação: RMS={(spkN > 0 ? Math.Sqrt(spkSum / spkN) : 0):F4}");
                if (pids.Length > 0) log.Add("Saída do app depois de parar: " + (AudioRouter.GetProcessOutput(pids[0]) ?? "padrão"));
                foreach (var d in muted) d.AudioEndpointVolume.Mute = false;
            }).GetAwaiter().GetResult();

            var path = Directory.GetFiles(Path.GetDirectoryName(outFile)!, Path.GetFileNameWithoutExtension(outFile) + "*.mp4")
                .OrderByDescending(File.GetLastWriteTime).First();
            log.Add($"Tamanho: {new FileInfo(path).Length / 1024} KB");
            using var reader = new MediaFoundationReader(path);
            log.Add($"Duração: {reader.TotalTime}  Formato áudio: {reader.WaveFormat}");
            if (Environment.GetEnvironmentVariable("SAVE_FRAME") == "1")
            {
                Task.Run(async () =>
                {
                    var comp = new Windows.Media.Editing.MediaComposition();
                    var clip = await Windows.Media.Editing.MediaClip.CreateFromFileAsync(await Windows.Storage.StorageFile.GetFileFromPathAsync(path));
                    comp.Clips.Add(clip);
                    var vp = clip.GetVideoEncodingProperties();
                    log.Add($"Vídeo: {vp.Width}x{vp.Height}");
                    var th = await comp.GetThumbnailAsync(TimeSpan.FromSeconds(1.5), 960, 0, Windows.Media.Editing.VideoFramePrecision.NearestFrame);
                    using var bmp = new Bitmap(th.AsStreamForRead());
                    bmp.Save(path + ".frame.png");
                }).GetAwaiter().GetResult();
            }
            var sp = reader.ToSampleProvider();
            var buf = new float[reader.WaveFormat.SampleRate * reader.WaveFormat.Channels];
            int n, sec = 0;
            while ((n = sp.Read(buf.AsSpan())) > 0)
            {
                double sum = 0; for (int i = 0; i < n; i++) sum += buf[i] * buf[i];
                log.Add($"  áudio seg {sec++}: RMS={Math.Sqrt(sum / n):F4}");
            }
        }
        catch (Exception ex) { log.Add("ERRO: " + ex); }
        File.WriteAllLines(logFile, log);
    }

    /// <summary>Abre uma janela magenta oculta da captura, grava 2 s e verifica se ela aparece no vídeo.</summary>
    public static void HideTest(string outFile)
    {
        var log = new List<string>();
        try
        {
            var s = Screen.PrimaryScreen!;
            var form = new Form { BackColor = Color.Magenta, FormBorderStyle = FormBorderStyle.None, StartPosition = FormStartPosition.Manual, Bounds = new Rectangle(s.Bounds.X + 100, s.Bounds.Y + 100, 600, 400), TopMost = true, ShowInTaskbar = false };
            form.HandleCreated += (_, _) => log.Add("affinity=" + SetWindowDisplayAffinity(form.Handle, 0x11));
            form.Shown += async (_, _) =>
            {
                var rec = new ScreenRecorder(new RecorderOptions { Monitor = Native.MonitorHandleFor(s), OutputFile = outFile, Audio = AudioMode.None });
                await rec.StartAsync(); await Task.Delay(2000); await rec.StopAsync(); await rec.DisposeAsync();
                var file = await Windows.Storage.StorageFile.GetFileFromPathAsync(rec.OutputPath);
                var comp = new Windows.Media.Editing.MediaComposition();
                comp.Clips.Add(await Windows.Media.Editing.MediaClip.CreateFromFileAsync(file));
                var th = await comp.GetThumbnailAsync(TimeSpan.FromSeconds(1), 0, 0, Windows.Media.Editing.VideoFramePrecision.NearestFrame);
                using var bmp = new Bitmap(th.AsStreamForRead());
                var c = bmp.GetPixel(400 * bmp.Width / s.Bounds.Width, 300 * bmp.Height / s.Bounds.Height);
                log.Add($"Pixel no centro da janela magenta, no vídeo: {c}  → {(c.R > 200 && c.G < 60 && c.B > 200 ? "APARECEU (falhou)" : "não aparece (ok)")}");
                form.Close();
            };
            Application.Run(form);
        }
        catch (Exception ex) { log.Add("ERRO: " + ex); }
        File.WriteAllLines(outFile + ".log.txt", log);
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern bool SetWindowDisplayAffinity(IntPtr h, uint a);

    /// <summary>Corta o vídeo (remove 1–2 s e mantém até 4 s) e mede a duração final.</summary>
    public static void EditTest(string src, string dir)
    {
        var log = new List<string>();
        try
        {
            Task.Run(async () =>
            {
                var clip = await Windows.Media.Editing.MediaClip.CreateFromFileAsync(await Windows.Storage.StorageFile.GetFileFromPathAsync(src));
                var m = new Editor.CutModel();
                m.Reset(clip.OriginalDuration);
                m.Remove(TimeSpan.FromSeconds(0.5), TimeSpan.FromSeconds(1.5));
                m.AddText(TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(3), "Bonjour ! Texto de teste");
                string outText = Path.Combine(dir, "com_texto.mp4");
                await m.ExportAsync(src, outText, new Progress<double>());
                var comp = new Windows.Media.Editing.MediaComposition();
                var oc = await Windows.Media.Editing.MediaClip.CreateFromFileAsync(await Windows.Storage.StorageFile.GetFileFromPathAsync(outText));
                comp.Clips.Add(oc);
                log.Add($"Com texto: {oc.OriginalDuration}");
                var th = await comp.GetThumbnailAsync(TimeSpan.FromSeconds(1.0), 960, 0, Windows.Media.Editing.VideoFramePrecision.NearestFrame);
                using (var bmp = new Bitmap(th.AsStreamForRead())) bmp.Save(outText + ".frame.png");
                string joined = Path.Combine(dir, "juntado.mp4");
                await Editor.CutModel.JoinAsync(new[] { src, outText }, joined, new Progress<double>());
                var jc = await Windows.Media.Editing.MediaClip.CreateFromFileAsync(await Windows.Storage.StorageFile.GetFileFromPathAsync(joined));
                log.Add($"Juntado: {jc.OriginalDuration} (esperado {clip.OriginalDuration + oc.OriginalDuration})");
            }).GetAwaiter().GetResult();
        }
        catch (Exception ex) { log.Add("ERRO: " + ex); }
        File.WriteAllLines(Path.Combine(dir, "edittest.log.txt"), log);
    }

    public static void CamTest(string logFile)
    {
        var log = new List<string>();
        var host = new Form { ShowInTaskbar = false, Opacity = 0, Size = new Size(1, 1) };
        host.Shown += async (_, _) =>
        {
            var cam = new UI.WebcamBubble();
            var err = await cam.StartAsync();
            log.Add("Início: " + (err ?? "ok"));
            await Task.Delay(3000);
            log.Add($"Quadros recebidos em 3 s: {cam.FrameCount}, tamanho {cam.LastSize}");
            cam.Close();
            host.Close();
        };
        Application.Run(host);
        File.WriteAllLines(logFile, log);
    }

    /// <summary>--subtest video qualidade(0/1) idioma saida.srt : baixa o modelo se faltar e gera a legenda, com tempos.</summary>
    public static void SubTest(string video, int quality, string lang, string srt)
    {
        var log = new List<string>();
        void L(string m) { log.Add($"{DateTime.Now:HH:mm:ss} {m}"); File.WriteAllLines(srt + ".log.txt", log); }
        Whisper.net.Logger.LogProvider.AddLogger((lv, m) =>
        {
            var t = m.Trim();
            if (t.Contains("vulkan", StringComparison.OrdinalIgnoreCase) || t.Contains("device", StringComparison.OrdinalIgnoreCase) || t.Contains("backend", StringComparison.OrdinalIgnoreCase) || t.Contains("gpu", StringComparison.OrdinalIgnoreCase))
                lock (log) L("whisper: " + t);
        });
        try
        {
            var q = Editor.Subtitles.Qualities[quality];
            Task.Run(async () =>
            {
                if (!Editor.Subtitles.HasModel(q))
                {
                    L("Baixando " + q.File);
                    int last = -1;
                    await Editor.Subtitles.DownloadModelAsync(q, new Progress<double>(p => { if ((int)p / 10 != last) { last = (int)p / 10; L($"  download {p:0}%"); } }), CancellationToken.None);
                }
                L("Modelo pronto: " + new FileInfo(Editor.Subtitles.ModelPath(q)).Length / 1048576 + " MB");
                var sw = System.Diagnostics.Stopwatch.StartNew();
                int lastP = -1;
                var segs = await Editor.Subtitles.TranscribeAsync(video, q, lang, new Progress<double>(p => { if ((int)p / 10 != lastP) { lastP = (int)p / 10; L($"  legendas {p:0}% ({sw.Elapsed.TotalSeconds:0} s)"); } }), CancellationToken.None);
                File.WriteAllText(srt, Editor.Subtitles.ToSrt(segs), new System.Text.UTF8Encoding(true));
                L($"Pronto: {segs.Count} legendas em {sw.Elapsed.TotalSeconds:0} s · motor: {Editor.Subtitles.Engine}");
            }).GetAwaiter().GetResult();
        }
        catch (Exception ex) { L("ERRO: " + ex); }
    }

    public static void GifTest(string src, string dst)
    {
        var log = new List<string>();
        try
        {
            Task.Run(async () =>
            {
                var clip = await Windows.Media.Editing.MediaClip.CreateFromFileAsync(await Windows.Storage.StorageFile.GetFileFromPathAsync(src));
                var m = new Editor.CutModel();
                m.Reset(clip.OriginalDuration);
                m.KeepOnly(TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(4));
                var sw = System.Diagnostics.Stopwatch.StartNew();
                await m.ExportGifAsync(src, dst, 12, 720, new Progress<double>());
                using var img = Image.FromFile(dst);
                int frames = img.GetFrameCount(System.Drawing.Imaging.FrameDimension.Time);
                log.Add($"GIF: {img.Width}x{img.Height}, {frames} quadros, {new FileInfo(dst).Length / 1024} KB, {sw.Elapsed.TotalSeconds:F1} s");
            }).GetAwaiter().GetResult();
        }
        catch (Exception ex) { log.Add("ERRO: " + ex); }
        File.WriteAllLines(dst + ".log.txt", log);
    }

    public static void CutTest(string src, string dst)
    {
        var log = new List<string>();
        try
        {
            Task.Run(async () =>
            {
                var file = await Windows.Storage.StorageFile.GetFileFromPathAsync(src);
                var clip = await Windows.Media.Editing.MediaClip.CreateFromFileAsync(file);
                var m = new Editor.CutModel();
                m.Reset(clip.OriginalDuration);
                m.Remove(TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(2));
                m.KeepOnly(TimeSpan.Zero, TimeSpan.FromSeconds(4));
                log.Add($"Original {clip.OriginalDuration}, trechos: {string.Join(", ", m.Kept)}; esperado {m.FinalLength}");
                await m.ExportAsync(src, dst, new Progress<double>());
                var outClip = await Windows.Media.Editing.MediaClip.CreateFromFileAsync(await Windows.Storage.StorageFile.GetFileFromPathAsync(dst));
                var vp = outClip.GetVideoEncodingProperties();
                log.Add($"Exportado: {outClip.OriginalDuration}  {vp.Width}x{vp.Height}  {new FileInfo(dst).Length / 1024} KB");
                var thumbs = await Editor.CutModel.ThumbnailsAsync(src, clip.OriginalDuration, 5, 60);
                log.Add($"Miniaturas geradas: {thumbs.Count} ({thumbs[0].Width}x{thumbs[0].Height})");
            }).GetAwaiter().GetResult();
        }
        catch (Exception ex) { log.Add("ERRO: " + ex); }
        File.WriteAllLines(dst + ".log.txt", log);
    }

    /// <summary>Toca um arquivo com o player moderno do Windows depois de um atraso (usado para testar o modo silencioso).</summary>
    public static void PlayTone(string file, int delayMs)
    {
        Thread.Sleep(delayMs);
        var player = new Windows.Media.Playback.MediaPlayer { IsLoopingEnabled = true };
        player.Source = Windows.Media.Core.MediaSource.CreateFromUri(new Uri(Path.GetFullPath(file)));
        player.Play();
        Thread.Sleep(60_000);
    }
}
