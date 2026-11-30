using Windows.Media.Editing;
using Windows.Media.MediaProperties;
using Windows.Media.Transcoding;
using Windows.Storage;

namespace GravadorTela.Editor;

/// <summary>Trecho [Start, End) do vídeo original.</summary>
internal readonly record struct Range(TimeSpan Start, TimeSpan End)
{
    public TimeSpan Length => End - Start;
}

/// <summary>Lista de trechos mantidos + histórico para desfazer. Exporta com MediaComposition.</summary>
internal sealed class CutModel
{
    private readonly Stack<(List<Range>, List<TextItem>)> _undo = new();
    /// <summary>Textos sobre o vídeo, em tempos do vídeo original.</summary>
    public List<TextItem> Texts { get; private set; } = new();
    public List<Range> Kept { get; private set; } = new();
    public TimeSpan Duration { get; private set; }
    public bool CanUndo => _undo.Count > 0;
    public TimeSpan FinalLength => Kept.Aggregate(TimeSpan.Zero, (a, r) => a + r.Length);
    public event Action? Changed;

    public void Reset(TimeSpan duration)
    {
        Duration = duration;
        Kept = new List<Range> { new(TimeSpan.Zero, duration) };
        _undo.Clear();
        Texts = new();
        Changed?.Invoke();
    }

    private void Push() => _undo.Push((Kept.ToList(), Texts.ToList()));

    public void AddText(TimeSpan a, TimeSpan b, string text)
    {
        if (b <= a || string.IsNullOrWhiteSpace(text)) return;
        Push();
        Texts.Add(new TextItem(a, b, text.Trim()));
        Changed?.Invoke();
    }

    /// <summary>Coloca várias legendas de uma vez (um só "desfazer").</summary>
    public void AddTexts(IEnumerable<TextItem> items)
    {
        Push();
        Texts.AddRange(items.Where(x => x.End > x.Start && !string.IsNullOrWhiteSpace(x.Text)));
        Changed?.Invoke();
    }

    /// <summary>Converte um trecho do vídeo original para o tempo do vídeo final (sem as partes cortadas).</summary>
    public IEnumerable<(TimeSpan Start, TimeSpan End)> MapToFinal(TimeSpan a, TimeSpan b)
    {
        var offset = TimeSpan.Zero;
        foreach (var r in Kept)
        {
            var s = a > r.Start ? a : r.Start;
            var e = b < r.End ? b : r.End;
            if (e - s > TimeSpan.FromMilliseconds(40)) yield return (offset + (s - r.Start), offset + (e - r.Start));
            offset += r.Length;
        }
    }

    public TextItem? TextAt(TimeSpan t) => Texts.LastOrDefault(x => t >= x.Start && t < x.End);

    /// <summary>Remove o trecho selecionado.</summary>
    public void Remove(TimeSpan a, TimeSpan b)
    {
        if (b <= a) return;
        Push();
        var res = new List<Range>();
        foreach (var r in Kept)
        {
            if (b <= r.Start || a >= r.End) { res.Add(r); continue; }
            if (a > r.Start) res.Add(new Range(r.Start, a));
            if (b < r.End) res.Add(new Range(b, r.End));
        }
        Kept = res.Where(r => r.Length > TimeSpan.FromMilliseconds(40)).ToList();
        Changed?.Invoke();
    }

    /// <summary>Mantém só o trecho selecionado (corta o começo e o fim).</summary>
    public void KeepOnly(TimeSpan a, TimeSpan b)
    {
        if (b <= a) return;
        Push();
        Kept = Kept.Select(r => new Range(r.Start < a ? a : r.Start, r.End > b ? b : r.End))
                   .Where(r => r.Length > TimeSpan.FromMilliseconds(40)).ToList();
        Changed?.Invoke();
    }

    public void Undo()
    {
        if (_undo.Count == 0) return;
        (Kept, Texts) = _undo.Pop();
        Changed?.Invoke();
    }

    public void RestoreAll()
    {
        Push();
        Kept = new List<Range> { new(TimeSpan.Zero, Duration) };
        Changed?.Invoke();
    }

    public bool IsRemoved(TimeSpan t) => !Kept.Any(r => t >= r.Start && t < r.End);

    /// <summary>Próximo instante mantido a partir de t (ou null se não houver mais nada).</summary>
    public TimeSpan? NextKept(TimeSpan t)
    {
        foreach (var r in Kept) { if (t < r.Start) return r.Start; if (t < r.End) return t; }
        return null;
    }

    /// <summary>Composição com os trechos mantidos e os textos por cima.</summary>
    private async Task<MediaComposition> BuildAsync(StorageFile src)
    {
        var comp = new MediaComposition();
        foreach (var r in Kept)
        {
            var clip = await MediaClip.CreateFromFileAsync(src);
            clip.TrimTimeFromStart = r.Start;
            clip.TrimTimeFromEnd = clip.OriginalDuration - r.End < TimeSpan.Zero ? TimeSpan.Zero : clip.OriginalDuration - r.End;
            comp.Clips.Add(clip);
        }
        if (Texts.Count > 0 && comp.Clips.Count > 0)
        {
            var vp = comp.Clips[0].GetVideoEncodingProperties();
            var size = new Size((int)vp.Width, (int)vp.Height);
            var layer = new MediaOverlayLayer();
            var tempDir = Path.Combine(Path.GetTempPath(), "GravadorTela");
            Directory.CreateDirectory(tempDir);
            int n = 0;
            foreach (var t in Texts)
            {
                string png = Path.Combine(tempDir, $"texto_{Environment.ProcessId}_{n++}.png");
                using (var img = TextImage.Render(t.Text, size)) img.Save(png, System.Drawing.Imaging.ImageFormat.Png);
                var pngFile = await StorageFile.GetFileFromPathAsync(png);
                // Converte o tempo do vídeo original para o tempo do vídeo final (sem os trechos cortados).
                var offset = TimeSpan.Zero;
                foreach (var r in Kept)
                {
                    var a = t.Start > r.Start ? t.Start : r.Start;
                    var b = t.End < r.End ? t.End : r.End;
                    if (b - a > TimeSpan.FromMilliseconds(40))
                    {
                        var clip = await MediaClip.CreateFromImageFileAsync(pngFile, b - a);
                        layer.Overlays.Add(new MediaOverlay(clip) { Position = new Windows.Foundation.Rect(0, 0, size.Width, size.Height), Delay = offset + (a - r.Start), Opacity = 1 });
                    }
                    offset += r.Length;
                }
            }
            comp.OverlayLayers.Add(layer);
        }
        return comp;
    }

    /// <summary>Junta vários vídeos, um depois do outro, num arquivo só.</summary>
    public static async Task JoinAsync(IReadOnlyList<string> files, string destination, IProgress<double> progress)
    {
        var comp = new MediaComposition();
        StorageFile? first = null;
        foreach (var f in files)
        {
            var sf = await StorageFile.GetFileFromPathAsync(Path.GetFullPath(f));
            first ??= sf;
            comp.Clips.Add(await MediaClip.CreateFromFileAsync(sf));
        }
        var folder = await StorageFolder.GetFolderFromPathAsync(Path.GetDirectoryName(Path.GetFullPath(destination))!);
        var dst = await folder.CreateFileAsync(Path.GetFileName(destination), CreationCollisionOption.ReplaceExisting);
        var profile = await MediaEncodingProfile.CreateFromFileAsync(first!);
        var op = comp.RenderToFileAsync(dst, MediaTrimmingPreference.Precise, profile);
        op.Progress = (_, p) => progress.Report(p);
        var result = await op;
        if (result != TranscodeFailureReason.None) throw new InvalidOperationException("Falha ao juntar: " + result);
    }

    /// <summary>Gera o vídeo final juntando os trechos mantidos.</summary>
    public async Task ExportAsync(string source, string destination, IProgress<double> progress)
    {
        var src = await StorageFile.GetFileFromPathAsync(Path.GetFullPath(source));
        var comp = await BuildAsync(src);
        var folder = await StorageFolder.GetFolderFromPathAsync(Path.GetDirectoryName(Path.GetFullPath(destination))!);
        var dst = await folder.CreateFileAsync(Path.GetFileName(destination), CreationCollisionOption.ReplaceExisting);
        var profile = await MediaEncodingProfile.CreateFromFileAsync(src);
        var op = comp.RenderToFileAsync(dst, MediaTrimmingPreference.Precise, profile);
        op.Progress = (_, p) => progress.Report(p);
        var result = await op;
        if (result != TranscodeFailureReason.None) throw new InvalidOperationException("Falha ao exportar: " + result);
    }

    /// <summary>
    /// Exporta os trechos mantidos como GIF animado (repete sem parar).
    /// Os quadros são tirados do vídeo em <paramref name="fps"/> quadros/s e reduzidos para no máximo <paramref name="maxWidth"/> px.
    /// </summary>
    public async Task ExportGifAsync(string source, string destination, int fps, int maxWidth, IProgress<double> progress)
    {
        var src = await StorageFile.GetFileFromPathAsync(Path.GetFullPath(source));
        var comp = await BuildAsync(src);
        var props = comp.Clips[0].GetVideoEncodingProperties();
        int w = (int)Math.Min(maxWidth, props.Width) & ~1;
        int h = (int)Math.Round(w * (double)props.Height / Math.Max(1, props.Width)) & ~1;
        var total = FinalLength;
        int count = Math.Max(1, (int)Math.Ceiling(total.TotalSeconds * fps));
        var times = Enumerable.Range(0, count).Select(i => TimeSpan.FromSeconds(i / (double)fps)).Where(t => t < total).ToList();

        var folder = await StorageFolder.GetFolderFromPathAsync(Path.GetDirectoryName(Path.GetFullPath(destination))!);
        var dst = await folder.CreateFileAsync(Path.GetFileName(destination), CreationCollisionOption.ReplaceExisting);
        using var outStream = await dst.OpenAsync(FileAccessMode.ReadWrite);
        var encoder = await Windows.Graphics.Imaging.BitmapEncoder.CreateAsync(Windows.Graphics.Imaging.BitmapEncoder.GifEncoderId, outStream);
        // Extensão NETSCAPE2.0: o GIF fica repetindo.
        await encoder.BitmapContainerProperties.SetPropertiesAsync(new Dictionary<string, Windows.Graphics.Imaging.BitmapTypedValue>
        {
            ["/appext/Application"] = new(System.Text.Encoding.ASCII.GetBytes("NETSCAPE2.0"), Windows.Foundation.PropertyType.UInt8Array),
            ["/appext/Data"] = new(new byte[] { 3, 1, 0, 0, 0 }, Windows.Foundation.PropertyType.UInt8Array),
        });
        var delay = new Windows.Graphics.Imaging.BitmapTypedValue((ushort)Math.Round(100.0 / fps), Windows.Foundation.PropertyType.UInt16);

        int done = 0;
        Windows.Graphics.Imaging.SoftwareBitmap? prev = null;
        const int batch = 25;
        for (int b = 0; b < times.Count; b += batch)
        {
            var part = times.Skip(b).Take(batch).ToList();
            var streams = await comp.GetThumbnailsAsync(part, w, h, VideoFramePrecision.NearestFrame);
            foreach (var s in streams)
            {
                var dec = await Windows.Graphics.Imaging.BitmapDecoder.CreateAsync(s);
                var sb = await dec.GetSoftwareBitmapAsync(Windows.Graphics.Imaging.BitmapPixelFormat.Bgra8, Windows.Graphics.Imaging.BitmapAlphaMode.Premultiplied);
                // O quadro anterior só é gravado no GoToNextFrame: só então pode ser liberado.
                if (done > 0) { await encoder.GoToNextFrameAsync(); prev?.Dispose(); }
                encoder.SetSoftwareBitmap(sb);
                prev = sb;
                await encoder.BitmapProperties.SetPropertiesAsync(new Dictionary<string, Windows.Graphics.Imaging.BitmapTypedValue> { ["/grctlext/Delay"] = delay });
                done++;
                progress.Report(done * 100.0 / times.Count);
            }
        }
        await encoder.FlushAsync();
        prev?.Dispose();
    }

    /// <summary>Miniaturas espalhadas pelo vídeo, para a linha do tempo.</summary>
    public static async Task<List<Image>> ThumbnailsAsync(string source, TimeSpan duration, int count, int height)
    {
        var list = new List<Image>();
        var src = await StorageFile.GetFileFromPathAsync(Path.GetFullPath(source));
        var comp = new MediaComposition();
        var clip = await MediaClip.CreateFromFileAsync(src);
        comp.Clips.Add(clip);
        var props = clip.GetVideoEncodingProperties();
        int w = (int)(height * (double)props.Width / Math.Max(1, props.Height));
        var times = Enumerable.Range(0, count).Select(i => TimeSpan.FromTicks(duration.Ticks * (2 * i + 1) / (2 * count))).ToList();
        var streams = await comp.GetThumbnailsAsync(times, w, height, VideoFramePrecision.NearestKeyFrame);
        foreach (var s in streams)
        {
            using var st = s.AsStreamForRead();
            using var tmp = Image.FromStream(st);
            list.Add(new Bitmap(tmp));
        }
        return list;
    }
}

/// <summary>Texto sobre o vídeo entre Start e End (tempos do vídeo original).</summary>
internal readonly record struct TextItem(TimeSpan Start, TimeSpan End, string Text);

/// <summary>Desenha o texto (embaixo, centralizado, com fundo escuro) numa imagem transparente do tamanho do vídeo.</summary>
internal static class TextImage
{
    public static Bitmap Render(string text, Size video)
    {
        var bmp = new Bitmap(video.Width, video.Height, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        using var g = Graphics.FromImage(bmp);
        g.Clear(Color.Transparent);
        Draw(g, text, new Rectangle(Point.Empty, video));
        return bmp;
    }

    /// <summary>Usado também na prévia do editor (mesma aparência do vídeo final).</summary>
    public static void Draw(Graphics g, string text, Rectangle area)
    {
        g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
        g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
        using var font = new Font("Segoe UI", Math.Max(8f, area.Height / 22f), FontStyle.Bold, GraphicsUnit.Pixel);
        var fmt = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
        float maxW = area.Width * 0.86f;
        var sz = g.MeasureString(text, font, (int)maxW, fmt);
        float padX = font.Size * 0.7f, padY = font.Size * 0.35f;
        var box = new RectangleF(area.X + (area.Width - sz.Width) / 2 - padX, area.Bottom - area.Height * 0.08f - sz.Height - 2 * padY, sz.Width + 2 * padX, sz.Height + 2 * padY);
        using (var path = GravadorTela.UI.Theme.Round(box, font.Size * 0.4f))
        using (var b = new SolidBrush(Color.FromArgb(185, 12, 14, 20))) g.FillPath(b, path);
        using var tb = new SolidBrush(Color.White);
        g.DrawString(text, font, tb, box, fmt);
    }
}
